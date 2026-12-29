using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace Orchestrator.Core.Tools;

/// <summary>Looks into zip, rar, 7z and tar files without unpacking them, and unpacks them into the project.</summary>
public static class Archives
{
    const string Text = """{"type":"string"}""";
    const string Path_ = """ "path":{"type":"string","description":"The archive: project-relative, or the full path of a file the user attached"},"password":{"type":"string","description":"Only if the user gave one"} """;
    static string Schema(string props, params string[] required) => $$"""{"type":"object","properties":{{{props}}},"required":[{{string.Join(',', required.Select(r => $"\"{r}\""))}}],"additionalProperties":false}""";

    public static readonly (string Name, string Description, string Schema, bool Writes)[] All =
    [
        ("archive_list", "Lists what is inside a zip, rar, 7z, tar, tar.gz or similar file, with sizes. Nothing is unpacked.", Schema(Path_, "path"), false),
        ("archive_read", "Returns one file from inside an archive: text, or a picture. For a long text, \"from\" is the character to go on from.",
            Schema($$"""{{Path_}},"file":{{Text}},"from":{"type":"integer"} """, "path", "file"), false),
        ("archive_extract", "Unpacks an archive into a folder of the project. Existing files are kept. \"files\" limits it to these entries or folders; leave it empty for all.",
            Schema($$"""{{Path_}},"to":{"type":"string","description":"Project-relative folder"},"files":{"type":"array","items":{{Text}}} """, "path", "to"), true),
    ];

