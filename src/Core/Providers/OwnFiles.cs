namespace Orchestrator.Core.Providers;

/// <summary>Brings the user's own instructions and skills into the folder of an account. Each account has a folder of its own,
/// so its CLI would not see what the user set up for the CLI on this PC. Sign-ins and settings are never copied.</summary>
public static class OwnFiles
{
    const string List = ".orchestrator-own";
    const long MaxSize = 200L << 20;
    static readonly Lock Gate = new();

    public static void Bring(string from, string home, params string[] names)
    {
        lock (Gate)
            try
            {
                if (!Directory.Exists(home) || Path.GetFullPath(from).Equals(Path.GetFullPath(home), StringComparison.OrdinalIgnoreCase)) return;
                var wanted = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var name in names)
                {
                    var path = Path.Combine(from, name);
                    if (File.Exists(path)) wanted[name] = new(path);
                    else if (Directory.Exists(path))
                        foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", options))
                            // Folders with a dot belong to the CLI, which puts its own skills there.
                            if (Path.GetRelativePath(from, f.FullName) is var rel && !rel.Split(Path.DirectorySeparatorChar).Any(p => p.StartsWith('.'))) wanted[rel] = f;
                }
                if (wanted.Values.Sum(f => f.Length) > MaxSize) return;
                var list = Path.Combine(home, List);
                var ours = File.Exists(list) ? File.ReadAllLines(list).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
                var now = new List<string>();
                foreach (var (rel, f) in wanted)
                {
                    var target = new FileInfo(Path.Combine(home, rel));
                    if (target.Exists && !ours.Contains(rel)) continue; // The account has its own.
                    now.Add(rel);
                    if (target.Exists && target.Length == f.Length && target.LastWriteTimeUtc == f.LastWriteTimeUtc) continue;
                    target.Directory!.Create();
                    f.CopyTo(target.FullName, true);
                }
                foreach (var gone in ours.Where(o => !wanted.ContainsKey(o)))
                    if (Path.GetFullPath(Path.Combine(home, gone)).StartsWith(Path.GetFullPath(home) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) File.Delete(Path.Combine(home, gone));
                if (now.Count > 0 || ours.Count > 0) File.WriteAllLines(list, now);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // The agent works without them.
    }
}
