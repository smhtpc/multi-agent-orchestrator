using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Orchestrator.Core.Tools;

/// <summary>How to reach one MCP server. Only servers the user typed in or an agent built are stored here;
/// those found in another tool's settings are read from there each time, so that their keys are not copied.</summary>
public class Connection
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>claude, codex, desktop, custom, agent</summary>
    public string Source { get; set; } = "custom";
    public string? Command { get; set; }
    public List<string> Args { get; set; } = [];
    public string? Cwd { get; set; }
    public string? Url { get; set; }
    public string? Description { get; set; }
    /// <summary>The access key of an address, encrypted for this Windows user.</summary>
    public string? Key { get; set; }

    // Never saved and never sent to the interface.
    internal Dictionary<string, string> Env = [];
    internal Dictionary<string, string> Headers = [];
}

/// <summary>What the user chose for a connection.</summary>
public class ConnectionChoice
{
    public bool Enabled { get; set; }
    /// <summary>True when tools that may change something run without asking first.</summary>
    public bool Trusted { get; set; }
}

public class ConnectionFile
{
    public List<Connection> Own { get; set; } = [];
    public Dictionary<string, ConnectionChoice> Choices { get; set; } = [];
}

public record ConnectionView(string Id, string Name, string Source, string Detail, string? Description, bool Enabled, bool Trusted, string State, string? Error, int Tools);

/// <summary>The MCP servers the agents may use. The app connects to them itself and passes their tools on, so that every CLI
/// and every account gets the same tools and the same questions before a change.</summary>
public sealed partial class Connections(Store store, Hub ui, Func<CancellationToken, Task<List<Connection>>> discover)
{
    sealed class Live { public McpClient? Client; public List<McpTool> Tools = []; public string? Error; public readonly SemaphoreSlim Gate = new(1); }

    readonly object _gate = new();
    readonly ConnectionFile _file = store.Load<ConnectionFile>("connections");
    readonly Dictionary<string, Live> _live = [];
    List<Connection> _found = [];
    string Folder(string id) => Path.Combine(store.Root, "connections", id);

    List<Connection> All() { lock (_gate) return [.. _file.Own, .. _found]; }
    ConnectionChoice Choice(string id) { lock (_gate) return _file.Choices.GetValueOrDefault(id) ?? new(); }
    Live Of(string id) { lock (_gate) return _live.TryGetValue(id, out var l) ? l : _live[id] = new(); }

    public List<ConnectionView> View() => [.. All().Select(c =>
    {
        var l = Of(c.Id);
        var ch = Choice(c.Id);
        // Arguments can hold keys, so only the program or the host is shown.
        var detail = c.Url is { } u ? (Uri.TryCreate(u, UriKind.Absolute, out var uri) ? uri.Host : u) : Path.GetFileName(c.Command ?? "");
        return new ConnectionView(c.Id, c.Name, c.Source, detail, c.Description, ch.Enabled, ch.Trusted,
            !ch.Enabled ? "off" : l.Error != null ? "error" : l.Client is null ? "starting" : "ready", ch.Enabled ? l.Error : null, l.Tools.Count);
    })];
    void Changed() => ui.Publish(new { type = "connections", connections = View() });
    void Save() { lock (_gate) store.Save("connections", _file); }

