using System.Globalization;
using System.Text;

namespace Orchestrator.Core;

/// <summary>
/// Keeps the state of a project before and after a run in a private git repository inside the app's data folder.
/// The project's own repository, if any, is never touched, and projects without git work the same way.
/// </summary>
public class Snapshots(string root)
{
    // Always left out, also when the project has no .gitignore.
    const string Exclude = "node_modules/\n.venv/\nvenv/\n__pycache__/\n.vs/\n.gradle/\n.next/\nobj/\n";
    // The project's attributes must not rewrite line endings or run filters: undo has to restore the exact bytes.
    const string Attributes = "* -text -filter -ident -working-tree-encoding\n";
    readonly SemaphoreSlim _gate = new(1);

    const long MaxFile = 50_000_000;
    string LeftOut(Project p, string id) => Path.Combine(Dir(p), "left-out", id);
    string Dir(Project p) => Path.Combine(root, p.Id);

    /// <summary>A git that was stopped in the middle, for example when the app was closed, leaves its lock, and no snapshot can be taken until it is gone.
    /// Only this app works in these folders, one step at a time. A git that still holds the lock has to be older than the lock's last change.</summary>
    static void Unlock(string dir)
    {
        var file = new FileInfo(Path.Combine(dir, "index.lock"));
        if (!file.Exists) return;
        var running = System.Diagnostics.Process.GetProcessesByName("git");
        try
        {
            foreach (var git in running)
                try { if (git.StartTime.ToUniversalTime() <= file.LastWriteTimeUtc) return; }
                catch (InvalidOperationException) { } // It has just ended.
                catch (System.ComponentModel.Win32Exception) { return; } // Someone else's, and it cannot be told since when it runs.
            file.Delete();
        }
        finally { foreach (var git in running) git.Dispose(); }
    }

    async Task<string> GitAsync(Project p, string? input, params string[] args)
    {
        string[] all = ["--git-dir=" + Dir(p), "--work-tree=" + p.Path, "--literal-pathspecs", .. args];
        var env = new Dictionary<string, string>
        {
            ["GIT_AUTHOR_NAME"] = "Multi-Agent Orchestrator", ["GIT_AUTHOR_EMAIL"] = "orchestrator@localhost",
            ["GIT_COMMITTER_NAME"] = "Multi-Agent Orchestrator", ["GIT_COMMITTER_EMAIL"] = "orchestrator@localhost",
        };
        var (code, output, err) = await Processes.CaptureAsync(Processes.Info("git", all, p.Path, env), input, TimeSpan.FromMinutes(args[0] is "add" or "restore" ? 20 : 2));
        return code == 0 ? output : throw new IOException("git: " + ActivityFeed.Trim(err, 300));
    }

    /// <summary>Records all files of the project that are not ignored and returns the snapshot's id.</summary>
    public async Task<string> TakeAsync(Project p)
    {
        await _gate.WaitAsync();
        try
        {
            if (!File.Exists(Path.Combine(Dir(p), "HEAD")))
            {
                Directory.CreateDirectory(Dir(p));
                await GitAsync(p, null, "init", "-q");
                foreach (var (k, v) in new[] { ("core.autocrlf", "false"), ("core.longpaths", "true"), ("core.fsmonitor", "false"), ("core.symlinks", "false"), ("gc.auto", "0") })
                    await GitAsync(p, null, "config", k, v);
            }
            Unlock(Dir(p));
            Directory.CreateDirectory(Path.Combine(Dir(p), "info"));
            var large = ProjectFiles.Scan(p.Path).Where(f => f.Value.Size > MaxFile).Select(f => "/" + System.Text.RegularExpressions.Regex.Replace(f.Key, @"[\\*?\[\] ]", @"\$0"));
            await File.WriteAllTextAsync(Path.Combine(Dir(p), "info", "exclude"), Exclude + string.Join('\n', large) + "\n");
            await File.WriteAllTextAsync(Path.Combine(Dir(p), "info", "attributes"), Attributes);
            await GitAsync(p, null, "add", "-A");
            var tree = (await GitAsync(p, null, "write-tree")).Trim();
            var id = (await GitAsync(p, null, "commit-tree", tree, "-m", "snapshot")).Trim();
            await GitAsync(p, null, "update-ref", "refs/snapshots/" + id, id);
            // Files that exist but are not in the snapshot. If a changed .gitignore brings one in later, it must not look like a new file: undo would delete it.
            Directory.CreateDirectory(Path.Combine(Dir(p), "left-out"));
            await File.WriteAllTextAsync(LeftOut(p, id), await GitAsync(p, null, "ls-files", "-o", "-z", "--directory"));
            return id;
        }
        finally { _gate.Release(); }
    }

