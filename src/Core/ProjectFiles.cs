namespace Orchestrator.Core;

/// <summary>Lists what changed on disk, without git.</summary>
public static class ProjectFiles
{
    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
        { ".git", "node_modules", "bin", "obj", ".vs", ".venv", "venv", "__pycache__", "dist", "build", "target", ".next", ".gradle" };
    const int Limit = 40000;

    public static Dictionary<string, (long Size, DateTime Time)> Scan(string root)
    {
        var result = new Dictionary<string, (long, DateTime)>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<DirectoryInfo>([new DirectoryInfo(root)]);
        while (stack.Count > 0 && result.Count < Limit)
        {
            var dir = stack.Pop();
            try
            {
                foreach (var e in dir.EnumerateFileSystemInfos())
                {
                    if (e.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (e is DirectoryInfo d) { if (!Skip.Contains(d.Name)) stack.Push(d); }
                    else if (e is FileInfo f) result[Path.GetRelativePath(root, f.FullName).Replace('\\', '/')] = (f.Length, f.LastWriteTimeUtc);
                }
            }
            catch (Exception e) when (e is UnauthorizedAccessException or IOException) { }
        }
        return result;
    }

    /// <summary>The full path of a project-relative path, or null when it leads out of the project, also through a link.</summary>
    public static string? Resolve(string root, string relative)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        string full;
        try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(relative, root)); } catch (ArgumentException) { return null; }
        if (full.Equals(root, StringComparison.OrdinalIgnoreCase)) return full;
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        // A colon after the drive names an alternate data stream.
        if (full.IndexOf(':', root.Length) >= 0) return null;
        for (var p = full; p != null && p.Length > root.Length; p = Path.GetDirectoryName(p))
            if (Path.Exists(p) && File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint)) return null;
        return full;
    }

    public static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".html"] = "text/html; charset=utf-8", [".htm"] = "text/html; charset=utf-8", [".css"] = "text/css; charset=utf-8", [".js"] = "text/javascript; charset=utf-8", [".json"] = "application/json; charset=utf-8",
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp", [".svg"] = "image/svg+xml",
        [".md"] = "text/plain; charset=utf-8", [".txt"] = "text/plain; charset=utf-8", [".csv"] = "text/plain; charset=utf-8",
    };
    public static bool Viewable(string path) => Types.ContainsKey(Path.GetExtension(path));

    public record Entry(string Name, string Path, bool Dir, long Size, DateTime Modified);

    /// <summary>One folder of the project, folders first, newest first.</summary>
    public static List<Entry> List(string root, string relative)
    {
        var dir = Resolve(root, relative);
        if (dir is null || !Directory.Exists(dir)) return [];
        return [.. new DirectoryInfo(dir).EnumerateFileSystemInfos()
            .Where(e => (e.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Hidden)) == 0 && !(e is DirectoryInfo && (Skip.Contains(e.Name) || e.Name.StartsWith('.'))))
            .Select(e => new Entry(e.Name, Path.GetRelativePath(root, e.FullName).Replace('\\', '/'), e is DirectoryInfo, (e as FileInfo)?.Length ?? 0, e.LastWriteTimeUtc))
            .OrderByDescending(e => e.Dir).ThenByDescending(e => e.Modified)];
    }

    public static List<Entry> Search(string root, string text) =>
        [.. Scan(root).Where(f => f.Key.Contains(text, StringComparison.OrdinalIgnoreCase)).OrderByDescending(f => f.Value.Time).Take(200).Select(f => new Entry(Path.GetFileName(f.Key), f.Key, false, f.Value.Size, f.Value.Time))];

    public static List<string> Diff(Dictionary<string, (long, DateTime)> before, Dictionary<string, (long, DateTime)> after) =>
        after.Where(a => !before.ContainsKey(a.Key)).Select(a => "+ " + a.Key)
            .Concat(after.Where(a => before.TryGetValue(a.Key, out var b) && b != a.Value).Select(a => "~ " + a.Key))
            .Concat(before.Keys.Where(k => !after.ContainsKey(k)).Select(k => "- " + k)).OrderBy(x => x[2..], StringComparer.OrdinalIgnoreCase).ToList();
}
