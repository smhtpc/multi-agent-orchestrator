using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Orchestrator.Core.Tools;

/// <summary>Where the agents of one job may write. The rules are those of Claude Code's auto mode: files on this PC are read without a question; writing outside the project, and anything on a network share, is asked for once. The project itself and what the user named need no question.</summary>
/// <param name="said">Everything the user wrote for this job. A folder named there is allowed.</param>
/// <param name="granted">Folders the user allowed in this chat.</param>
public sealed partial class Folders(string root, Func<string> said, Func<IReadOnlyList<string>> granted, Action<string> grant)
{
    readonly ConcurrentDictionary<string, SemaphoreSlim> _asking = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, byte> _refused = new(StringComparer.OrdinalIgnoreCase);

    static string Env(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
    static readonly string Home = Env(Environment.SpecialFolder.UserProfile);
    // Scratch space and the caches of package managers, which hold nothing of the user's.
    static readonly string[] Common =
    [
        .. new[]
        {
            Path.GetTempPath(),
            Path.Combine(Env(Environment.SpecialFolder.LocalApplicationData), "npm-cache"), Path.Combine(Env(Environment.SpecialFolder.LocalApplicationData), "pip"),
            Path.Combine(Env(Environment.SpecialFolder.ApplicationData), "npm"), Path.Combine(Home, ".nuget"), Path.Combine(Home, ".dotnet"), Path.Combine(Home, ".cargo"), Path.Combine(Home, ".rustup"),
        }.Where(p => p != "").Select(Path.TrimEndingDirectorySeparator),
    ];

    static bool Under(string path, string folder) => path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>The notes and plans that Claude Code keeps for itself, in the folder of any account.</summary>
    static bool Own(string path) => OwnPath().IsMatch(path);
    static bool Network(string path) => path.StartsWith(@"\\", StringComparison.Ordinal);

    bool Free(string path, string? files) =>
        ProjectFiles.Resolve(root, path) != null || files != null && Under(path, files) || Common.Any(c => Under(path, c)) || Own(path) || granted().Any(g => Under(path, g)) || Named(path);

    /// <summary>True when the user wrote this path, or a folder above it, as the end of a path.</summary>
    bool Named(string path)
    {
        var text = said().Replace('/', '\\');
        for (var p = path; p != null && Path.GetPathRoot(p) != p; p = Path.GetDirectoryName(p))
            // A name can go on after a space, so a folder that does not exist counts only when the text ends it clearly.
            if (Regex.IsMatch(text, Regex.Escape(p) + (Exists(p) ? @"\\?(?![\w\\-]|\.\w)" : @"\\?(?![\w\\\s-]|\.\w)"), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return true;
        return false;
    }

    /// <summary>The folders outside the project that a step needs and nobody has allowed yet.</summary>
    /// <param name="paths">Paths the step names as such.</param>
    /// <param name="command">A command line, in which places it writes to are looked for. This is a reading aid, not a wall: a script can hide a path.</param>
    public List<string> Outside(IEnumerable<string?> paths, string? command, string? cwd, string? files, bool read = false)
    {
        cwd = string.IsNullOrEmpty(cwd) ? root : cwd;
        var all = new List<string>();
        foreach (var p in paths) if (!string.IsNullOrWhiteSpace(p) && Full(p, cwd) is { } full && (!read || Network(full))) all.Add(full);
        if (command != null) all.AddRange(InCommand(command, cwd).Where(x => !read && x.Writes || Network(x.Path)).Select(x => x.Path));
        return [.. all.Where(p => !Free(p, files)).Select(Folder).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>What the question is about: the folder, or a single file that lies directly on a drive.</summary>
    static string Folder(string path) =>
        Directory.Exists(path) || Path.GetDirectoryName(path) is not { } up || Path.GetPathRoot(path) == up ? path : up;

    static string? Full(string path, string cwd)
    {
        path = Expand(path.Trim());
        // Git Bash writes C:\ as /c/.
        if (BashDrive().Match(path) is { Success: true } m && Directory.Exists(m.Groups[1].Value + @":\")) path = m.Groups[1].Value + @":\" + path[m.Length..];
        if (path.IndexOfAny(['*', '?', '[']) is >= 0 and var star) path = path[..(path.LastIndexOfAny(['/', '\\'], star) + 1)];
        if (path == "") return null;
        try
        {
            var full = Path.GetFullPath(path, Path.GetFullPath(cwd));
            return full == Path.GetPathRoot(full) ? full : Path.TrimEndingDirectorySeparator(full);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    static string Expand(string text)
    {
        text = Variable().Replace(text, m => Environment.GetEnvironmentVariable(m.Groups.Values.Skip(1).First(g => g.Success).Value) is { Length: > 0 } v ? v : m.Value);
        return HomeSign().Replace(text, _ => Home);
    }

    static IEnumerable<(string Path, bool Writes)> InCommand(string command, string cwd)
    {
        command = Expand(command);
        // A command that first goes into a folder of the project counts its ".." from there.
        List<string> bases = [cwd];
        foreach (Match m in ChangesFolder().Matches(command)) if (Full(m.Groups[1].Value.Trim('"', '\''), bases[^1]) is { } to && Directory.Exists(to)) bases.Add(to);
        // Writing after a change of folder happens there.
        if (Writer().IsMatch(command)) foreach (var b in bases.Skip(1)) yield return (b, true);
        foreach (Match m in PathInText().Matches(command))
        {
            var found = m.Groups["q"].Success ? m.Groups["q"].Value : m.Groups["p"].Value;
            var writes = Writes(command, m.Index, m.Index + m.Length);
            if (found.StartsWith("..", StringComparison.Ordinal))
            {
                var places = bases.Select(b => Full(found, b)).OfType<string>().ToList();
                if (places.Count == bases.Count && places.All(Exists) && places.All(p => ProjectFiles.Resolve(cwd, p) is null)) yield return (places[^1], writes);
            }
            else if (Full(found.TrimEnd('.', ':'), cwd) is { } full && (Exists(full) || Path.GetDirectoryName(full) is { } up && Directory.Exists(up))) yield return (full, writes);
        }
    }

    /// <summary>Whether the command writes to the path that stands at this place in it.</summary>
    static bool Writes(string command, int from, int to)
    {
        var before = command[(command.LastIndexOfAny([';', '&', '|', '\n'], Math.Max(0, from - 1)) + 1)..from];
        if (Into().IsMatch(before)) return true;
        if (!Writer().IsMatch(before)) return false;
        // Copying reads its first path and writes the last one.
        if (!Copier().IsMatch(before)) return true;
        if (Source().IsMatch(before)) return false;
        var end = command.IndexOfAny([';', '&', '|', '\n'], to);
        return !Words().Matches((end < 0 ? command[to..] : command[to..end]).TrimStart('"', '\'')).Any(w => !w.Value.StartsWith('-') && !w.Value.StartsWith('>') && !w.Value.StartsWith("2>"));
    }
    static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    int _row, _total;
    /// <summary>Counts a step that was refused without a question. As in Claude Code, the user is asked instead after three in a row or twenty in all.</summary>
    public bool AskInstead() { lock (_asking) { if (_row < 3 && _total < 20) { _row++; _total++; return false; } _row = _total = 0; return true; } }
    public void Passed() { lock (_asking) _row = 0; }
    /// <summary>True when the user wrote this very command.</summary>
    public bool Said(string command) => said().Contains(command.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Asks for each folder once. Other agents that need the same folder wait for the same answer.</summary>
    public async Task<bool> AllowAsync(ToolSession s, IEnumerable<string?> paths, string? command = null, string? cwd = null, string? why = null, bool read = false)
    {
        foreach (var folder in Outside(paths, command, cwd, s.Files, read))
        {
            var gate = _asking.GetOrAdd(folder, _ => new(1));
            await gate.WaitAsync(s.Ct);
            try
            {
                if (Free(folder, s.Files)) continue;
                if (_refused.ContainsKey(folder)) return false;
                var shown = TeamTools.Fenced(folder, 400);
                var question = Network(folder) ? I18n.T("Ağdaki bir klasöre erişmek istiyor:\n\n```\n{0}\n```", shown) : I18n.T("Projenin dışındaki bir klasöre yazmak istiyor:\n\n```\n{0}\n```", shown);
                if (s.Unattended) { s.Skipped?.Invoke(I18n.T("Proje dışındaki klasör kullanılmadı: {0}", folder)); _refused.TryAdd(folder, 0); return false; }
                if (!string.IsNullOrWhiteSpace(why ?? command)) question += "\n\n" + I18n.T("Neden:") + "\n\n```\n" + TeamTools.Fenced((why ?? command)!, 600) + "\n```";
                // This question waits as long as it takes; the other tasks go on meanwhile.
                if (await (s.AskLong ?? s.Ask)(question, [new("yes", I18n.T("Bu sohbette izin ver")), new("no", I18n.T("Reddet"))]) != "yes") { _refused.TryAdd(folder, 0); return false; }
                grant(folder);
            }
            finally { gate.Release(); }
        }
        return true;
    }

    [GeneratedRegex(@"\\\.?claude[^\\]*\\(.*\\)?(projects\\[^\\]+\\memory|plans)(\\|$)", RegexOptions.IgnoreCase)] private static partial Regex OwnPath();
    [GeneratedRegex(@"^/([a-zA-Z])(?:/|$)")] private static partial Regex BashDrive();
    [GeneratedRegex(@"\$env:(\w+)|\$\{env:(\w+)\}|%(\w+)%|\$\{?(HOME|USERPROFILE|APPDATA|LOCALAPPDATA|OneDrive)\b\}?", RegexOptions.IgnoreCase)] private static partial Regex Variable();
    [GeneratedRegex(@"(?<![^\s""'=(;|&])~(?=[\\/\s""');|&]|$)|\$HOME\b", RegexOptions.IgnoreCase)] private static partial Regex HomeSign();
    [GeneratedRegex(@"(?:^|[;&|(\n]\s*)(?:cd|pushd|Set-Location|sl)\s+(?:/d\s+|-Path\s+|-LiteralPath\s+)?(""[^""]+""|'[^']+'|[^\s;&|)]+)", RegexOptions.IgnoreCase)] private static partial Regex ChangesFolder();
    [GeneratedRegex("""(?<=["'])(?<q>(?:[A-Za-z]:[\\/]|\\\\\w|/[A-Za-z]/|\.\.(?=[\\/"']))[^"'\r\n|<>]*)(?=["'])|(?<![\w:/\\.$*])(?<p>(?:[A-Za-z]:[\\/]|\\\\\w)[^\s"'`;|&<>(),]*|(?<=^|[\s=(])/[A-Za-z]/[^\s"'`;|&<>(),]*|\.\.(?=[\\/\s;|&)]|$)[^\s"'`;|&<>(),]*)""")] private static partial Regex PathInText();
    [GeneratedRegex(@"(?:^|[;&|(\n{]\s*|\s)(?:cp|copy|xcopy|robocopy|copy-item|cpi|mv|move|move-item|mi|ren|rename-item|rm|rmdir|rd|del|erase|remove-item|ri|mkdir|md|new-item|ni|touch|tee|tee-object|set-content|add-content|clear-content|out-file|ln|mklink|chmod|icacls|truncate|expand-archive|compress-archive|unzip|git\s+(?:clone|init)|sed\s+(?:-\w+\s+)*-i\S*)(?=\s)|(?<![\d&=-])>{1,2}(?!&)\s*(?!/dev/null|\$null|nul\b)", RegexOptions.IgnoreCase)] private static partial Regex Writer();
    [GeneratedRegex(@"(?:>{1,2}\s*|\bof=|\s(?:-o|--output|--out-dir|-OutFile|-Destination|-DestinationPath)[\s=:]+)[""']?$", RegexOptions.IgnoreCase)] private static partial Regex Into();
    [GeneratedRegex(@"(?:^|\s)(?:cp|copy|xcopy|robocopy|copy-item|cpi|ln|mklink|expand-archive|compress-archive|unzip|git\s+clone)\s", RegexOptions.IgnoreCase)] private static partial Regex Copier();
    [GeneratedRegex(@"\s-(?:Path|LiteralPath)\s+[""']?$", RegexOptions.IgnoreCase)] private static partial Regex Source();
    [GeneratedRegex(@"\S+")] private static partial Regex Words();
}
