using System.Text.RegularExpressions;

namespace Orchestrator.Core;

/// <summary>A file the user added to a message.</summary>
public record Attachment(string Id, string Name, long Size, bool Image);

/// <summary>Copies of the files that users add to their messages, one folder per conversation. Agents get their paths.</summary>
public partial class Attachments(string root)
{
    public const long MaxSize = 100L << 20;
    public const int MaxCount = 20;
    static readonly HashSet<string> Images = new(StringComparer.OrdinalIgnoreCase) { ".png", ".jpg", ".jpeg", ".gif", ".webp" };
    string Waiting => Path.Combine(root, "new");

    public static bool IsImage(string path) => Images.Contains(Path.GetExtension(path));

    /// <summary>Stores a file that is not sent yet.</summary>
    public async Task<Attachment> AddAsync(string name, Stream content, CancellationToken ct)
    {
        name = string.Concat(Path.GetFileName(name).Split(Path.GetInvalidFileNameChars())).Trim(' ', '.');
        if (name == "") name = "dosya";
        if (name.Length > 100) name = name[..80] + (Path.GetExtension(name) is { Length: < 15 } e ? e : "");
        var id = NewId.Short();
        var dir = Directory.CreateDirectory(Path.Combine(Waiting, id)).FullName;
        try
        {
            await using var file = File.Create(Path.Combine(dir, name));
            await content.CopyToAsync(file, ct);
            return new(id, name, file.Length, IsImage(name));
        }
        catch { try { Directory.Delete(dir, true); } catch (IOException) { } throw; }
    }

    /// <summary>Copies a file that an agent made into the files of a chat.</summary>
    public Attachment? Keep(string conversationId, string path)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Length > MaxSize) return null;
        var id = NewId.Short();
        var copy = Path.Combine(Directory.CreateDirectory(Path.Combine(Folder(conversationId), id)).FullName, file.Name);
        file.CopyTo(copy);
        return new(id, file.Name, file.Length, IsImage(file.Name));
    }

    public void Discard(string id) { if (Id().IsMatch(id) && Path.Combine(Waiting, id) is var dir && Directory.Exists(dir)) Directory.Delete(dir, true); }
    /// <summary>Files that were added but never sent.</summary>
    public void Clean() { try { if (Directory.Exists(Waiting)) Directory.Delete(Waiting, true); } catch (IOException) { } }

    /// <summary>The folder that the agents of a conversation may read. It exists before the first file, because files can come while they work.</summary>
    public string Folder(string conversationId)
    {
        if (!Id().IsMatch(conversationId)) throw new ArgumentException(I18n.T("Geçersiz kimlik"));
        return Directory.CreateDirectory(Path.Combine(root, conversationId)).FullName;
    }

    public string? Find(string conversationId, string id) =>
        Id().IsMatch(conversationId) && Id().IsMatch(id) && Path.Combine(root, conversationId, id) is var dir && Directory.Exists(dir) ? Directory.EnumerateFiles(dir).FirstOrDefault() : null;

    /// <summary>Adds waiting files to a message. The result is what the agents read.</summary>
    public string Attach(string conversationId, string text, IReadOnlyCollection<string> ids)
    {
        if (ids.Count == 0) return text;
        if (ids.Count > MaxCount) throw new UserError(I18n.T("Bir mesaja en çok {0} dosya eklenebilir.", MaxCount));
        if (ids.Any(id => !Id().IsMatch(id) || !Directory.Exists(Path.Combine(Waiting, id)))) throw new UserError(I18n.T("Eklenen dosya bulunamadı. Yeniden ekleyin."));
        var folder = Folder(conversationId);
        foreach (var id in ids) Directory.Move(Path.Combine(Waiting, id), Path.Combine(folder, id));
        return text + Note(ids.Select(id => Find(conversationId, id)!));
    }

    static string Note(IEnumerable<string> paths) =>
        $"\n\n<attached_files>\nThe user attached these files. Open them with your tools; look at the pictures too.\n{string.Join('\n', paths)}\n</attached_files>";

    public string Note(string conversationId, IEnumerable<Attachment>? files) =>
        files?.Select(f => Find(conversationId, f.Id)).OfType<string>().ToList() is { Count: > 0 } paths ? Note(paths) : "";

    /// <summary>Takes a text for agents apart again, into what the user wrote and the files.</summary>
    public (string Text, List<Attachment> Files) Split(string conversationId, string text)
    {
        var files = new List<Attachment>();
        text = Block().Replace(text, m =>
        {
            var found = m.Groups[1].Value.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(p => File.Exists(p) && Path.GetDirectoryName(p) is { } d && Path.GetDirectoryName(d) == Folder(conversationId))
                .Select(p => new Attachment(Path.GetFileName(Path.GetDirectoryName(p))!, Path.GetFileName(p), new FileInfo(p).Length, IsImage(p))).ToList();
            files.AddRange(found);
            return found.Count == 0 ? m.Value : "";
        });
        return (text, files);
    }

    /// <summary>Pictures in the folder that a prompt names, for providers that take them along with the text.</summary>
    public static List<string> Pictures(string? folder, string prompt) =>
        folder is null || !prompt.Contains(folder) ? [] : [.. Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => IsImage(f) && prompt.Contains(f)).Take(8)];

    [GeneratedRegex("^[a-f0-9]{12}$")] private static partial Regex Id();
    [GeneratedRegex(@"\n\n<attached_files>\n[^\n]*\n(.*?)\n</attached_files>", RegexOptions.Singleline)] private static partial Regex Block();
}
