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
            Project = new Project { Path = _dir }, Ask = (_, _) => Task.FromResult("no"), Log = (_, _) => { }, Allowed = new ConcurrentDictionary<string, byte>(), Pin = v => pinned = v, CanAdd = add,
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
}