    public async Task<ChangeSet> CompareAsync(Project p, string before, string after)
    {
        var files = new Dictionary<string, FileChange>();
        var names = Split(await GitAsync(p, null, "diff-tree", "-r", "-z", "--no-renames", "--name-status", before, after));
        for (var i = 0; i + 1 < names.Length; i += 2) files[names[i + 1]] = new FileChange { Status = names[i][..1] is "A" or "D" ? names[i][..1] : "M", Path = names[i + 1] };
        foreach (var line in Split(await GitAsync(p, null, "diff-tree", "-r", "-z", "--no-renames", "--numstat", before, after)))
            if (line.Split('\t', 3) is [var add, var del, var path] && files.TryGetValue(path, out var f))
                (f.Added, f.Removed) = (Number(add), Number(del));
        foreach (var old in File.Exists(LeftOut(p, before)) ? Split(await File.ReadAllTextAsync(LeftOut(p, before))) : [])
            foreach (var f in files.Values.Where(f => f.Status == "A" && (f.Path.Equals(old, StringComparison.OrdinalIgnoreCase) || (old.EndsWith('/') && f.Path.StartsWith(old, StringComparison.OrdinalIgnoreCase)))).ToList())
                files.Remove(f.Path);
        return new ChangeSet { Before = before, After = after, Files = [.. files.Values.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)] };
    }

    /// <summary>The copies stay on the PC where the work was done.</summary>
    async Task RequireAsync(Project p, ChangeSet c)
    {
        try { if (File.Exists(Path.Combine(Dir(p), "HEAD"))) { await GitAsync(p, null, "cat-file", "-e", c.Before); await GitAsync(p, null, "cat-file", "-e", c.After); return; } }
        catch (IOException) { }
        throw new UserError(I18n.T("Bu değişiklikler başka bir bilgisayarda yapıldı. Farkları ve geri alma yalnızca orada var."));
    }

    public async Task<string> DiffAsync(Project p, ChangeSet c, string path)
    {
        await RequireAsync(p, c);
        if (c.Files.All(f => f.Path != path)) throw new UserError(I18n.T("Dosya bu değişikliklerde yok."));
        var text = await GitAsync(p, null, "diff", "--no-color", "--no-ext-diff", "--no-textconv", "--no-renames", c.Before, c.After, "--", path);
        return text.Length > 400_000 ? text[..400_000] + "\n" + I18n.T("… (fark çok uzun, kısaltıldı)") : text;
    }

    /// <summary>Brings files from one side of a change set to the other. Files edited since then are left alone and returned.</summary>
    public async Task<List<string>> ApplyAsync(Project p, ChangeSet c, IReadOnlyCollection<string> paths, bool undo)
    {
        await RequireAsync(p, c);
        var (from, to) = undo ? (c.After, c.Before) : (c.Before, c.After);
        // Taking a snapshot first also means that the undo itself never loses anything.
        var now = await TakeAsync(p);
        var edited = Split(await GitAsync(p, null, "diff-tree", "-r", "-z", "--no-renames", "--name-only", from, now)).ToHashSet();
        var todo = c.Files.Where(f => paths.Contains(f.Path) && !edited.Contains(f.Path)).ToList();
        // Undoing an added file and redoing a deleted one both remove it.
        var delete = todo.Where(f => f.Status == (undo ? "A" : "D")).ToList();
        var write = todo.Except(delete).ToList();
        // Delete first: with a change of case only, both names are the same file.
        foreach (var f in delete)
        {
            var full = Path.GetFullPath(Path.Combine(p.Path, f.Path));
            if (!full.StartsWith(Path.GetFullPath(p.Path) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            File.Delete(full);
            for (var d = Path.GetDirectoryName(full)!; d.Length > p.Path.Length && Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any(); d = Path.GetDirectoryName(d)!) Directory.Delete(d);
        }
        if (write.Count > 0)
            await GitAsync(p, string.Join('\0', write.Select(f => f.Path)) + "\0", "restore", "--source=" + to, "--worktree", "--pathspec-from-file=-", "--pathspec-file-nul");
        foreach (var f in todo) f.Undone = undo;
        return c.Files.Where(f => paths.Contains(f.Path) && edited.Contains(f.Path)).Select(f => f.Path).ToList();
    }

    public void Delete(Project p)
    {
        if (!Directory.Exists(Dir(p))) return;
        foreach (var f in new DirectoryInfo(Dir(p)).EnumerateFiles("*", SearchOption.AllDirectories)) f.IsReadOnly = false; // Git marks its objects read-only.
        Directory.Delete(Dir(p), true);
    }

    static string[] Split(string s) => s.TrimEnd('\r', '\n').Split('\0', StringSplitOptions.RemoveEmptyEntries);
    static int? Number(string s) => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
}
