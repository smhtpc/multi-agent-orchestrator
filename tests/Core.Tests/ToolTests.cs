using System.Collections.Concurrent;
using System.Text.Json;
using Orchestrator.Core;
using Orchestrator.Core.Providers;
using Orchestrator.Core.Tools;
using Xunit;

public sealed class ToolTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("mao-tools").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    static JsonElement J(string json) { using var d = JsonDocument.Parse(json); return d.RootElement.Clone(); }

    [Theory]
    [InlineData("button", "Satın al", true)]
    [InlineData("button", "KALDIR", true)]
    [InlineData("button", "SİL", true)]
    [InlineData("link", "Aboneliği iptal et", true)]
    [InlineData("button", "Send message", true)]
    [InlineData("button", "Удалить", true)]
    [InlineData("button", "İzin ver", true)]
    [InlineData("button", "", true)]
    [InlineData("link", "", false)]
    [InlineData("button", "Menü", false)]
    [InlineData("button", "Vazgeç", false)]
    [InlineData("link", "Silikon kılıf modelleri", true)] // Asking once too often is the safe side.
    [InlineData("link", "Ayrıntılar", false)]
    public void Presses_with_consequences_are_recognized(string kind, string label, bool asks) =>
        Assert.Equal(asks, BrowserTab.Consequence(new(kind, label, "", false, false, "")) != null);

    [Fact]
    public void Forms_and_enter_ask_unless_they_only_search()
    {
        Assert.NotNull(BrowserTab.Consequence(new("button", "Tamam", "submit", true, false, "")));
        Assert.NotNull(BrowserTab.Consequence(new("field", "Mesaj", "textarea", false, false, ""), enter: true));
        Assert.Null(BrowserTab.Consequence(new("field", "Ara", "search", false, false, ""), enter: false));
    }

    [Fact]
    public void Paths_cannot_leave_the_project()
    {
        File.WriteAllText(Path.Combine(_dir, "a.txt"), "x");
        Assert.NotNull(ProjectFiles.Resolve(_dir, "a.txt"));
        Assert.NotNull(ProjectFiles.Resolve(_dir, ""));
        foreach (var bad in new[] { "../x", "..", @"C:\Windows\win.ini", "a.txt:gizli", _dir + "2/x", "a/../../x" }) Assert.Null(ProjectFiles.Resolve(_dir, bad));
    }

    [Fact]
    public void A_copied_server_runs_only_from_its_copy()
    {
        var folder = Path.Combine(_dir, "sunucu");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "server.py"), "");
        File.WriteAllText(Path.Combine(_dir, "ortak.py"), "");
        Assert.Equal(@"X:\kopya\server.py", Connections.Moved("server.py", _dir, folder, @"X:\kopya"));
        Assert.Equal(@"X:\kopya\server.py", Connections.Moved(Path.Combine(folder, "server.py"), _dir, folder, @"X:\kopya"));
        Assert.Equal("--port", Connections.Moved("--port", _dir, folder, @"X:\kopya"));
        Assert.Throws<McpException>(() => Connections.Moved("../ortak.py", _dir, folder, @"X:\kopya"));
    }

    [Fact]
    public void Commands_are_split_and_other_tools_settings_are_read()
    {
        Assert.Equal([@"C:\Program Files\x\a.exe", "--dir", "a b"], Connections.Split("\"C:\\Program Files\\x\\a.exe\" --dir \"a b\""));
        var codex = Connections.FromCodex("""[{"name":"node_repl","transport":{"type":"stdio","command":"x"}},{"name":"bim","transport":{"type":"stdio","command":"b.exe","args":["1"],"env":{"K":"V"},"cwd":null}},{"name":"web","transport":{"type":"streamable_http","url":"https://a/mcp","http_headers":{"X":"1"}}}]""");
        Assert.Equal(["codex:bim", "codex:web"], codex.Select(c => c.Id));
        var file = Path.Combine(_dir, "claude.json");
        File.WriteAllText(file, """{"mcpServers":{"a":{"command":"npx","args":["-y","p"]},"b":{"type":"http","url":"https://b"},"bozuk":{}}}""");
        Assert.Equal(["a", "b"], Connections.FromClaude(file, "claude").Select(c => c.Name));
        Assert.Empty(Connections.FromClaude(Path.Combine(_dir, "yok.json"), "claude"));
    }

    [Fact]
    public async Task An_access_key_is_neither_shown_nor_stored_in_the_clear()
    {
        _ = Tools(out var c);
        await c.AddAsync("a", "http://127.0.0.1:9/mcp", "gizli-anahtar");
        Assert.DoesNotContain("gizli-anahtar", Json.Write(c.View()));
        Assert.DoesNotContain("gizli-anahtar", File.ReadAllText(Path.Combine(_dir, "connections.json")));
    }

    [Fact]
    public void The_next_time_of_a_schedule_is_in_local_time_and_on_a_chosen_day()
    {
        var now = new DateTimeOffset(new DateTime(2026, 12, 29, 9, 0, 0, DateTimeKind.Local)); // A Tuesday.
        DateTime Next(string time, params int[] days) => new Schedule { Time = time, Days = [.. days] }.Next(now)!.Value.LocalDateTime;
        Assert.Equal(new DateTime(2026, 12, 29, 9, 30, 0), Next("09:30"));
        Assert.Equal(new DateTime(2026, 12, 30, 9, 0, 0), Next("09:00")); // The same minute has already started.
        Assert.Equal(new DateTime(2027, 1, 4, 8, 0, 0), Next("08:00", 1));
        Assert.Equal(new DateTime(2027, 1, 5, 8, 0, 0), Next("08:00", 2));
        Assert.Null(new Schedule { Time = "25:00" }.Next(now));
    }

    [Fact]
    public void Due_work_starts_once_and_waits_while_the_project_is_busy()
    {
        var busy = true;
        var started = new List<string>();
        var s = new Schedules(new Store(_dir), new Hub(), x => { if (busy) return null; started.Add(x.Request); return "sohbet"; });
        s.Put(new Schedule { ProjectId = "p", Request = "Özet çıkar", Time = "09:00" });
        var due = s.All[0].NextAt!.Value;
        s.Tick(due.AddMinutes(-1));
        s.Tick(due.AddDays(3)); // The app was closed for days, then the project was busy.
        Assert.Empty(started);
        busy = false;
        s.Tick(due.AddDays(3));
        s.Tick(due.AddDays(3));
        Assert.Equal(["Özet çıkar"], started);
        Assert.True(s.All[0].NextAt > due.AddDays(3));
        Assert.Throws<UserError>(() => s.Put(new Schedule { Request = "x", Time = "?" }));
    }

    TeamTools Tools(out Connections c)
    {
        c = new Connections(new Store(_dir), new Hub(), _ => Task.FromResult(new List<Connection>()));
        return new TeamTools(c, new WebBrowser(Path.Combine(_dir, "browser"), _ => { })) { Url = "http://test" };
    }

    [Fact]
    public async Task A_session_ends_with_its_agent_and_a_reviewer_cannot_add_anything()
    {
        var tools = Tools(out _);
        ProjectView? pinned = null;
        ToolSession Session(bool add) => new()
        {
            Project = new Project { Path = _dir }, Ask = (_, _) => Task.FromResult("no"), Log = (_, _) => { }, Allowed = new ConcurrentDictionary<string, byte>(), Folders = Places(_dir), Pin = v => pinned = v, CanAdd = add,
        };
        var access = tools.Open(Session(true))!;
        var s = tools.Find(access.Token)!;
        async Task<string> Call(ToolSession who, string name, string args) =>
            (await tools.HandleAsync(who, J("""{"id":1,"method":"tools/call","params":{"name":"NAME","arguments":ARGS}}""".Replace("NAME", name).Replace("ARGS", args)), default))!.ToJsonString(Json.Options);
        var list = (await tools.HandleAsync(s, J("""{"id":"a","method":"tools/list"}"""), default))!.ToJsonString();
        Assert.Contains("browser_open", list); Assert.Contains("connection_add", list);
        Assert.DoesNotContain("connection_add", (await tools.HandleAsync(Session(false), J("""{"id":1,"method":"tools/list"}"""), default))!.ToJsonString());

        File.WriteAllText(Path.Combine(_dir, "pano.html"), "<h1>x</h1>");
        Assert.Contains("\"isError\":true", await Call(Session(false), "view_pin", """{"path":"pano.html","title":"Pano"}"""));
        Assert.Contains("\"isError\":true", await Call(s, "view_pin", """{"path":"../pano.html","title":"Pano"}"""));
        Assert.Contains("\"isError\":false", await Call(s, "view_pin", """{"path":"pano.html","title":"Pano"}"""));
        Assert.Equal("pano.html", pinned!.Path);

        // A refusal keeps the program from ever starting.
        Directory.CreateDirectory(Path.Combine(_dir, "sunucu"));
        Assert.Contains("does not want", await Call(s, "connection_add", """{"name":"x","description":"","folder":"sunucu","command":"cmd","args":[]}"""));
        Assert.Contains("folder of its own", await Call(s, "connection_add", """{"name":"x","description":"","folder":".","command":"cmd","args":[]}"""));
        Assert.Contains("No page is open", await Call(s, "browser_click", """{"element":1,"effect":"none"}"""));
        Assert.Null(await tools.HandleAsync(s, J("""{"method":"notifications/initialized"}"""), default));

        tools.Close(access);
        Assert.Null(tools.Find(access.Token));
    }

    [Fact]
    public async Task Agents_look_into_archives_and_unpack_only_into_the_project()
    {
        var tools = Tools(out _);
        var project = Directory.CreateDirectory(Path.Combine(_dir, "proje")).FullName;
        var files = Directory.CreateDirectory(Path.Combine(_dir, "ekler")).FullName;
        var asked = 0;
        async Task<string> Call(bool look, string name, object args) =>
            (await tools.HandleAsync(new ToolSession
            {
                Project = new Project { Path = project }, Files = files, ReadOnly = look, Ask = (_, _) => { asked++; return Task.FromResult("no"); }, Log = (_, _) => { }, Allowed = new ConcurrentDictionary<string, byte>(), Folders = Places(project), Pin = _ => { },
            }, JsonSerializer.SerializeToElement(new { id = 1, method = "tools/call", @params = new { name, arguments = args } }), default))!["result"]!.ToJsonString(Json.Options);

        var zip = Path.Combine(files, "a.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            foreach (var n in new[] { "src/oku.txt", "../kacak.txt", ".git/hooks/x", "src/.GIT/config", "C:/kacak2.txt", "var.txt" })
                using (var w = new StreamWriter(z.CreateEntry(n).Open())) w.Write("merhaba " + n);
        File.WriteAllText(Path.Combine(project, "var.txt"), "eski");
        Assert.Contains("src/oku.txt", await Call(true, "archive_list", new { path = zip }));
        Assert.Contains("merhaba src/oku.txt", await Call(true, "archive_read", new { path = zip, file = "src/oku.txt" }));
        Assert.Contains("\"isError\":true", await Call(true, "archive_extract", new { path = zip, to = "." }));
        Assert.False(Directory.Exists(Path.Combine(project, "src")));
        Assert.Contains("Unpacked 1 files", await Call(false, "archive_extract", new { path = zip, to = "." }));
        Assert.Equal("eski", File.ReadAllText(Path.Combine(project, "var.txt")));
        Assert.Equal(["src\\oku.txt", "var.txt"], Directory.GetFiles(project, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(project, f)).Order());
        Assert.False(File.Exists(Path.Combine(_dir, "kacak.txt")));
        Assert.Contains("inside the project", await Call(false, "archive_extract", new { path = zip, to = "../dis" }));

        var tar = Path.Combine(project, "b.tar.gz");
        using (var g = new System.IO.Compression.GZipStream(File.Create(tar), System.IO.Compression.CompressionLevel.Fastest))
            System.Formats.Tar.TarFile.CreateFromDirectory(Path.Combine(project, "src"), g, false);
        Assert.Contains("merhaba", await Call(true, "archive_read", new { path = "b.tar.gz", file = "oku.txt" }));

        Assert.Equal(0, asked);
        Directory.CreateDirectory(Outside);
        File.Copy(zip, Path.Combine(Outside, "disarida.zip"), true);
        Assert.Contains("\"isError\":true", await Call(true, "archive_list", new { path = Path.Combine(Outside, "disarida.zip") }));
        Assert.Equal(1, asked);
    }

    // Temporary folders are open to every agent, so "outside" is a folder that is not one.
    static readonly string Outside = Path.Combine(AppContext.BaseDirectory, "disarida");
    static Folders Places(string project, string said = "") { var granted = new List<string>(); return new(project, () => said, () => granted, granted.Add); }

    [Fact]
    public async Task Only_a_folder_outside_the_project_is_asked_for_and_only_once()
    {
        var tools = Tools(out _);
        var project = Directory.CreateDirectory(Path.Combine(Outside, "proje")).FullName;
        string other = Directory.CreateDirectory(Path.Combine(Outside, "baska")).FullName, named = Directory.CreateDirectory(Path.Combine(Outside, "adi gecen")).FullName, third = Directory.CreateDirectory(Path.Combine(Outside, "ucuncu")).FullName;
        Directory.CreateDirectory(Path.Combine(project, "src"));
        var asked = new List<string>(); var skipped = new List<string>(); var answer = "yes";
        var places = Places(project, $"Şuraya da bak: {named}, sonra bitir. Adı benzeyen: {third}-eski");
        ToolSession Session(bool look = false, bool alone = false) => new()
        {
            Project = new Project { Path = project }, ReadOnly = look, Unattended = alone, Log = (_, _) => { }, Allowed = new ConcurrentDictionary<string, byte>(), Pin = _ => { }, Folders = places, Skipped = skipped.Add,
            Ask = (_, _) => throw new InvalidOperationException(), AskLong = (q, _) => { asked.Add(q); return Task.FromResult(answer); },
        };
        var s = Session();
        async Task<string> Before(ToolSession x, string tool, object input) => (await TeamTools.BeforeToolAsync(x, JsonSerializer.SerializeToElement(new { tool_name = tool, tool_input = input, cwd = project }))).ToJsonString();
        foreach (var free in new[] { "npm install", "git push origin HEAD", "cd src && ls ..", "dotnet build -o bin/x 2>/dev/null", "curl https://example.com/a", @"type C:\Windows\win.ini", $"cat \"{project}\\a.txt\"", $"dir \"{named}\"" })
            Assert.Equal("{}", await Before(s, "Bash", new { command = free }));
        Assert.Equal("{}", await Before(s, "Read", new { file_path = Path.Combine(project, "a.txt") }));
        Assert.Contains("allow", await Before(s, "Read", new { file_path = Path.Combine(named, "a.txt") }));
        Assert.Empty(asked);

        Assert.Contains("allow", await Before(s, "Read", new { file_path = Path.Combine(other, "a.txt") }));
        Assert.Contains(other, Assert.Single(asked));
        Assert.Equal("{}", await Before(s, "PowerShell", new { command = $"Get-ChildItem \"{other}\" -Recurse" }));
        Assert.True(await TeamTools.PermitAsync(s, new("npm install", [project], project, "network")));
        Assert.Single(asked);

        answer = "no";
        foreach (var command in new[] { $"ls '{third}'", "ls ../ucuncu", "\"/" + char.ToLower(third[0]) + third[2..].Replace('\\', '/') + "/x\"" }) Assert.True((await Before(s, "Bash", new { command = "cat " + command })).Contains("deny"), command);
        Assert.False(await TeamTools.PermitAsync(s, new("x", [third], project, null)));
        Assert.Equal(2, asked.Count); // A refusal stands.
        Assert.False(await TeamTools.PermitAsync(Session(look: true), new("x", [], project, null)));

        // Nobody is there: it is left out and reported.
        var fourth = Directory.CreateDirectory(Path.Combine(Outside, "dorduncu")).FullName;
        Assert.Contains("deny", await Before(Session(alone: true), "Glob", new { path = fourth, pattern = "*" }));
        Assert.Contains(fourth, Assert.Single(skipped));
        Assert.Equal(2, asked.Count);

        var looking = (await tools.HandleAsync(Session(look: true), J("""{"id":1,"method":"tools/list"}"""), default))!.ToJsonString();
        Assert.Contains("archive_read", looking); Assert.Contains("folder_ask", looking);
        foreach (var no in new[] { "archive_extract", "browser_open", "view_pin", "connection_add" }) Assert.DoesNotContain(no, looking);
    }

    [Fact]
    public void Own_skills_reach_every_account_and_nothing_else_does()
    {
        string own = Path.Combine(_dir, "own"), home = Directory.CreateDirectory(Path.Combine(_dir, "home")).FullName;
        void Write(string root, string file, string text) { var p = Path.Combine(root, file); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, text); }
        Write(own, "CLAUDE.md", "kural"); Write(own, @"skills\a\SKILL.md", "a"); Write(own, @"skills\.system\s.md", "s"); Write(own, ".credentials.json", "gizli"); Write(own, "settings.json", "{}");
        Write(home, @"skills\b\SKILL.md", "b");
        void Bring() => Orchestrator.Core.Providers.OwnFiles.Bring(own, home, "CLAUDE.md", "skills");
        Bring();
        Assert.Equal("a", File.ReadAllText(Path.Combine(home, @"skills\a\SKILL.md")));
        Assert.False(File.Exists(Path.Combine(home, ".credentials.json")) || File.Exists(Path.Combine(home, "settings.json")) || Directory.Exists(Path.Combine(home, @"skills\.system")));
        Write(own, "CLAUDE.md", "yeni kural"); Directory.Delete(Path.Combine(own, "skills"), true);
        Bring();
        Assert.Equal("yeni kural", File.ReadAllText(Path.Combine(home, "CLAUDE.md")));
        Assert.False(File.Exists(Path.Combine(home, @"skills\a\SKILL.md")));
        Assert.True(File.Exists(Path.Combine(home, @"skills\b\SKILL.md"))); // The account's own skill stays.
    }

    sealed class FakeDesktop : IDesktop
    {
        public List<DesktopWindow> Open = []; public List<string> Did = []; public bool Native = true; public string Label = "Kaydet";
        public string? Find(string program, string root) => program == "yok" ? null : program.Contains('\\') ? program : Path.Combine(root, program);
        public Task<(int, long, int?, string?)> StartAsync(string path, IReadOnlyList<string> args, string folder, CancellationToken ct) { Did.Add("start"); Open.Add(new(Open.Count + 1, "P", path, 100 + Open.Count, 5)); return Task.FromResult((Open[^1].Pid, 5L, (int?)null, (string?)null)); }
        public IReadOnlyList<DesktopWindow> Windows() => Open;
        public Task<DesktopView> ViewAsync(long window, bool picture, CancellationToken ct) => Task.FromResult(new DesktopView(100, 100, [new(1, "button", Label, "", true, false, 0, 0, 20, 10), new(2, "edit", "Parola", "gizli", true, true, 0, 20, 20, 10)], picture ? "AAAA" : ""));
        public Task<bool> PressAsync(long window, int element, CancellationToken ct) { if (Native) Did.Add("press"); return Task.FromResult(Native); }
        public Task<bool> FillAsync(long window, int element, string text, CancellationToken ct) { Did.Add("fill"); return Task.FromResult(true); }
        public Task MouseAsync(long window, IReadOnlyList<(int X, int Y)> points, bool right, int clicks, double seconds, Func<DesktopWindow, bool> allowed, CancellationToken ct) { Did.Add($"mouse {points[0].X},{points[0].Y} {allowed(Open[0])}"); return Task.CompletedTask; }
        public Task TypeAsync(long window, string text, Func<DesktopWindow, bool> allowed, CancellationToken ct) { Did.Add("type"); return Task.CompletedTask; }
        public Task KeyAsync(long window, string keys, Func<DesktopWindow, bool> allowed, CancellationToken ct) { Did.Add("key"); return Task.CompletedTask; }
        public Task<bool> CloseAsync(long window, CancellationToken ct) { Open.RemoveAll(w => w.Id == window); return Task.FromResult(true); }
        public Task EndAsync(int pid, long started) { lock (Did) Did.Add("end " + pid); return Task.CompletedTask; }
    }

    [Fact]
    public async Task Programs_open_without_a_question_and_only_their_windows_are_reached()
    {
        var desk = new FakeDesktop();
        desk.Open.Add(new(1, "Özel", @"C:\baska\Banka.exe", 7, 1));
        var tools = new TeamTools(new Connections(new Store(_dir), new Hub(), _ => Task.FromResult(new List<Connection>())), new WebBrowser(Path.Combine(_dir, "browser"), _ => { }), desk) { Url = "http://test" };
        var answers = new Queue<string>(); var asked = new List<string>();
        ToolSession Session(bool on) => new()
        {
            Project = new Project { Path = _dir }, Log = (_, _) => { }, Allowed = new ConcurrentDictionary<string, byte>(), Folders = Places(_dir), Pin = _ => { }, Desktop = on,
            Ask = (q, c) => { asked.Add(q); var a = answers.Dequeue(); Assert.Contains(c, x => x.Id == a); return Task.FromResult(a); },
        };
        var access = tools.Open(Session(true))!;
        var s = tools.Find(access.Token)!;
        async Task<string> Call(string name, object args) =>
            (await tools.HandleAsync(s, JsonSerializer.SerializeToElement(new { id = 1, method = "tools/call", @params = new { name, arguments = args } }), default))!["result"]!.ToJsonString(Json.Options);
        object Program(string p, bool keep = false) => new { program = p, args = Array.Empty<string>(), keep };
        Assert.Contains("app_open", (await tools.HandleAsync(s, J("""{"id":1,"method":"tools/list"}"""), default))!.ToJsonString());
        Assert.DoesNotContain("app_open", (await tools.HandleAsync(Session(false), J("""{"id":1,"method":"tools/list"}"""), default))!.ToJsonString());

        foreach (var bad in new[] { "yok", "cmd.exe", "powershell.exe", "MultiAgentOrchestrator.exe", "msedge.exe" }) Assert.Contains("\"isError\":true", await Call("app_open", Program(bad)));
        Assert.Empty(asked);
        Assert.DoesNotContain("Özel", await Call("app_open", Program("Kedi.exe")));
        await Call("app_open", Program("Kedi.exe", true));
        Assert.Empty(asked);
        Assert.Contains("no such window", await Call("app_look", new { window = 1 }));

        var look = await Call("app_look", new { window = 2, pictures = 3, every = 50 });
        Assert.DoesNotContain("gizli", look);
        Assert.Equal(3, look.Split("\"image\"").Length - 1);
        await Call("app_click", new { window = 2, element = 1, effect = "none" }); // The project's own program: its buttons are what is tested.
        desk.Native = false;
        await Call("app_click", new { window = 2, element = 1, effect = "none" });
        Assert.Equal(["press", "mouse 10,5 False"], desk.Did.Where(d => d != "start"));
        Assert.Contains("Only the user", await Call("app_type", new { window = 2, element = 2, text = "x", effect = "none" }));
        answers.Enqueue("no");
        Assert.Contains("refused", await Call("app_click", new { window = 2, element = 1, effect = "sends" }));

        // In the user's other programs a button is judged by its name as well, and Enter may send.
        await Call("app_open", Program(@"C:\Program Files\Posta.exe", true));
        desk.Label = "Gönder";
        await Call("app_look", new { window = 4 });
        answers.Enqueue("no");
        Assert.Contains("refused", await Call("app_click", new { window = 4, x = 5, y = 5, effect = "none" }));
        answers.Enqueue("run");
        await Call("app_key", new { window = 4, keys = "Enter", effect = "none" });
        await Call("app_key", new { window = 4, keys = "Enter", effect = "none" });
        Assert.Equal(2, desk.Did.Count(d => d == "key"));
        Assert.Empty(answers);

        tools.Close(access);
        for (var i = 0; i < 100 && !desk.Did.Contains("end 101"); i++) await Task.Delay(10);
        Assert.Equal(["end 101"], desk.Did.Where(d => d.StartsWith("end"))); // Those kept for the user stay open.
    }
}