    const int MaxText = 60_000, MaxPicture = 4 << 20, MaxEntries = 200_000;
    const long MaxTotal = 8L << 30;
    static readonly Dictionary<string, string> Pictures = new(StringComparer.OrdinalIgnoreCase)
        { [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp" };

    public static async Task<JsonObject> CallAsync(ToolSession s, string name, JsonElement a, CancellationToken ct)
    {
        string Arg(string key) => a.Str(key) is { Length: > 0 } v ? v : throw new McpException($"\"{key}\" is missing.");
        var path = await FileAsync(s, Arg("path"));
        var password = a.Str("password") is { Length: > 0 } p ? p : null;
        s.Log("tool", (name switch { "archive_list" => I18n.T("Arşive baktı:"), "archive_read" => I18n.T("Arşivden okudu:"), _ => I18n.T("Arşivi açtı:") }) + " " + Path.GetFileName(path) + (name == "archive_read" ? ", " + a.Str("file") : ""));
        try
        {
            return await Task.Run(() => name switch
            {
                "archive_list" => List(path, password, ct),
                "archive_read" => Read(path, password, Arg("file"), Math.Max(0, (int)(a.Num("from") ?? 0)), ct),
                _ => Extract(s, path, password, Arg("to"), a.Strings("files").ToList(), ct),
            }, ct);
        }
        // Damaged files and wrong passwords fail in many ways, depending on the format.
        catch (Exception e) when (e is not (McpException or OperationCanceledException or OutOfMemoryException))
        {
            throw new McpException(e is CryptographicException or System.Security.Cryptography.CryptographicException || password is null && e.Message.Contains("password", StringComparison.OrdinalIgnoreCase)
                ? "The archive is protected, and the password is missing or wrong. Ask the user for it if you need the content." : "The archive could not be read. It may be damaged, protected by a password, or of a kind that these tools cannot read, such as a rar whose file names are encrypted too. During the work you can use an installed program such as WinRAR or 7-Zip instead. " + e.Message);
        }
    }

    /// <summary>Files of the project and of the chat are open to every agent. Any other place needs the user's word.</summary>
    static async Task<string> FileAsync(ToolSession s, string path)
    {
        var full = ProjectFiles.Resolve(s.Project.Path, path) ?? (s.Files is { } files ? ProjectFiles.Resolve(files, path) : null);
        if (full is null)
        {
            try { full = Path.GetFullPath(path, s.Project.Path); } catch (ArgumentException) { throw new McpException("This is not a path."); }
            if (full.StartsWith(@"\\", StringComparison.Ordinal)) throw new McpException("Copy the file to this PC first.");
            if (!await TeamTools.PermitAsync(s, I18n.T("Proje dışındaki bir arşivi okuma"), full)) throw new McpException("The user does not want this file to be opened.");
        }
        return File.Exists(full) ? full : throw new McpException("There is no such file: " + path);
    }

    static string Key(IEntry e) => (e.Key ?? "").Replace('\\', '/').TrimStart('/');

    /// <summary>Goes through the entries once, in order: solid archives cannot be read any other way at a bearable speed.</summary>
    static void Walk(string path, string? password, Func<IEntry, Func<Stream>, bool> visit, CancellationToken ct)
    {
        var options = new ReaderOptions { Password = password };
        var count = 0;
        bool Next(IEntry e, Func<Stream> open)
        {
            ct.ThrowIfCancellationRequested();
            if (++count > MaxEntries) throw new McpException("The archive has too many entries.");
            return visit(e, open);
        }
        void Through(IReader r) { while (r.MoveToNextEntry()) if (!Next(r.Entry, () => r.OpenEntryStream())) { r.Cancel(); return; } }

        using var file = File.OpenRead(path);
        if (ArchiveFactory.IsArchive(file, out var type) && type is ArchiveType.Zip or ArchiveType.Rar or ArchiveType.SevenZip)
        {
            file.Position = 0;
            using var archive = ArchiveFactory.Open(file, options);
            if (archive.IsSolid || type == ArchiveType.SevenZip) { using var all = archive.ExtractAllEntries(); Through(all); }
            else foreach (var e in archive.Entries) if (!Next(e, e.OpenEntryStream)) return;
            return;
        }
        file.Position = 0;
        using var reader = ReaderFactory.Open(file, options); // tar, also packed with gz, bz2, xz or zst
        Through(reader);
    }

    static JsonObject Content(string text) => new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = false };

    static JsonObject List(string path, string? password, CancellationToken ct)
    {
        var lines = new List<string>();
        int files = 0; long size = 0; var locked = false;
        Walk(path, password, (e, _) =>
        {
            if (e.IsDirectory) return true;
            files++; size += Math.Max(0, e.Size); locked |= e.IsEncrypted;
            if (lines.Count < 1500) lines.Add($"{Key(e)}\t{e.Size}");
            return true;
        }, ct);
        return Content($"{files} files, {size} bytes unpacked{(locked ? ", protected by a password" : "")}\n{string.Join('\n', lines)}{(files > lines.Count ? $"\n… and {files - lines.Count} more" : "")}");
    }

    static JsonObject Read(string path, string? password, string name, int from, CancellationToken ct)
    {
        name = name.Replace('\\', '/').TrimStart('/');
        JsonObject? result = null;
        Walk(path, password, (e, open) =>
        {
            if (e.IsDirectory || !Key(e).Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            using var stream = open();
            if (Pictures.TryGetValue(Path.GetExtension(name), out var type))
            {
                var bytes = Take(stream, MaxPicture + 1, ct);
                result = bytes.Length > MaxPicture ? Content("The picture is too large to show.")
                    : new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(bytes), ["mimeType"] = type }), ["isError"] = false };
                return false;
            }
            var data = Take(stream, 32 << 20, ct);
            // UTF-16 text is full of zero bytes, but says so at its start.
            if (data.AsSpan(0, Math.Min(data.Length, 4000)).Contains((byte)0) && !(data.Length > 1 && data[0] is 0xFF or 0xFE && data[1] is 0xFF or 0xFE)) { result = Content($"{Key(e)} is not text ({e.Size} bytes). Unpack the archive during the work to use it."); return false; }
            using var reader = new StreamReader(new MemoryStream(data), new UTF8Encoding(false), true);
            var text = reader.ReadToEnd();
            from = Math.Min(from, text.Length);
            var part = text.Substring(from, Math.Min(MaxText, text.Length - from));
            result = Content(part + (from + part.Length < text.Length ? $"\n[… {text.Length - from - part.Length} more characters; go on with \"from\": {from + part.Length}]" : ""));
            return false;
        }, ct);
        return result ?? throw new McpException("There is no such file in the archive. Use archive_list to see the names.");
    }

    static byte[] Take(Stream s, int max, CancellationToken ct)
    {
        using var m = new MemoryStream();
        var buffer = new byte[81920];
        for (int n; m.Length < max && (n = s.Read(buffer, 0, (int)Math.Min(buffer.Length, max - m.Length))) > 0;) { ct.ThrowIfCancellationRequested(); m.Write(buffer, 0, n); }
        return m.ToArray();
    }

    static JsonObject Extract(ToolSession s, string path, string? password, string to, List<string> only, CancellationToken ct)
    {
        var target = ProjectFiles.Resolve(s.Project.Path, to) ?? throw new McpException("\"to\" must be a folder inside the project.");
        only = [.. only.Select(o => o.Replace('\\', '/').Trim('/')).Where(o => o != "")];
        int done = 0; long total = 0;
        List<string> kept = [], refused = [];
        Walk(path, password, (e, open) =>
        {
            var key = Key(e);
            if (e.IsDirectory || only.Count > 0 && !only.Any(o => key.Equals(o, StringComparison.OrdinalIgnoreCase) || key.StartsWith(o + "/", StringComparison.OrdinalIgnoreCase))) return true;
            // An entry may name a place outside the folder, or be a link to one. The git folder can hold programs that git starts.
            var file = key == "" || e.LinkTarget is { Length: > 0 } ? null : ProjectFiles.Resolve(target, key);
            if (file is null || file == target || Path.GetRelativePath(s.Project.Path, file).Split(Path.DirectorySeparatorChar).Any(x => x.TrimEnd('.', ' ').Equals(".git", StringComparison.OrdinalIgnoreCase))) { refused.Add(key); return true; }
            if (Path.Exists(file)) { kept.Add(key); return true; }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            var whole = false;
            try
            {
                using var source = open();
                using var output = new FileStream(file, FileMode.CreateNew);
                var buffer = new byte[81920];
                // The sizes in an archive can be false, so what really comes out is counted.
                for (int n; (n = source.Read(buffer)) > 0;)
                {
                    ct.ThrowIfCancellationRequested();
                    if ((total += n) > MaxTotal) throw new McpException("The archive is too large to unpack here.");
                    output.Write(buffer, 0, n);
                }
                whole = true;
            }
            finally { if (!whole) try { File.Delete(file); } catch (IOException) { } }
            done++;
            return true;
        }, ct);
        static string Some(List<string> l) => string.Join(", ", l.Take(20)) + (l.Count > 20 ? $" and {l.Count - 20} more" : "");
        return Content($"Unpacked {done} files into {Path.GetRelativePath(s.Project.Path, target)}."
            + (kept.Count > 0 ? $"\nAlready there and left as they were: {Some(kept)}" : "") + (refused.Count > 0 ? $"\nLeft out because they would land outside the folder or are links: {Some(refused)}" : ""));
    }
}