    /// <summary>Looks again at what the other tools on this PC have set up, then starts what is switched on.</summary>
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var found = await discover(ct);
        lock (_gate) _found = [.. found.GroupBy(c => c.Id).Select(g => g.First())];
        Changed();
        await Task.WhenAll(All().Where(c => Choice(c.Id).Enabled).Select(c => OpenAsync(c, ct)));
    }

    public async Task SetAsync(string id, bool? enabled, bool? trusted)
    {
        var c = All().Find(c => c.Id == id) ?? throw new UserError(I18n.T("Bağlantı bulunamadı."));
        lock (_gate)
        {
            var ch = _file.Choices.GetValueOrDefault(id) ?? (_file.Choices[id] = new());
            if (enabled is { } on) ch.Enabled = on;
            if (trusted is { } t) ch.Trusted = t;
        }
        Save();
        if (enabled == false) await CloseAsync(id);
        Changed();
        if (enabled == true) { Of(id).Error = null; await OpenAsync(c, default); }
    }

    /// <summary>Adds a server from one line: an address, or a command with its arguments.</summary>
    public async Task AddAsync(string name, string target, string? key)
    {
        target = target.Trim();
        if (target.Length == 0) throw new UserError(I18n.T("Adres ya da komut yazın."));
        var c = new Connection { Id = NewId.Short(), Source = "custom" };
        if (Uri.TryCreate(target, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
        {
            if (u.Scheme == "http" && !u.IsLoopback) throw new UserError(I18n.T("Bu bilgisayar dışındaki adresler https ile başlamalı."));
            (c.Url, c.Key) = (target, string.IsNullOrWhiteSpace(key) ? null : Protect(key.Trim()));
        }
        else
        {
            var parts = Split(target);
            (c.Command, c.Args) = (parts[0], parts[1..]);
        }
        c.Name = string.IsNullOrWhiteSpace(name) ? c.Url != null ? u!.Host : Path.GetFileNameWithoutExtension(c.Command!) : name.Trim();
        lock (_gate) { _file.Own.Add(c); _file.Choices[c.Id] = new() { Enabled = true }; }
        Save(); Changed();
        await OpenAsync(c, default);
    }

    /// <summary>Connects a server an agent wrote, after the user allowed it. It runs from a copy outside the project, so that later
    /// edits to the project cannot change what the user allowed.</summary>
    public async Task<List<McpTool>> InstallAsync(string name, string description, string root, string folder, string command, List<string> args, bool trusted, CancellationToken ct)
    {
        Connection? old;
        lock (_gate) old = _file.Own.Find(c => c.Source == "agent" && c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var c = new Connection { Id = old?.Id ?? NewId.Short(), Name = name, Source = "agent", Description = description, Command = command, Args = args };
        c.Cwd = Path.Combine(Folder(c.Id), DateTime.UtcNow.ToString("yyyyMMddHHmmssfff"));
        try
        {
            Copy(folder, c.Cwd);
            (c.Command, c.Args) = (Moved(command, root, folder, c.Cwd), [.. args.Select(a => Moved(a, root, folder, c.Cwd))]);
            var client = await StartAsync(c, ct);
            List<McpTool> tools;
            try { tools = await client.ToolsAsync(ct); if (tools.Count == 0) throw new McpException(I18n.T("Sunucu hiçbir araç sunmuyor.")); }
            catch { await client.DisposeAsync(); throw; }
            await CloseAsync(c.Id);
            var l = Of(c.Id);
            (l.Client, l.Tools, l.Error) = (client, tools, null);
        }
        catch { Remove(c.Cwd); throw; }
        lock (_gate)
        {
            if (old != null) _file.Own.Remove(old);
            _file.Own.Add(c);
            var ch = _file.Choices.GetValueOrDefault(c.Id) ?? (_file.Choices[c.Id] = new());
            (ch.Enabled, ch.Trusted) = (true, trusted);
        }
        if (old?.Cwd is { } gone) Remove(gone);
        Save(); Changed();
        return Of(c.Id).Tools;
    }

    public async Task DeleteAsync(string id)
    {
        lock (_gate) { if (_file.Own.RemoveAll(c => c.Id == id) == 0) throw new UserError(I18n.T("Bu bağlantı başka bir aracın ayarından geliyor. Buradan yalnızca kapatılabilir.")); _file.Choices.Remove(id); }
        await CloseAsync(id);
        Save(); Changed();
        Remove(Folder(id));
    }

    /// <summary>Points a path in the original folder to the copy. A path elsewhere in the project would stay editable, so it is refused.</summary>
    public static string Moved(string value, string root, string folder, string copy)
    {
        string full;
        try { full = Path.GetFullPath(value, folder); } catch (ArgumentException) { return value; }
        if (!File.Exists(full) && !Directory.Exists(full)) return value;
        if (full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return Path.Combine(copy, Path.GetRelativePath(folder, full));
        if (full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new McpException($"{value} is outside the server's folder. Put everything the server needs into that folder.");
        return value;
    }

    static void Remove(string dir) { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }

    static void Copy(string from, string to)
    {
        long total = 0;
        void Walk(DirectoryInfo dir, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var e in dir.EnumerateFileSystemInfos())
            {
                if (e.Attributes.HasFlag(FileAttributes.ReparsePoint) || e.Name is ".git" or "__pycache__") continue;
                if (e is DirectoryInfo d) Walk(d, Path.Combine(target, d.Name));
                else if (e is FileInfo f)
                {
                    if ((total += f.Length) > 300_000_000) throw new McpException("The folder is larger than 300 MB. Keep the server in a folder of its own.");
                    f.CopyTo(Path.Combine(target, f.Name));
                }
            }
        }
        Walk(new DirectoryInfo(from), to);
    }

    static async Task<McpClient> StartAsync(Connection c, CancellationToken ct)
    {
        if (c.Url is { } url)
        {
            var headers = new Dictionary<string, string>(c.Headers);
            if (c.Key is { } key) headers["Authorization"] = "Bearer " + Unprotect(key);
            return await McpAddress.StartAsync(url, headers, ct);
        }
        var cwd = c.Cwd is { } d && Directory.Exists(d) ? d : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return await McpProgram.StartAsync(c.Command!, c.Args, cwd, c.Env, ct);
    }

    async Task<Live> OpenAsync(Connection c, CancellationToken ct)
    {
        var l = Of(c.Id);
        await l.Gate.WaitAsync(ct);
        try
        {
            if (l.Client?.Alive == true) return l;
            if (l.Client is { } dead) { l.Client = null; await dead.DisposeAsync(); }
            if (!Choice(c.Id).Enabled) return l;
            try
            {
                var client = await StartAsync(c, ct);
                try { l.Tools = await client.ToolsAsync(ct); }
                catch { await client.DisposeAsync(); throw; }
                (l.Client, l.Error) = (client, null);
            }
            catch (McpException e) { l.Error = e.Message; }
        }
        finally { l.Gate.Release(); }
        Changed();
        return l;
    }

    async Task CloseAsync(string id)
    {
        var l = Of(id);
        await l.Gate.WaitAsync();
        try { if (l.Client is { } c) { l.Client = null; await c.DisposeAsync(); } (l.Tools, l.Error) = ([], null); }
        finally { l.Gate.Release(); }
    }

    // ---- for the agents ----

    public sealed record Offered(string Name, Connection Connection, McpTool Tool, bool Trusted);

    /// <summary>The tools of every connection that is on. A server that does not start is left out, not waited for.</summary>
    public async Task<List<Offered>> ToolsAsync(CancellationToken ct)
    {
        var on = All().Where(c => Choice(c.Id).Enabled).ToList();
        await Task.WhenAll(on.Where(c => Of(c.Id).Error is null).Select(async c => { try { await OpenAsync(c, ct).WaitAsync(TimeSpan.FromSeconds(25), ct); } catch (TimeoutException) { } }));
        var list = new List<Offered>();
        var used = new HashSet<string>();
        foreach (var c in on.Where(c => Of(c.Id).Client != null))
            foreach (var t in Of(c.Id).Tools)
            {
                // Models accept at most 64 characters, and the CLIs put "mcp__team__" in front.
                var name = NotName().Replace(c.Name.ToLowerInvariant(), "_").Trim('_') is { Length: > 0 } s ? $"{s[..Math.Min(16, s.Length)]}__{NotName().Replace(t.Name, "_")}" : "mcp__" + NotName().Replace(t.Name, "_");
                name = name[..Math.Min(48, name.Length)];
                for (var n = 2; !used.Add(name); n++) name = name[..Math.Min(46, name.Length)] + n;
                list.Add(new(name, c, t, Choice(c.Id).Trusted));
            }
        return list;
    }

    public async Task<JsonElement> CallAsync(Offered o, JsonElement args, CancellationToken ct)
    {
        var l = await OpenAsync(o.Connection, ct);
        return l.Client is { } c ? await c.CallToolAsync(o.Tool.Name, args, ct) : throw new McpException(l.Error ?? I18n.T("Bağlantı kapalı."));
    }

    // ---- reading other tools' settings ----

    /// <summary>Reads the "mcpServers" object that Claude Code and the Claude app use.</summary>
    public static IEnumerable<Connection> FromClaude(string file, string source)
    {
        JsonElement servers;
        try { using var d = JsonDocument.Parse(File.ReadAllText(file)); if (d.RootElement.Obj("mcpServers") is not { ValueKind: JsonValueKind.Object } s) yield break; servers = s.Clone(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { yield break; }
        foreach (var p in servers.EnumerateObject())
            if (p.Value.Str("url") is not null || p.Value.Str("command") is not null)
                yield return new Connection
                {
                    Id = $"{source}:{p.Name}", Name = p.Name, Source = source, Command = p.Value.Str("command"), Url = p.Value.Str("url"), Args = p.Value.Strings("args"),
                    Env = Pairs(p.Value.Obj("env")), Headers = Pairs(p.Value.Obj("headers")),
                };
    }

    /// <summary>Reads the output of "codex mcp list --json".</summary>
    public static List<Connection> FromCodex(string json)
    {
        var list = new List<Connection>();
        using var d = JsonDocument.Parse(json);
        foreach (var s in d.RootElement.EnumerateArray())
        {
            // The Codex app's own helpers work only inside that app.
            if (s.Str("name") is not { } name || name is "node_repl" or "cua_repl" or "codex_app" || s.Obj("transport") is not { } t) continue;
            var c = new Connection { Id = "codex:" + name, Name = name, Source = "codex", Command = t.Str("command"), Url = t.Str("url"), Args = t.Strings("args"), Cwd = t.Str("cwd"), Env = Pairs(t.Obj("env")), Headers = Pairs(t.Obj("http_headers")) };
            if (t.Str("bearer_token_env_var") is { } v && Environment.GetEnvironmentVariable(v) is { } token) c.Headers["Authorization"] = "Bearer " + token;
            if (c.Command != null || c.Url != null) list.Add(c);
        }
        return list;
    }

    static Dictionary<string, string> Pairs(JsonElement? e) => e is { ValueKind: JsonValueKind.Object } o
        ? o.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String).ToDictionary(p => p.Name, p => p.Value.GetString()!) : [];

    /// <summary>Splits a command line. Quotes group words; a backslash is an ordinary character, as in Windows paths.</summary>
    public static List<string> Split(string line) =>
        [.. Word().Matches(line).Select(m => m.Value.Replace("\"", "")).Where(s => s.Length > 0).DefaultIfEmpty(line)];

    static string Protect(string s) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser));
    static string Unprotect(string s) => Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser));

    [GeneratedRegex("[^A-Za-z0-9_-]+")] private static partial Regex NotName();
    [GeneratedRegex("(?:\"[^\"]*\"|[^\\s\"])+")] private static partial Regex Word();
}
