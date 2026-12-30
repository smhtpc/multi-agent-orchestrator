using System.Diagnostics;
using Orchestrator.Core;
using Xunit;

/// <summary>Two PCs with folders in place of GitHub.</summary>
public class SyncTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("mao-sync").FullName;
    readonly string _chats, _repo;

    sealed class Pc : ISyncHost
    {
        public readonly Store Store; public readonly Sync Sync; public readonly string Files;
        public readonly List<Project> All = []; public readonly Dictionary<string, Conversation> Conversations = [];
        public Pc(string root, string name)
        {
            Store = new(Path.Combine(root, name, "data"));
            Files = Directory.CreateDirectory(Path.Combine(root, name, "projeler")).FullName;
            Sync = new(Store, new Hub(), this) { AnyPlace = true };
        }
        public List<Project> Projects() => [.. All];
        public List<Conversation> Chats(string id) => [.. Conversations.Values.Where(c => c.ProjectId == id)];
        public bool Busy(string id) => Chats(id).Any(c => c.Busy);
        public Task StopAsync(string id) { foreach (var c in Chats(id)) c.Settle(); return Task.CompletedTask; }
        public void Put(Conversation c) => Conversations[c.Id] = c;
        public void Remove(Conversation c) => Conversations.Remove(c.Id);
        public void Put(Project p)
        {
            if (All.Any(x => x.Id == p.Id)) return;
            if (All.Find(x => x.Path == p.Path) is { } twin) { foreach (var c in Chats(twin.Id)) c.ProjectId = p.Id; All.Remove(twin); } // As the app does.
            All.Add(p);
        }
    }

    public SyncTests()
    {
        (_chats, _repo) = (Path.Combine(_root, "chats.git"), Path.Combine(_root, "repo.git"));
        foreach (var r in new[] { _chats, _repo }) Git(_root, "init", "-q", "--bare", "-b", "main", r);
    }
    public void Dispose()
    {
        foreach (var f in new DirectoryInfo(_root).EnumerateFiles("*", SearchOption.AllDirectories)) f.IsReadOnly = false;
        Directory.Delete(_root, true);
    }

    static string Git(string dir, params string[] args)
    {
        var (code, output, err) = Processes.CaptureAsync(Processes.Info("git", ["-c", "user.name=t", "-c", "user.email=t@t", .. args], dir), null, TimeSpan.FromSeconds(30)).Result;
        return code == 0 ? output.Trim() : throw new InvalidOperationException(err);
    }

    (Pc A, Pc B, Project P, Conversation C) Start()
    {
        var (a, b) = (new Pc(_root, "a"), new Pc(_root, "b"));
        var p = new Project { Name = "Kedi", Path = Directory.CreateDirectory(Path.Combine(a.Files, "Kedi projesi")).FullName };
        File.WriteAllText(Path.Combine(p.Path, "a.txt"), "bir\r\n");
        File.WriteAllText(Path.Combine(p.Path, "sil.txt"), "x");
        File.WriteAllText(Path.Combine(p.Path, ".gitignore"), "bin/\n");
        a.All.Add(p);
        var c = new Conversation { ProjectId = p.Id, Title = "İş", Status = "running" };
        c.Messages.Add(new ChatMessage { Author = "user", Text = "Bak: " + Path.Combine(p.Path, "a.txt") });
        c.Messages.Add(new ChatMessage { Author = "agent", Plan = new Plan { Approved = true, Tasks = [new PlanTask { Id = "t1", Status = "done" }, new PlanTask { Id = "t2", Status = "running" }] } });
        a.Conversations[c.Id] = c;
        var file = Path.Combine(a.Store.Attachments.Folder(c.Id), NewId.Short());
        Directory.CreateDirectory(file);
        File.WriteAllText(Path.Combine(file, "resim.png"), "png");
        return (a, b, p, c);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task A_folder_that_is_already_a_project_joins_the_one_of_the_other_pc(bool remembered)
    {
        var (a, b, p, c) = Start();
        await a.Sync.ConnectAsync(_chats, "Ev");
        await a.Sync.HandOverAsync(p.Id, _repo, false);
        // Cloned earlier under another name, and used here with a chat of its own.
        var own = new Project { Name = "Eski kopya", Path = Path.Combine(b.Files, "Eski kopya") };
        Git(b.Files, "clone", "-q", _repo, own.Path);
        b.All.Add(own);
        var note = new Conversation { ProjectId = own.Id, Title = "Buradaki" };
        note.Messages.Add(new ChatMessage { Author = "user", Text = "not" });
        if (remembered) b.Conversations[note.Id] = note;
        await b.Sync.ConnectAsync(_chats, "İş");
        if (remembered) await b.Sync.GetAsync(p.Id, own.Path);
        else { b.All.Remove(own); b.All.Add(new Project { Id = p.Id, Name = p.Name, Path = own.Path }); } // Joined by an earlier version, which did not write it down.
        await b.Sync.NowAsync();
        Assert.Equal(p.Id, Assert.Single(b.All).Id);
        Assert.Contains(c.Id, b.Conversations.Keys);
        if (remembered) Assert.Equal(p.Id, b.Conversations[note.Id].ProjectId); // Not lost, although it was sent with the old project.
        Assert.Contains("\"available\":[]", Json.Write(b.Sync.View()));
        await a.Sync.NowAsync();
        Assert.Contains("\"available\":[]", Json.Write(a.Sync.View()));
        if (remembered) Assert.Contains(note.Id, a.Conversations.Keys);
    }

    [Fact]
    public async Task Files_that_another_pc_cannot_get_are_named_and_come_byte_for_byte()
    {
        var (a, b, p, _) = Start();
        Assert.Empty(await a.Sync.UnsentAsync([p.Id])); // Without sync nobody is asked.
        await a.Sync.ConnectAsync(_chats, "Ev");
        Assert.Equal(["Kedi"], await a.Sync.UnsentAsync([p.Id])); // No repository yet.
        Git(p.Path, "init", "-q", "-b", "main");
        Git(p.Path, "remote", "add", "origin", _repo);
        File.WriteAllText(Path.Combine(p.Path, "a.txt"), "bir\niki\n");
        Git(p.Path, "add", "-A");
        Git(p.Path, "commit", "-qm", "x");
        Assert.Equal(["Kedi"], await a.Sync.UnsentAsync([p.Id])); // Not pushed.
        Git(p.Path, "push", "-q", "origin", "main");
        Assert.Empty(await a.Sync.UnsentAsync([p.Id]));
        Assert.Empty(await a.Sync.UnsentAsync([]));
        await a.Sync.NowAsync();
        await b.Sync.ConnectAsync(_chats, "İş");
        var (got, _) = await b.Sync.GetAsync(p.Id, b.Files); // Never handed over, so it is a plain clone.
        Assert.Equal("bir\niki\n", File.ReadAllText(Path.Combine(got.Path, "a.txt")));
        File.WriteAllText(Path.Combine(p.Path, "a.txt"), "üç\n");
        Assert.Equal(["Kedi"], await a.Sync.UnsentAsync([p.Id]));
    }

    [Fact]
    public async Task A_pc_can_be_renamed_while_it_is_connected()
    {
        var (a, b, p, _) = Start();
        await a.Sync.ConnectAsync(_chats, "Ev");
        a.Sync.Rename("DF Ofis");
        await a.Sync.NowAsync();
        Assert.Null(a.Sync.Blocked(p.Id));
        await b.Sync.ConnectAsync(_chats, "İş");
        b.Sync.Hide(p.Id, true);
        Assert.Contains("\"available\":[]", Json.Write(b.Sync.View()));
        b.Sync.Hide(p.Id, false);
        Assert.DoesNotContain("\"available\":[]", Json.Write(b.Sync.View()));
        Assert.Contains("DF Ofis", Json.Write(b.Sync.View()).Replace("\\u0020", " "));
    }

    [Fact]
    public async Task Work_goes_to_another_pc_and_back()
    {
        var (a, b, p, c) = Start();
        await a.Sync.ConnectAsync(_chats, "Ev");
        var ask = await Assert.ThrowsAsync<SyncQuestion>(() => a.Sync.HandOverAsync(p.Id, null, false));
        Assert.Equal("repo", ask.Kind);
        Assert.Equal("running", c.Status); // Nothing is stopped for a hand-over that cannot happen.
        File.WriteAllText(Path.Combine(p.Path, ".env"), "SECRET=1");
        Directory.CreateDirectory(Path.Combine(p.Path, "bin"));
        File.WriteAllText(Path.Combine(p.Path, "bin", "x.dll"), "x");
        Assert.Equal([".env"], await a.Sync.HandOverAsync(p.Id, _repo, false));
        Assert.Equal("interrupted", c.Status);
        Assert.DoesNotContain("Ev", a.Sync.Blocked(p.Id)); // It is no longer on this PC, so its own name would confuse.
        Assert.Contains("gönderdiniz", a.Sync.Blocked(p.Id));

        await b.Sync.ConnectAsync(_chats, "İş");
        Assert.Empty(b.All);
        var (got, kept) = await b.Sync.GetAsync(p.Id, b.Files);
        Assert.Null(kept);
        Assert.Null(b.Sync.Blocked(p.Id));
        Assert.Equal(Path.Combine(b.Files, "Kedi"), got.Path);
        Assert.Equal("bir\r\n", File.ReadAllText(Path.Combine(got.Path, "a.txt")));
        Assert.False(File.Exists(Path.Combine(got.Path, ".env")));
        Assert.False(Directory.Exists(Path.Combine(got.Path, "bin")));
        var there = b.Conversations[c.Id];
        Assert.Equal("Bak: " + Path.Combine(got.Path, "a.txt"), there.Messages[0].Text); // Paths follow the folder.
        Assert.Equal(("interrupted", "done", "pending"), (there.Status, there.Messages[1].Plan!.Tasks[0].Status, there.Messages[1].Plan!.Tasks[1].Status));
        Assert.Single(Directory.GetFiles(b.Store.Attachments.Folder(c.Id), "resim.png", SearchOption.AllDirectories));

        // The other PC works on: a change, a new file, a deleted one, a commit and a message.
        File.WriteAllText(Path.Combine(got.Path, "a.txt"), "iki\r\n");
        Git(got.Path, "add", "-A"); Git(got.Path, "commit", "-qm", "iki");
        File.WriteAllText(Path.Combine(got.Path, "yeni.txt"), "yeni");
        File.Delete(Path.Combine(got.Path, "sil.txt"));
        there.Messages.Add(new ChatMessage { Author = "user", Text = "Buradan devam" });
        await a.Sync.TickAsync();
        Assert.Equal(2, a.Conversations[c.Id].Messages.Count);
        await b.Sync.TickAsync();
        await a.Sync.TickAsync();
        Assert.Equal("Buradan devam", a.Conversations[c.Id].Messages[^1].Text); // The first PC can read along.
        Assert.Equal("Bak: " + Path.Combine(p.Path, "a.txt"), a.Conversations[c.Id].Messages[0].Text);
        await Assert.ThrowsAsync<UserError>(() => a.Sync.TakeAsync(p.Id, false));

        await b.Sync.HandOverAsync(p.Id, null, false);
        Assert.Null(await a.Sync.TakeAsync(p.Id, false)); // Its own files were sent before, so nothing has to be kept.
        Assert.Equal("iki\r\n", File.ReadAllText(Path.Combine(p.Path, "a.txt")));
        Assert.True(File.Exists(Path.Combine(p.Path, "yeni.txt")));
        Assert.False(File.Exists(Path.Combine(p.Path, "sil.txt")));
        Assert.True(File.Exists(Path.Combine(p.Path, ".env")) && File.Exists(Path.Combine(p.Path, "bin", "x.dll")));
        Assert.Equal(Git(got.Path, "rev-parse", "HEAD"), Git(p.Path, "rev-parse", "HEAD"));
        static IEnumerable<string> Lines(string s) => s.Split('\n').Select(l => l.Trim()).Where(l => l is not ("" or "?? .env"));
        Assert.Equal(Lines(Git(got.Path, "status", "--porcelain")), Lines(Git(p.Path, "status", "--porcelain")));
        await b.Sync.TickAsync();
        Assert.NotNull(b.Sync.Blocked(p.Id));
        Assert.Single(a.Conversations); Assert.Single(b.Conversations);
    }

    [Fact]
    public async Task Nothing_is_lost_when_a_pc_is_taken_over_by_force()
    {
        var (a, b, p, c) = Start();
        c.Settle();
        await a.Sync.ConnectAsync(_chats, "Ev");
        await a.Sync.HandOverAsync(p.Id, _repo, false);
        await b.Sync.ConnectAsync(_chats, "İş");
        var (got, _) = await b.Sync.GetAsync(p.Id, b.Files);
        // The second PC goes offline with unsent words and files; the first one takes over.
        var there = b.Conversations[c.Id];
        there.Messages.Add(new ChatMessage { Author = "user", Text = "gönderilmedi" });
        there.Status = "running";
        File.WriteAllText(Path.Combine(got.Path, "a.txt"), "gönderilmedi");
        await a.Sync.TakeAsync(p.Id, true);
        Assert.Null(a.Sync.Blocked(p.Id));
        a.Conversations[c.Id].Messages.Add(new ChatMessage { Author = "user", Text = "ev" });
        File.WriteAllText(Path.Combine(p.Path, "a.txt"), "ev");
        await a.Sync.HandOverAsync(p.Id, null, false);

        await b.Sync.TickAsync();
        Assert.NotNull(b.Sync.Blocked(p.Id));
        Assert.Equal(2, b.Conversations.Count);
        Assert.Contains(b.Conversations.Values, x => x.Id != c.Id && x.Title == "İş (İş)" && x.Messages[^1].Text == "gönderilmedi");
        Assert.Equal("ev", b.Conversations[c.Id].Messages[^1].Text);
        var kept = await b.Sync.TakeAsync(p.Id, false);
        Assert.NotNull(kept);
        Assert.Equal("gönderilmedi", Git(got.Path, "show", kept + ":a.txt"));
        Assert.Equal("ev", File.ReadAllText(Path.Combine(got.Path, "a.txt")));

        // Projects removed here stay in the repository and can be fetched again.
        b.All.Clear(); b.Conversations.Clear();
        await b.Sync.TickAsync();
        Assert.Contains("\"handed\":true", Json.Write(b.Sync.View()));
        await b.Sync.GetAsync(p.Id, got.Path);
        Assert.Equal(2, b.Conversations.Count);
    }

    [Fact]
    public async Task Two_pcs_send_at_the_same_time_and_foreign_repositories_are_refused()
    {
        var (a, b, p, _) = Start();
        await a.Sync.ConnectAsync(_chats, "Ev");
        await b.Sync.ConnectAsync(_chats, "İş");
        var q = new Project { Name = "Başka", Path = b.Files };
        b.All.Add(q);
        var d = new Conversation { ProjectId = q.Id }; d.Messages.Add(new ChatMessage { Text = "b" });
        b.Conversations[d.Id] = d;
        a.Conversations.Values.First().Messages.Add(new ChatMessage { Text = "a" });
        await Task.WhenAll(a.Sync.NowAsync(), b.Sync.NowAsync());
        var tree = Git(_chats, "ls-tree", "-r", "--name-only", "main");
        Assert.Contains(p.Id + "/chats/", tree); Assert.Contains(q.Id + "/chats/" + d.Id, tree);

        var work = Directory.CreateDirectory(Path.Combine(_root, "w")).FullName;
        Git(work, "init", "-q", "-b", "main"); File.WriteAllText(Path.Combine(work, "x"), "x"); Git(work, "add", "-A"); Git(work, "commit", "-qm", "x"); Git(work, "push", "-q", _repo, "main");
        var x = new Pc(_root, "x");
        await Assert.ThrowsAsync<UserError>(() => x.Sync.ConnectAsync(_repo, null));
        Assert.False(x.Sync.Enabled);
        var strict = new Sync(x.Store, new Hub(), x);
        await Assert.ThrowsAsync<UserError>(() => strict.ConnectAsync("https://example.com/a/b", null));
    }
}
