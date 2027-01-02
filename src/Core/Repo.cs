using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace Orchestrator.Core;

/// <param name="Kind">A new, M changed, D deleted, C both sides changed it</param>
public record RepoFile(string Path, string Kind);
public record RepoState(bool Git, string? Url = null, string? Branch = null, bool Tracked = false, int Ahead = 0, int Behind = 0, bool Commits = false, bool Merging = false,
    List<RepoFile>? Files = null, List<string>? Branches = null, string? Error = null, int Hidden = 0, List<RepoBranch>? Lines = null, string? Main = null);

/// <summary>A branch, as the user is told about it.</summary>
/// <param name="Kind">main, devam (carries unfinished work to the other PC), kept (a backup the app made) or other</param>
/// <param name="Ahead">Commits that are here and not in main; for main itself, not on GitHub</param>
/// <param name="Behind">Commits that main has and this does not; for main itself, that GitHub has</param>
public record RepoBranch(string Name, string Kind, bool Here, string Tip, int Ahead, int Behind, int Files, bool Local, bool Remote);

public record RepoCommit(string Hash, List<string> Parents, string Author, DateTimeOffset At, List<string> Refs, string Subject);

/// <summary>The git repository of a project folder, for the user's own commits. It uses the git and the GitHub sign-in of this PC.</summary>
public partial class Repo
{
    /// <summary>Tests use folders instead of GitHub.</summary>
    public bool AnyPlace { get; init; }
    const int Shown = 500;
    readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);
    readonly ConcurrentDictionary<string, (DateTimeOffset At, string? Error)> _fetched = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="look">Also asks GitHub for news, without ever showing a sign-in window.</param>
    public async Task<RepoState> StateAsync(string path, bool look)
    {
        await RequireGitAsync();
        if (!await InsideAsync(path)) return new(false);
        string? error = null;
        if (look && await UrlAsync(path) != null)
        {
            if (!_fetched.TryGetValue(path, out var last) || DateTimeOffset.UtcNow - last.At > TimeSpan.FromMinutes(2))
                last = _fetched[path] = (DateTimeOffset.UtcNow, await DoAsync(path, async () =>
                {
                    try { await GitAsync(path, ["fetch", "-q", "--prune", "origin"], minutes: 2); return (string?)null; }
                    catch (IOException e) { return I18n.T("GitHub'daki son durum alınamadı.") + " " + e.Message; }
                }));
            error = last.Error;
        }
        var state = await ReadAsync(path) with { Error = error };
        if (!state.Commits) return state;
        var (main, lines) = await LinesAsync(path, state.Branch);
        return state with { Main = main, Lines = lines };
    }

    async Task<(string Main, List<RepoBranch> Lines)> LinesAsync(string path, string? here)
    {
        var local = new Dictionary<string, string>(); var remote = new Dictionary<string, string>();
        foreach (var l in (await GitAsync(path, ["for-each-ref", "--format=%(refname) %(objectname)", "refs/heads", "refs/remotes/origin"])).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = l.Split(' ');
            if (f[0].StartsWith("refs/heads/")) local[f[0]["refs/heads/".Length..]] = f[1];
            else if (f[0] != "refs/remotes/origin/HEAD") remote[f[0]["refs/remotes/origin/".Length..]] = f[1];
        }
        var head = (await TryAsync(path, "symbolic-ref", "-q", "refs/remotes/origin/HEAD"))?.Replace("refs/remotes/origin/", "");
        bool Known(string? n) => n != null && (local.ContainsKey(n) || remote.ContainsKey(n));
        var main = Known(head) ? head! : Known("main") ? "main" : Known("master") ? "master" : here ?? "main";
        var basis = local.GetValueOrDefault(main) ?? remote.GetValueOrDefault(main);
        var lines = new List<RepoBranch>();
        foreach (var name in local.Keys.Union(remote.Keys).OrderBy(n => n != main).ThenBy(n => n != here).ThenByDescending(n => n, StringComparer.OrdinalIgnoreCase).Take(30))
        {
            var (mine, there) = (local.GetValueOrDefault(name), remote.GetValueOrDefault(name));
            // The newer of the two, when one only continues the other.
            var tip = mine is null || there != null && await TryAsync(path, "merge-base", "--is-ancestor", mine, there) != null ? there! : mine;
            var kind = name == main ? "main" : name == Sync.WorkBranch ? "devam" : name.StartsWith("orchestrator/") ? "kept" : "other";
            var (ahead, behind, files) = (0, 0, 0);
            var (from, to) = name == main ? (there, mine) : (basis, tip);
            if (from != null && to != null && await TryAsync(path, "rev-list", "--left-right", "--count", from + "..." + to) is { } n && n.Split('\t') is [var b, var a])
                (ahead, behind) = (int.Parse(a), int.Parse(b));
            if (name != main && ahead > 0) files = (await ChangedAsync(path, basis!, tip)).Count;
            lines.Add(new(name, kind, name == here, tip, ahead, behind, files, mine != null, there != null));
        }
        return (main, lines);
    }

    /// <summary>What a branch changed since it left main.</summary>
    static async Task<List<RepoFile>> ChangedAsync(string path, string main, string tip)
    {
        var parts = (await TryAsync(path, "--no-optional-locks", "diff", "--name-status", "--no-renames", "-z", main + "..." + tip, "--") ?? "").Split('\0');
        var files = new List<RepoFile>();
        for (var i = 0; i + 1 < parts.Length; i += 2) files.Add(new(parts[i + 1], parts[i].Trim() is "A" or "D" ? parts[i].Trim() : "M"));
        return files;
    }

    async Task<(string Main, RepoBranch MainLine, RepoBranch Line)> LineAsync(string path, string name)
    {
        await RequireGitAsync();
        var (main, lines) = await LinesAsync(path, (await ReadAsync(path)).Branch);
        var line = lines.Find(l => l.Name == name && l.Kind != "main");
        var top = lines.Find(l => l.Kind == "main");
        return line is null || top is null ? throw new UserError(I18n.T("Bu dal artık yok.")) : (main, top, line);
    }

    public async Task<List<RepoFile>> BranchFilesAsync(string path, string name)
    {
        var (_, main, line) = await LineAsync(path, name);
        return [.. (await ChangedAsync(path, main.Tip, line.Tip)).Take(Shown)];
    }

    public async Task<string> BranchDiffAsync(string path, string name, string file)
    {
        var (_, main, line) = await LineAsync(path, name);
        return await GitAsync(path, ["--no-optional-locks", "diff", "--no-ext-diff", "--no-color", "--no-renames", main.Tip + "..." + line.Tip, "--", Exact(file)]);
    }

    /// <summary>Takes a branch into main. When both changed the same lines, nothing changes until the user says which side stays.</summary>
    /// <param name="keep">null to ask, "main" or "branch" for the side that stays where the two differ</param>
    public Task MergeAsync(string path, string branch, string? keep = null, string? name = null, string? email = null) => DoAsync(path, async () =>
    {
        var (main, _, line) = await LineAsync(path, branch);
        if (line.Kind == "devam") throw new UserError(I18n.T("Bu dalı elle birleştirmeniz gerekmez."));
        var s = await ReadAsync(path);
        if (s.Merging) throw new UserError(I18n.T("Projede yarım kalmış bir git işlemi var. Önce onu bitirin."));
        if (s.Branch is null) throw new UserError(I18n.T("Şu anda bir dalda değilsiniz. Önce bir dala geçin."));
        await AuthorAsync(path, name, email);
        if (s.Branch != main)
            try { await GitAsync(path, ["switch", "-q", main], minutes: 10); }
            catch (IOException e) when (Overwrite().IsMatch(e.Message)) { throw new UserError(I18n.T("Commit edilmemiş değişiklikleriniz o dalda ezilirdi. Önce commit edin.")); }
        var done = false;
        try
        {
            string[] side = keep == "main" ? ["-X", "ours"] : keep == "branch" ? ["-X", "theirs"] : [];
            try { await GitAsync(path, ["merge", "-q", "--no-edit", .. side, line.Tip, "-m", $"Merge {branch} into {main}"], minutes: 10); }
            catch (IOException e) when (Overwrite().IsMatch(e.Message)) { throw new UserError(I18n.T("Commit edilmemiş değişiklikleriniz gelenlerle çakışıyor. Önce commit edin.")); }
            catch (IOException e)
            {
                var both = (await TryAsync(path, "diff", "--name-only", "--diff-filter=U") ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                await TryAsync(path, "merge", "--abort");
                if (both.Length == 0) throw new UserError(I18n.T("Birleştirilemedi:") + " " + e.Message);
                var names = string.Join(", ", both.Take(8));
                if (keep is null) throw new SyncQuestion("conflict", I18n.T("Aynı satırlar iki dalda da değişmiş: {0}. Hiçbir şey değiştirilmedi. Hangisi kalsın?", names));
                throw new UserError(I18n.T("Bu çakışma kendiliğinden çözülemiyor: {0}. Hiçbir şey değiştirilmedi. Ajanlardan iki dalı birleştirmelerini isteyin.", names));
            }
            done = true;
        }
        finally { if (!done && s.Branch != main) await TryAsync(path, "switch", "-q", s.Branch); }
        return 0;
    });

    async Task<RepoState> ReadAsync(string path, bool all = false)
    {
        var (branch, tracked, ahead, behind, commits) = ((string?)null, false, 0, 0, false);
        var files = new List<RepoFile>();
        var parts = (await GitAsync(path, ["--no-optional-locks", "status", "--porcelain=v2", "--branch", "-z", "--no-renames", "-uall", "--", "."])).Split('\0', StringSplitOptions.RemoveEmptyEntries);
        foreach (var l in parts)
        {
            var f = l.Split(' ');
            if (l.StartsWith("# branch.head ")) branch = f[2] == "(detached)" ? null : f[2];
            else if (l.StartsWith("# branch.oid ")) commits = f[2] != "(initial)";
            else if (l.StartsWith("# branch.ab ")) (tracked, ahead, behind) = (true, int.Parse(f[2][1..]), int.Parse(f[3][1..]));
            else if (l.StartsWith("? ")) files.Add(new(l[2..], "A"));
            else if (l.StartsWith("u ")) files.Add(new(l.Split(' ', 11)[10], "C"));
            else if (l.StartsWith("1 ")) files.Add(new(l.Split(' ', 9)[8], f[1].Contains('D') ? "D" : f[1].Contains('A') ? "A" : "M"));
        }
        var names = (await GitAsync(path, ["for-each-ref", "--format=%(refname)", "refs/heads", "refs/remotes/origin"])).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(x => x.Replace("refs/heads/", "").Replace("refs/remotes/origin/", "")).Where(x => x != "HEAD" && !x.StartsWith("orchestrator/")).Distinct().ToList();
        // A branch that was never sent has everything to send.
        if (!tracked && commits && branch != null && int.TryParse(await TryAsync(path, "rev-list", "--count", "HEAD", "--not", "--remotes=origin"), out var n)) ahead = n;
        return new(true, await UrlAsync(path), branch, tracked, ahead, behind, commits, await TryAsync(path, "rev-parse", "-q", "--verify", "MERGE_HEAD") != null,
            [.. files.OrderBy(f => f.Kind != "C").ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase).Take(all ? files.Count : Shown)], names, Hidden: all ? 0 : Math.Max(0, files.Count - Shown));
    }

    /// <summary>The latest commits of the current branch, of its counterpart on GitHub and of the main branch there, newest first.</summary>
    public async Task<List<RepoCommit>> LogAsync(string path, int count)
    {
        await RequireGitAsync();
        if (!await InsideAsync(path)) return [];
        var from = new List<string>();
        foreach (var r in new[] { "HEAD", "@{upstream}", "refs/remotes/origin/HEAD", "refs/remotes/origin/main", "refs/remotes/origin/master" })
            if (await TryAsync(path, "rev-parse", "-q", "--verify", r + "^{commit}") is { Length: > 0 } hash) from.Add(hash);
        if (from.Count == 0) return [];
        var text = await GitAsync(path, ["--no-optional-locks", "log", "--topo-order", "--decorate=full", "--decorate-refs-exclude=refs/heads/orchestrator/*", "--decorate-refs-exclude=refs/remotes/origin/HEAD", "-n", Math.Clamp(count, 1, 1000).ToString(),
            "--format=%H%x1f%P%x1f%an%x1f%aI%x1f%D%x1f%s%x1e", .. from.Distinct(), "--"]);
        return [.. text.Split('\x1e', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim('\r', '\n').Split('\x1f')).Where(f => f.Length == 6).Select(f =>
            new RepoCommit(f[0], [.. f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries)], f[2], DateTimeOffset.Parse(f[3], System.Globalization.CultureInfo.InvariantCulture), [.. f[4].Split(", ", StringSplitOptions.RemoveEmptyEntries)], f[5]))];
    }

    static string Commit(string hash) => Hash().IsMatch(hash) ? hash : throw new UserError("?");

    /// <summary>The files of a commit. A merge is compared with the branch it was made on.</summary>
    public async Task<List<RepoFile>> FilesAsync(string path, string hash)
    {
        var parts = (await GitAsync(path, ["--no-optional-locks", "show", "--format=", "--name-status", "--no-renames", "--first-parent", "-m", "-z", Commit(hash), "--"])).Split('\0');
        var files = new List<RepoFile>();
        for (var i = 0; i + 1 < parts.Length && files.Count < Shown; i += 2) files.Add(new(parts[i + 1], parts[i].Trim() is "A" or "D" ? parts[i].Trim() : "M"));
        return files;
    }

    /// <summary>What a commit changed in a file.</summary>
    public Task<string> DiffAsync(string path, string file, string hash) =>
        GitAsync(path, ["--no-optional-locks", "show", "--format=", "--no-ext-diff", "--no-color", "--no-renames", "--first-parent", "-m", Commit(hash), "--", Exact(file)]);

    /// <summary>The picked changes and the latest commit subjects, as text for a model that writes the commit message. Files that may hold keys are only named.</summary>
    public async Task<(string Changes, string Recent)> DescribeAsync(string path, List<string> files)
    {
        await RequireGitAsync();
        var state = await ReadAsync(path);
        var picked = (state.Files ?? []).Where(f => files.Contains(f.Path)).ToList();
        if (picked.Count == 0) throw new UserError(I18n.T("Commit'e girecek en az bir dosya seçin."));
        var text = new System.Text.StringBuilder(string.Join('\n', picked.Select(f => $"{f.Kind} {f.Path}")) + "\n");
        foreach (var f in picked)
        {
            if (text.Length > 40000) { text.Append("\n(The rest is left out.)"); break; }
            if (Sync.Secret().IsMatch(f.Path)) continue;
            var diff = await DiffAsync(path, f.Path);
            text.Append('\n').Append(diff.Length > 6000 ? diff[..6000] + "\n(cut)\n" : diff);
        }
        return (text.ToString(), state.Commits ? await TryAsync(path, "log", "-n", "12", "--no-merges", "--format=%s") ?? "" : "");
    }

    /// <summary>What changed in a file since the last commit.</summary>
    public async Task<string> DiffAsync(string path, string file)
    {
        if (await TryAsync(path, "ls-files", "--error-unmatch", "--", Exact(file)) is null)
            return (await RunAsync(await TopAsync(path), ["diff", "--no-index", "--no-ext-diff", "--no-color", "--", "NUL", file], false, 1, null)).Output; // Ends with code 1 when there is a difference.
        return await GitAsync(path, ["--no-optional-locks", "diff", "--no-ext-diff", "--no-color", "--no-renames", .. await TryAsync(path, "rev-parse", "-q", "--verify", "HEAD") is null ? (string[])["--cached"] : ["HEAD"], "--", Exact(file)]);
    }

    /// <summary>Connects the folder to a repository on GitHub. Files here are never overwritten: what differs shows up as a change.</summary>
    public Task ConnectAsync(string path, string url) => DoAsync(path, async () =>
    {
        url = Address(url);
        await RequireGitAsync();
        var there = "";
        try { there = await GitAsync(null, ["ls-remote", "--symref", url, "HEAD", "refs/heads/*"], ask: true, minutes: 5); }
        catch (IOException e) { throw new UserError(I18n.T("GitHub deposuna ulaşılamadı. Adresi, internet bağlantısını ve GitHub girişinizi denetleyin.") + "\n" + e.Message); }
        if (!await InsideAsync(path))
        {
            var empty = !Directory.EnumerateFileSystemEntries(path).Any();
            await GitAsync(path, ["init", "-q", "-b", "main"]);
            // The files come as they are in the repository. With other line endings, checks that go by the bytes of a file would fail here.
            if (empty) await GitAsync(path, ["config", "core.autocrlf", "false"]);
            await GitAsync(path, ["config", "core.longpaths", "true"]);
        }
        await GitAsync(path, ["remote", await TryAsync(path, "remote", "get-url", "origin") is null ? "add" : "set-url", "origin", url]);
        _fetched.TryRemove(path, out _);
        if (there.Trim() == "") return 0;
        await GitAsync(path, ["fetch", "-q", "--prune", "origin"], ask: true, minutes: 60);
        if (await TryAsync(path, "rev-parse", "-q", "--verify", "HEAD") != null)
        {
            if (await TryAsync(path, "symbolic-ref", "--short", "-q", "HEAD") is { } mine && await TryAsync(path, "rev-parse", "-q", "--verify", "refs/remotes/origin/" + mine) != null)
                await GitAsync(path, ["branch", "-q", "--set-upstream-to=origin/" + mine]);
            return 0;
        }
        var main = MainBranch().Match(there) is { Success: true } m ? m.Groups[1].Value : (await GitAsync(path, ["for-each-ref", "--count=1", "--format=%(refname:lstrip=3)", "refs/remotes/origin"])).Trim();
        await GitAsync(path, ["symbolic-ref", "HEAD", "refs/heads/" + main]);
        await GitAsync(path, ["reset", "-q", "origin/" + main]);
        await GitAsync(path, ["branch", "-q", "--set-upstream-to=origin/" + main]);
        // Only files that are missing here are taken from the repository.
        if ((await GitAsync(path, ["ls-files", "-d", "-z"])).TrimEnd('\r', '\n') is { Length: > 0 } missing) await GitAsync(path, ["checkout-index", "-q", "-z", "--stdin"], input: missing, minutes: 10);
        return 0;
    });

    public Task DisconnectAsync(string path) => DoAsync(path, () => GitAsync(path, ["remote", "remove", "origin"]));

    /// <param name="except">Set when the list on the screen was cut short: then every changed file is committed but these, and <paramref name="files"/> does not count.</param>
    public Task CommitAsync(string path, string message, List<string> files, string? name, string? email, bool secrets, List<string>? except = null) => DoAsync(path, async () =>
    {
        if (string.IsNullOrWhiteSpace(message)) throw new UserError(I18n.T("Ne değiştiğini kısaca yazın."));
        var s = await ReadAsync(path, all: except != null);
        if (except != null) files = [.. (s.Files ?? []).Select(f => f.Path).Except(except)];
        if (files.Count == 0) throw new UserError(I18n.T("Commit'e girecek en az bir dosya seçin."));
        if (s.Merging) throw new UserError(I18n.T("Projede yarım kalmış bir git işlemi var. Önce onu bitirin."));
        if (!secrets && files.Where(f => Sync.Secret().IsMatch(f)).ToList() is { Count: > 0 } risky) throw new SyncQuestion("secret", I18n.T("Şifre ya da anahtar içerebilecek dosyalar seçili: {0}", string.Join(", ", risky.Take(5))));
        await AuthorAsync(path, name, email);
        var list = string.Join('\0', files.Select(Exact)) + "\0";
        await GitAsync(path, ["add", "-A", "--pathspec-from-file=-", "--pathspec-file-nul"], input: list, minutes: 30);
        await GitAsync(path, ["commit", "-q", "-m", message.Trim(), "--pathspec-from-file=-", "--pathspec-file-nul"], input: list, minutes: 30);
        return 0;
    });

    public Task PushAsync(string path) => DoAsync(path, async () => { await SendAsync(path); return 0; });

    /// <summary>Takes in what is new on GitHub. When both sides changed the same lines, everything stays as it was.</summary>
    public Task PullAsync(string path, string? name = null, string? email = null) => DoAsync(path, async () => { await TakeAsync(path, name, email); return 0; });

    /// <summary>First takes in what is new, then sends what is here.</summary>
    public Task SyncAsync(string path, string? name = null, string? email = null) => DoAsync(path, async () =>
    {
        await TakeAsync(path, name, email);
        if ((await ReadAsync(path)) is { Commits: true } s && (s.Ahead > 0 || !s.Tracked)) await SendAsync(path);
        return 0;
    });

    public Task SwitchAsync(string path, string branch, bool create) => DoAsync(path, async () =>
    {
        branch = branch.Trim();
        if (create) branch = Regex.Replace(branch, @"\s+", "-");
        if (branch == "" || branch.StartsWith('-') || await TryAsync(path, "check-ref-format", "--branch", branch) is null) throw new UserError(I18n.T("Bu dal adı kullanılamaz."));
        if (create && ((await ReadAsync(path)).Branches ?? []).Contains(branch, StringComparer.OrdinalIgnoreCase)) throw new UserError(I18n.T("Bu adda bir dal zaten var."));
        try { await GitAsync(path, create ? ["switch", "-q", "-c", branch] : ["switch", "-q", branch], minutes: 10); }
        catch (IOException e) when (Overwrite().IsMatch(e.Message)) { throw new UserError(I18n.T("Commit edilmemiş değişiklikleriniz o dalda ezilirdi. Önce commit edin.")); }
        return 0;
    });

    async Task SendAsync(string path)
    {
        var s = await ReadAsync(path);
        if (s.Url is null) throw new UserError(I18n.T("Klasör bir GitHub deposuna bağlı değil."));
        if (s.Branch is null) throw new UserError(I18n.T("Şu anda bir dalda değilsiniz. Önce bir dala geçin."));
        if (!s.Commits) throw new UserError(I18n.T("Gönderilecek commit yok. Önce commit edin."));
        try { await GitAsync(path, ["push", "-q", "-u", "origin", "HEAD:refs/heads/" + s.Branch], ask: true, minutes: 60); }
        catch (IOException e) when (Rejected().IsMatch(e.Message)) { throw new UserError(I18n.T("GitHub'da burada olmayan commit'ler var. Önce onları çekin.")); }
        catch (IOException e) { throw new UserError(I18n.T("Gönderilemedi:") + " " + e.Message); }
    }

    async Task TakeAsync(string path, string? name, string? email)
    {
        var s = await ReadAsync(path);
        if (s.Url is null) throw new UserError(I18n.T("Klasör bir GitHub deposuna bağlı değil."));
        if (s.Branch is null) throw new UserError(I18n.T("Şu anda bir dalda değilsiniz. Önce bir dala geçin."));
        if (s.Merging) throw new UserError(I18n.T("Projede yarım kalmış bir git işlemi var. Önce onu bitirin."));
        try { await GitAsync(path, ["fetch", "-q", "--prune", "origin"], ask: true, minutes: 60); }
        catch (IOException e) { throw new UserError(I18n.T("GitHub deposuna ulaşılamadı. Adresi, internet bağlantısını ve GitHub girişinizi denetleyin.") + "\n" + e.Message); }
        _fetched[path] = (DateTimeOffset.UtcNow, null);
        var from = "refs/remotes/origin/" + s.Branch;
        if (await TryAsync(path, "rev-parse", "-q", "--verify", from) is null) return; // Not on GitHub yet.
        if (!s.Tracked) await TryAsync(path, "branch", "-q", "--set-upstream-to=origin/" + s.Branch);
        if (await TryAsync(path, "merge-base", "--is-ancestor", from, "HEAD") != null) return;
        var forward = await TryAsync(path, "merge-base", "--is-ancestor", "HEAD", from) != null;
        if (!forward) await AuthorAsync(path, name, email); // Joining two lines of work makes a commit.
        try { await GitAsync(path, forward ? ["merge", "-q", "--ff-only", from] : ["merge", "-q", "--no-edit", from], minutes: 10); }
        catch (IOException e) when (Overwrite().IsMatch(e.Message)) { throw new UserError(I18n.T("Commit edilmemiş değişiklikleriniz gelenlerle çakışıyor. Önce commit edin.")); }
        catch (IOException e)
        {
            var both = await TryAsync(path, "diff", "--name-only", "--diff-filter=U") ?? "";
            await TryAsync(path, "merge", "--abort");
            if (both == "") throw new UserError(I18n.T("Çekilemedi:") + " " + e.Message);
            throw new UserError(I18n.T("Aynı satırlar hem burada hem GitHub'da değişmiş: {0}. Hiçbir dosya değiştirilmedi. Ajanlardan iki tarafı birleştirmelerini isteyebilirsiniz.", string.Join(", ", both.Split('\n', StringSplitOptions.TrimEntries).Take(8))));
        }
    }

    /// <summary>A commit carries a name and an e-mail. They are asked once, for this project only, when git does not know them.</summary>
    static async Task AuthorAsync(string path, string? name, string? email)
    {
        if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(email))
        {
            await GitAsync(path, ["config", "user.name", name.Trim()]);
            await GitAsync(path, ["config", "user.email", email.Trim()]);
        }
        else if (await TryAsync(path, "config", "user.email") is null or "" || await TryAsync(path, "config", "user.name") is null or "")
            throw new SyncQuestion("author", I18n.T("Commit'lerde görünecek adınızı ve e-postanızı yazın. Herkese açık bir depoda bunları herkes görür."));
    }

    // ---- git ----

    async Task<T> DoAsync<T>(string path, Func<Task<T>> work)
    {
        var gate = _gates.GetOrAdd(path, _ => new(1));
        await gate.WaitAsync();
        try { return await work(); }
        catch (IOException e) when (e is not (FileNotFoundException or DirectoryNotFoundException)) { throw new UserError(e.Message); }
        finally { gate.Release(); }
    }

    static async Task RequireGitAsync()
    {
        try { await GitAsync(null, ["--version"]); }
        catch (System.ComponentModel.Win32Exception) { throw new SyncQuestion("git", I18n.T("Bu bilgisayarda Git kurulu değil. git-scm.com adresinden kurup yeniden deneyin.")); }
    }

    static async Task<bool> InsideAsync(string path) => await TryAsync(path, "rev-parse", "--is-inside-work-tree") == "true";
    static async Task<string> TopAsync(string path) => (await GitAsync(path, ["rev-parse", "--show-toplevel"])).Trim();
    static async Task<string?> UrlAsync(string path) => await TryAsync(path, "remote", "get-url", "origin") is { Length: > 0 } url ? Hide(url) : null;
    static string Hide(string text) => Login().Replace(text, "$1");
    // Status names files from the top of the repository, also when the project is a folder inside it.
    static string Exact(string file) => ":(top,literal)" + file;

    string Address(string url)
    {
        url = url.Trim().TrimEnd('/');
        if (AnyPlace) return url;
        if (Short().Match(url) is { Success: true } s) return $"https://github.com/{s.Groups[1].Value}/{s.Groups[2].Value}.git";
        throw new UserError(I18n.T("GitHub deposunun adresini yazın, örneğin https://github.com/ad/depo"));
    }

    static async Task<string?> TryAsync(string dir, params string[] args)
    {
        var (code, output, _) = await RunAsync(dir, args, false, 2, null);
        return code == 0 ? output.Trim() : null;
    }
    static async Task<string> GitAsync(string? dir, string[] args, bool ask = false, int minutes = 2, string? input = null)
    {
        var (code, output, error) = await RunAsync(dir, args, ask, minutes, input);
        return code == 0 ? output : throw new IOException(ActivityFeed.Trim(Hide(error.Trim() == "" ? output : error), 600));
    }
    static Task<(int Code, string Output, string Error)> RunAsync(string? dir, string[] args, bool ask, int minutes, string? input)
    {
        var env = new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0", ["LC_ALL"] = "C", ["GIT_EDITOR"] = "true" };
        if (!ask) env["GCM_INTERACTIVE"] = "never";
        return Processes.CaptureAsync(Processes.Info("git", ["-c", "core.quotePath=false", .. args], dir ?? Path.GetTempPath(), env), input, TimeSpan.FromMinutes(minutes));
    }

    [GeneratedRegex(@"^(?:https://github\.com/|git@github\.com:)?([\w-]+)/([\w.-]+?)(?:\.git)?$", RegexOptions.IgnoreCase)] private static partial Regex Short();
    [GeneratedRegex(@"^ref: refs/heads/(\S+)\s+HEAD", RegexOptions.Multiline)] private static partial Regex MainBranch();
    [GeneratedRegex(@"(https?://)[^/@\s]+@")] private static partial Regex Login();
    [GeneratedRegex("^[0-9a-f]{40,64}$")] private static partial Regex Hash();
    [GeneratedRegex("rejected|fetch first|non-fast-forward", RegexOptions.IgnoreCase)] private static partial Regex Rejected();
    [GeneratedRegex("would be overwritten", RegexOptions.IgnoreCase)] private static partial Regex Overwrite();
}
