using Orchestrator.Core;
using Orchestrator.Core.Providers;
using Xunit;

/// <summary>The project's own repository, with a folder in place of GitHub.</summary>
public class RepoTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("mao-repo").FullName;
    readonly string _hub;
    readonly Repo _repo = new() { AnyPlace = true };
    public RepoTests() { _hub = Path.Combine(_root, "hub.git"); Git(_root, "init", "-q", "--bare", "-b", "main", _hub); }
    public void Dispose()
    {
        foreach (var f in new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories)) f.IsReadOnly = false;
        Directory.Delete(_root, true);
    }
    static string Git(string dir, params string[] args)
    {
        var (code, output, err) = Processes.CaptureAsync(Processes.Info("git", args, dir), null, TimeSpan.FromSeconds(30)).Result;
        return code == 0 ? output.Trim() : throw new InvalidOperationException(err);
    }
    string Folder(string name, params (string File, string Text)[] files)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
        foreach (var (f, t) in files) { Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, f))!); File.WriteAllText(Path.Combine(dir, f), t); }
        return dir;
    }
    static string Text(string dir, string file) => File.ReadAllText(Path.Combine(dir, file)).Replace("\r\n", "\n");
    [Fact]
    public async Task A_commit_of_more_files_than_are_listed_takes_them_all_but_the_unchecked()
    {
        var dir = Folder("many", ("a.txt", "a"));
        Git(dir, "init", "-q", "-b", "main");
        for (var i = 0; i < 620; i++) File.WriteAllText(Path.Combine(dir, $"f{i:000}.txt"), "x");
        var state = await _repo.StateAsync(dir, false);
        Assert.Equal((500, 121), (state.Files!.Count, state.Hidden));
        await _repo.CommitAsync(dir, "all", [], "Test", "t@example.com", false, except: ["a.txt"]);
        Assert.Equal("620", Git(dir, "ls-files").Split('\n').Length.ToString());
        Assert.Equal("a.txt", Assert.Single((await _repo.StateAsync(dir, false)).Files!).Path);
    }

    async Task Save(string dir, string message, params string[] files) => await _repo.CommitAsync(dir, message, [.. files], "Test", "t@example.com", false);

    [Fact]
    public async Task Branches_are_explained_and_merged_into_main_only_as_the_user_says()
    {
        var a = Folder("a", ("bir.txt", "1\n"));
        await _repo.ConnectAsync(a, _hub);
        await Save(a, "İlk", "bir.txt");
        await _repo.PushAsync(a);
        await _repo.SwitchAsync(a, "yan", true);
        File.WriteAllText(Path.Combine(a, "bir.txt"), "yan\n"); File.WriteAllText(Path.Combine(a, "yeni.txt"), "2\n");
        await Save(a, "Yan iş", "bir.txt", "yeni.txt");
        await _repo.SwitchAsync(a, "main", false);
        File.WriteAllText(Path.Combine(a, "bir.txt"), "ana\n");
        await Save(a, "Ana iş", "bir.txt");
        await _repo.SwitchAsync(a, "yan", false);

        var s = await _repo.StateAsync(a, false);
        Assert.Equal(("main", 2), (s.Main, s.Lines!.Count));
        Assert.Equal(("main", false, 1, 0), (s.Lines[0].Kind, s.Lines[0].Here, s.Lines[0].Ahead, s.Lines[0].Behind));
        var yan = s.Lines[1];
        Assert.Equal(("other", true, 1, 1, 2), (yan.Kind, yan.Here, yan.Ahead, yan.Behind, yan.Files));
        Assert.Equal(["bir.txt", "yeni.txt"], (await _repo.BranchFilesAsync(a, "yan")).Select(f => f.Path));
        Assert.Contains("+yan", await _repo.BranchDiffAsync(a, "yan", "bir.txt"));

        var main = Git(a, "rev-parse", "main");
        Assert.Equal("conflict", (await Assert.ThrowsAsync<SyncQuestion>(() => _repo.MergeAsync(a, "yan", null, "Test", "t@example.com"))).Kind);
        Assert.Equal((main, "yan"), (Git(a, "rev-parse", "main"), Git(a, "branch", "--show-current"))); // Nothing moved.
        await _repo.MergeAsync(a, "yan", "main", "Test", "t@example.com");
        Assert.Equal(("main", "ana", "2"), (Git(a, "branch", "--show-current"), Text(a, "bir.txt").Trim(), Text(a, "yeni.txt").Trim()));
        Assert.Equal(0, (await _repo.StateAsync(a, false)).Lines![1].Ahead);
        await Assert.ThrowsAsync<UserError>(() => _repo.MergeAsync(a, "--abort"));
    }

    [Fact]
    public async Task The_history_and_the_text_for_a_commit_message_are_read()
    {
        var a = Folder("a", ("bir.txt", "1\n"));
        Assert.Empty(await _repo.LogAsync(a, 10));
        await _repo.ConnectAsync(a, _hub);
        Assert.Empty(await _repo.LogAsync(a, 10));
        await Save(a, "İlk", "bir.txt");
        await _repo.PushAsync(a);
        await _repo.SwitchAsync(a, "yan", true);
        File.WriteAllText(Path.Combine(a, "çok güzel.txt"), "2\n");
        await Save(a, "Yan iş", "çok güzel.txt");
        await _repo.SwitchAsync(a, "main", false);
        File.WriteAllText(Path.Combine(a, "bir.txt"), "3\n");
        await Save(a, "Ana iş", "bir.txt");
        Git(a, "merge", "-q", "--no-edit", "yan");
        var log = await _repo.LogAsync(a, 10);
        Assert.Equal(4, log.Count);
        Assert.Equal([log.Single(c => c.Subject == "Ana iş").Hash, log.Single(c => c.Subject == "Yan iş").Hash], log[0].Parents);
        Assert.Contains("HEAD -> refs/heads/main", log[0].Refs);
        Assert.Contains("refs/remotes/origin/main", log[^1].Refs);
        Assert.Equal([new("çok güzel.txt", "A")], await _repo.FilesAsync(a, log[0].Hash)); // What the merge brought in.
        Assert.Contains("+3", await _repo.DiffAsync(a, "bir.txt", log.Single(c => c.Subject == "Ana iş").Hash));
        Assert.Equal(2, (await _repo.LogAsync(a, 2)).Count);
        await Assert.ThrowsAsync<UserError>(() => _repo.FilesAsync(a, "--output=x"));

        File.WriteAllText(Path.Combine(a, "bir.txt"), "4\n"); File.WriteAllText(Path.Combine(a, ".env"), "KEY=gizli"); File.WriteAllText(Path.Combine(a, "seçilmedi.txt"), "yok\n");
        var (changes, recent) = await _repo.DescribeAsync(a, ["bir.txt", ".env"]);
        Assert.Contains("+4", changes); Assert.Contains(".env", changes); Assert.DoesNotContain("gizli", changes); Assert.DoesNotContain("seçilmedi", changes);
        Assert.Contains("Ana iş", recent);
        await Assert.ThrowsAsync<UserError>(() => _repo.DescribeAsync(a, []));
    }

    [Fact]
    public async Task A_folder_is_connected_committed_and_sent()
    {
        var a = Folder("a", ("bir.txt", "1\n"), ("alt/çok güzel.txt", "2\n"), (".env", "KEY=1"));
        Assert.False((await _repo.StateAsync(a, false)).Git);
        await _repo.ConnectAsync(a, _hub);
        var s = await _repo.StateAsync(a, true);
        Assert.Equal((_hub, "main", false), (s.Url, s.Branch, s.Commits));
        Assert.Equal([".env", "alt/çok güzel.txt", "bir.txt"], s.Files!.Select(f => f.Path));
        Assert.Contains("+1", await _repo.DiffAsync(a, "bir.txt"));

        Assert.Equal("secret", (await Assert.ThrowsAsync<SyncQuestion>(() => Save(a, "x", ".env"))).Kind);
        await Save(a, "İlk", "bir.txt", "alt/çok güzel.txt");
        s = await _repo.StateAsync(a, false);
        Assert.Equal((1, false), (s.Ahead, s.Tracked));
        Assert.Equal(".env", Assert.Single(s.Files!).Path);
        await _repo.PushAsync(a);
        Assert.Equal("İlk", Git(_hub, "log", "-1", "--format=%s", "main"));
        Assert.Equal((0, true), ((s = await _repo.StateAsync(a, false)).Ahead, s.Tracked));

        File.Delete(Path.Combine(a, "bir.txt"));
        File.WriteAllText(Path.Combine(a, "alt/çok güzel.txt"), "3\n");
        Assert.Equal(["M", "D"], (await _repo.StateAsync(a, false)).Files!.Where(f => f.Path != ".env").Select(f => f.Kind));
        Assert.Contains("+3", await _repo.DiffAsync(a, "alt/çok güzel.txt"));
        await Save(a, "Sil", "bir.txt"); // Only what was picked goes in.
        Assert.Equal("bir.txt", Git(a, "show", "--name-only", "--format=", "HEAD"));
        Assert.Contains((await _repo.StateAsync(a, false)).Files!, f => f.Path == "alt/çok güzel.txt");
    }

    [Fact]
    public async Task Connecting_never_overwrites_files()
    {
        var a = Folder("a", ("ortak.txt", "github\n"), ("yalniz-orada.txt", "x\n"));
        await _repo.ConnectAsync(a, _hub); await Save(a, "1", "ortak.txt", "yalniz-orada.txt"); await _repo.PushAsync(a);
        var b = Folder("b", ("ortak.txt", "burada\n"), ("yeni.txt", "y\n"));
        await _repo.ConnectAsync(b, _hub);
        Assert.Equal(("burada\n", "x\n"), (Text(b, "ortak.txt"), Text(b, "yalniz-orada.txt")));
        var s = await _repo.StateAsync(b, false);
        Assert.True(s.Tracked);
        Assert.Equal([("ortak.txt", "M"), ("yeni.txt", "A")], s.Files!.Select(f => (f.Path, f.Kind)));
    }

    [Fact]
    public async Task An_empty_folder_gets_the_files_byte_for_byte()
    {
        var a = Folder("a", ("bir.txt", "1\n2\n"));
        await _repo.ConnectAsync(a, _hub); await Save(a, "1", "bir.txt"); await _repo.PushAsync(a);
        var b = Folder("b");
        await _repo.ConnectAsync(b, _hub);
        Assert.Equal("1\n2\n", File.ReadAllText(Path.Combine(b, "bir.txt")));
        Assert.Empty((await _repo.StateAsync(b, false)).Files!);
    }

    [Fact]
    public async Task Two_sides_are_joined_and_a_clash_changes_nothing()
    {
        var a = Folder("a", ("bir.txt", "1\n"), ("iki.txt", "1\n"));
        await _repo.ConnectAsync(a, _hub); await Save(a, "1", "bir.txt", "iki.txt"); await _repo.PushAsync(a);
        var b = Folder("b"); await _repo.ConnectAsync(b, _hub);
        File.WriteAllText(Path.Combine(a, "bir.txt"), "a\n"); await Save(a, "a", "bir.txt"); await _repo.PushAsync(a);
        File.WriteAllText(Path.Combine(b, "iki.txt"), "b\n"); await Save(b, "b", "iki.txt");
        await Assert.ThrowsAsync<UserError>(() => _repo.PushAsync(b));
        Assert.Equal((1, 1), ((await _repo.StateAsync(b, true)) is var s ? (s.Ahead, s.Behind) : default));
        await _repo.SyncAsync(b);
        Assert.Equal(("a\n", "b\n"), (Text(b, "bir.txt"), Text(b, "iki.txt")));
        await _repo.SyncAsync(a);
        Assert.Equal("b\n", Text(a, "iki.txt"));

        File.WriteAllText(Path.Combine(a, "bir.txt"), "aa\n"); await Save(a, "aa", "bir.txt"); await _repo.PushAsync(a);
        File.WriteAllText(Path.Combine(b, "bir.txt"), "bb\n");
        await Assert.ThrowsAsync<UserError>(() => _repo.PullAsync(b)); // Not committed: git would overwrite it.
        Assert.Equal("bb\n", Text(b, "bir.txt"));
        await Save(b, "bb", "bir.txt");
        Assert.Contains("bir.txt", (await Assert.ThrowsAsync<UserError>(() => _repo.SyncAsync(b))).Message);
        Assert.Equal("bb\n", Text(b, "bir.txt"));
        Assert.False((await _repo.StateAsync(b, false)).Merging);
    }

    [Fact]
    public async Task Branches_are_made_and_switched()
    {
        var a = Folder("a", ("bir.txt", "1\n"));
        await _repo.ConnectAsync(a, _hub); await Save(a, "1", "bir.txt"); await _repo.PushAsync(a);
        await _repo.SwitchAsync(a, "yeni özellik", true);
        File.WriteAllText(Path.Combine(a, "bir.txt"), "2\n"); await Save(a, "2", "bir.txt"); await _repo.PushAsync(a);
        await _repo.SwitchAsync(a, "main", false);
        Assert.Equal("1\n", Text(a, "bir.txt"));
        File.WriteAllText(Path.Combine(a, "bir.txt"), "3\n");
        await Assert.ThrowsAsync<UserError>(() => _repo.SwitchAsync(a, "yeni-özellik", false));
        await Assert.ThrowsAsync<UserError>(() => _repo.SwitchAsync(a, "--force", false));
        var b = Folder("b"); await _repo.ConnectAsync(b, _hub);
        Assert.Equal(["main", "yeni-özellik"], (await _repo.StateAsync(b, false)).Branches!.Order());
        await _repo.SwitchAsync(b, "yeni-özellik", false);
        Assert.Equal("2\n", Text(b, "bir.txt"));
    }

    [Fact]
    public async Task Only_GitHub_addresses_are_taken()
    {
        var a = Folder("a");
        foreach (var bad in new[] { "https://example.com/a/b", "file:///c:/x", "--upload-pack=x", "" }) await Assert.ThrowsAsync<UserError>(() => new Repo().ConnectAsync(a, bad));
        Assert.False((await _repo.StateAsync(a, false)).Git);
    }
}

public class DoingTests
{
    [Fact]
    public void The_step_that_still_runs_is_shown_when_another_ends()
    {
        var seen = new List<string>();
        var steps = new OpenSteps(a => seen.Add(a.Act + ":" + a.On));
        steps.Start("1", "run", "npm test"); steps.Start("2", "read", "a.cs");
        steps.End("2"); steps.End("1");
        Assert.Equal(["run:npm test", "think:"], seen);
    }

    [Fact]
    public void Everybody_has_a_name_of_their_own()
    {
        var plan = new Plan { Tasks = [.. Enumerable.Range(1, 16).Select(i => new PlanTask { Id = "t" + i })] };
        var seats = plan.Tasks.Select(t => People.Worker(plan, t)).Concat([People.Lead("claude"), People.Lead("codex"), People.Reviewer("claude"), People.Reviewer("codex"), People.Helper(0)]).ToList();
        Assert.Equal(seats.Count, seats.Select(People.Name).Distinct().Count());
    }
}
