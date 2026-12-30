using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Orchestrator.Core.Tools;

/// <summary>Which places outside the project the agents of one job may use. The project itself, and what the user named, need no question.</summary>
/// <param name="said">Everything the user wrote for this job. A folder named there is allowed.</param>
/// <param name="granted">Folders the user allowed in this chat.</param>
public sealed partial class Folders(string root, Func<string> said, Func<IReadOnlyList<string>> granted, Action<string> grant)
{
    readonly ConcurrentDictionary<string, SemaphoreSlim> _asking = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, byte> _refused = new(StringComparer.OrdinalIgnoreCase);

    static string Env(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
    static readonly string Home = Env(Environment.SpecialFolder.UserProfile);
    // Programs, their libraries and scratch space. Every command touches these, and they hold nothing of the user's.
    static readonly string[] Common =
    [
        .. new[]
        {
            Env(Environment.SpecialFolder.Windows), Env(Environment.SpecialFolder.ProgramFiles), Env(Environment.SpecialFolder.ProgramFilesX86), Path.GetTempPath(),
            Path.Combine(Env(Environment.SpecialFolder.LocalApplicationData), "Programs"), Path.Combine(Env(Environment.SpecialFolder.LocalApplicationData), "npm-cache"), Path.Combine(Env(Environment.SpecialFolder.LocalApplicationData), "pip"),
            Path.Combine(Env(Environment.SpecialFolder.ApplicationData), "npm"), Path.Combine(Home, ".nuget"), Path.Combine(Home, ".dotnet"), Path.Combine(Home, ".cargo"), Path.Combine(Home, ".rustup"),
        }.Where(p => p != "").Select(Path.TrimEndingDirectorySeparator),
    ];

    static bool Under(string path, string folder) => path.Equals(folder, StringComparison.OrdinalIgnoreCase) || path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>The skills and instructions of the CLIs themselves, in the folder of any account.</summary>
    static bool Manual(string path) => ManualPath().IsMatch(path);

    bool Free(string path, string? files) =>
        ProjectFiles.Resolve(root, path) != null || files != null && Under(path, files) || Common.Any(c => Under(path, c)) || Manual(path) || granted().Any(g => Under(path, g)) || Named(path);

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
    /// <param name="command">A command line, in which paths are looked for. This is a reading aid, not a wall: a script can hide a path.</param>
    public List<string> Outside(IEnumerable<string?> paths, string? command, string? cwd, string? files)
    {
        cwd = string.IsNullOrEmpty(cwd) ? root : cwd;
        var all = new List<string>();
        foreach (var p in paths) if (!string.IsNullOrWhiteSpace(p) && Full(p, cwd) is { } full) all.Add(full);
        if (command != null) all.AddRange(InCommand(command, cwd));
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

    static IEnumerable<string> InCommand(string command, string cwd)
    {
        command = Expand(command);
        // A command that first goes into a folder of the project counts its ".." from there.
        List<string> bases = [cwd];
        foreach (Match m in ChangesFolder().Matches(command)) if (Full(m.Groups[1].Value.Trim('"', '\''), bases[^1]) is { } to && Directory.Exists(to)) bases.Add(to);
        foreach (Match m in PathInText().Matches(command))
        {
            var found = m.Groups["q"].Success ? m.Groups["q"].Value : m.Groups["p"].Value;
            if (found.StartsWith("..", StringComparison.Ordinal))
            {
                var places = bases.Select(b => Full(found, b)).OfType<string>().ToList();
                if (places.Count == bases.Count && places.All(Exists) && places.All(p => ProjectFiles.Resolve(cwd, p) is null)) yield return places[^1];
            }
            else if (Full(found.TrimEnd('.', ':'), cwd) is { } full && (Exists(full) || Path.GetDirectoryName(full) is { } up && Directory.Exists(up))) yield return full;
        }
    }
    static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>Asks for each folder once. Other agents that need the same folder wait for the same answer.</summary>
    public async Task<bool> AllowAsync(ToolSession s, IEnumerable<string?> paths, string? command = null, string? cwd = null, string? why = null)
    {
        foreach (var folder in Outside(paths, command, cwd, s.Files))
        {
            var gate = _asking.GetOrAdd(folder, _ => new(1));
            await gate.WaitAsync(s.Ct);
            try
            {
                if (Free(folder, s.Files)) continue;
                if (_refused.ContainsKey(folder)) return false;
                var question = I18n.T("Projenin dışındaki bir klasöre erişmek istiyor:\n\n```\n{0}\n```", TeamTools.Fenced(folder, 400));
                if (s.Unattended) { s.Skipped?.Invoke(I18n.T("Proje dışındaki klasöre bakılmadı: {0}", folder)); _refused.TryAdd(folder, 0); return false; }
                if (!string.IsNullOrWhiteSpace(why ?? command)) question += "\n\n" + I18n.T("Neden:") + "\n\n```\n" + TeamTools.Fenced((why ?? command)!, 600) + "\n```";
                // This question waits as long as it takes; the other tasks go on meanwhile.
                if (await (s.AskLong ?? s.Ask)(question, [new("yes", I18n.T("Bu sohbette izin ver")), new("no", I18n.T("Reddet"))]) != "yes") { _refused.TryAdd(folder, 0); return false; }
                grant(folder);
            }
            finally { gate.Release(); }
        }
        return true;
    }

    [GeneratedRegex(@"\\\.?(claude|codex|agents)[^\\]*\\(.*\\)?(skills|commands|rules|plugins|prompts|projects|CLAUDE\.md|AGENTS\.md)(\\|$)", RegexOptions.IgnoreCase)] private static partial Regex ManualPath();
    [GeneratedRegex(@"^/([a-zA-Z])(?:/|$)")] private static partial Regex BashDrive();
    [GeneratedRegex(@"\$env:(\w+)|\$\{env:(\w+)\}|%(\w+)%|\$\{?(HOME|USERPROFILE|APPDATA|LOCALAPPDATA|OneDrive)\b\}?", RegexOptions.IgnoreCase)] private static partial Regex Variable();
    [GeneratedRegex(@"(?<![^\s""'=(;|&])~(?=[\\/\s""');|&]|$)|\$HOME\b", RegexOptions.IgnoreCase)] private static partial Regex HomeSign();
    [GeneratedRegex(@"(?:^|[;&|(\n]\s*)(?:cd|pushd|Set-Location|sl)\s+(?:/d\s+|-Path\s+|-LiteralPath\s+)?(""[^""]+""|'[^']+'|[^\s;&|)]+)", RegexOptions.IgnoreCase)] private static partial Regex ChangesFolder();
    [GeneratedRegex("""(?<=["'])(?<q>(?:[A-Za-z]:[\\/]|\\\\\w|/[A-Za-z]/|\.\.(?=[\\/"']))[^"'\r\n|<>]*)(?=["'])|(?<![\w:/\\.$*])(?<p>(?:[A-Za-z]:[\\/]|\\\\\w)[^\s"'`;|&<>(),]*|(?<=^|[\s=(])/[A-Za-z]/[^\s"'`;|&<>(),]*|\.\.(?=[\\/\s;|&)]|$)[^\s"'`;|&<>(),]*)""")] private static partial Regex PathInText();
}
