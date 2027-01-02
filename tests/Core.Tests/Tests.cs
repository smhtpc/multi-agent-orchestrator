using System.Text.Json;
using Orchestrator.Core;
using Orchestrator.Core.Providers;
using Orchestrator.Core.Tools;
using Xunit;

public class ParsingTests
{
    static readonly DateTimeOffset Now = new(2026, 12, 29, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Claude_usage_text_gives_windows_and_reset_times()
    {
        var q = ClaudeProvider.ParseUsage("intro\n\nCurrent session: 12% used · 3h 33m of 5h · resets Dec 29, 3:30pm (Asia/Tashkent)\nCurrent week (all models): 42% used · day 5 of 7 · resets Dec 31, 7pm (Asia/Tashkent)\nCurrent week (Opus): 100% used\n", Now)!;
        Assert.Equal(["five_hour", "seven_day", "week (Opus)"], q.Windows.Select(w => w.Id));
        Assert.Equal(new DateTimeOffset(2026, 12, 29, 10, 30, 0, TimeSpan.Zero), q.Windows[0].ResetsAt);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 14, 0, 0, TimeSpan.Zero), q.Windows[1].ResetsAt);
        Assert.Equal(58, q.Remaining(Now)); // The model-specific window does not block the account.
        Assert.Null(ClaudeProvider.ParseUsage("nothing here", Now));
    }

    [Fact]
    public void Claude_rate_limit_event_is_read_and_rejection_blocks()
    {
        using var ok = JsonDocument.Parse("""{"status":"allowed","resetsAt":1798540200,"unifiedWindows":{"five_hour":{"utilization":0.12,"resetsAt":1798540200},"seven_day":{"utilization":0.41,"resetsAt":1798725600}}}""");
        Assert.Equal(59, ClaudeProvider.ParseRateLimit(ok.RootElement)!.Remaining(Now)!.Value, 3);
        using var no = JsonDocument.Parse("""{"status":"rejected","resetsAt":1798540200}""");
        var q = ClaudeProvider.ParseRateLimit(no.RootElement)!;
        Assert.True(q.Exhausted(Now));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798540200), q.AvailableAt(Now));
    }

    [Fact]
    public void Claude_result_errors_are_classified()
    {
        AgentResult R(string json, DateTimeOffset? blocked = null) { using var d = JsonDocument.Parse(json); return ClaudeProvider.ParseResult(d.RootElement, "s", blocked); }
        Assert.True(R("""{"subtype":"success","is_error":false,"result":"","structured_output":{"a":1}}""").Ok);
        Assert.Equal(Failure.Quota, R("""{"subtype":"success","is_error":true,"api_error_status":429,"result":"You've hit your session limit"}""").Failure);
        Assert.Equal(Failure.Quota, R("""{"subtype":"success","is_error":true,"result":"x"}""", Now).Failure);
        Assert.Equal(Failure.Auth, R("""{"subtype":"success","is_error":true,"api_error_status":401,"result":"x"}""").Failure);
        Assert.Equal(Failure.Offline, R("""{"subtype":"success","is_error":true,"terminal_reason":"api_error","result":"API Error: Connection refused — a firewall or proxy may be blocking it (ECONNREFUSED)"}""").Failure);
        Assert.Equal(Failure.Offline, R("""{"subtype":"success","is_error":true,"terminal_reason":"api_error","api_error_status":529,"result":"Overloaded"}""").Failure);
        Assert.Equal(Failure.Other, R("""{"subtype":"success","is_error":true,"terminal_reason":"api_error","result":"API Error: the response exceeded the output token maximum"}""").Failure);
        Assert.Equal(Failure.Other, R("""{"subtype":"error_during_execution","is_error":true,"errors":["boom"]}""").Failure);
    }

    [Theory]
    [InlineData("""{"type":"agentMessage","text":"a","phase":"final_answer","delivery":"async"}""", "message")]
    [InlineData("""{"type":"agentMessage","text":"a","phase":"final_answer","delivery":null}""", "final")]
    [InlineData("""{"type":"agentMessage","text":"a"}""", "final")]
    [InlineData("""{"type":"agentMessage","text":"a","phase":"commentary"}""", "text")]
    public void Codex_message_that_does_not_end_the_turn_is_for_the_user(string item, string kind)
    {
        using var d = JsonDocument.Parse(item);
        Assert.Equal((kind, "a"), (CodexProvider.Said(d.RootElement).Kind, CodexProvider.Said(d.RootElement).Text));
    }

    [Fact]
    public void Codex_question_on_the_way_keeps_its_options()
    {
        using var d = JsonDocument.Parse("""{"type":"agentMessage","text":"Which PC?\n- This\n- Other","phase":"final_answer","delivery":"async","questions":[{"title":"Which PC?","options":["This","Other"]},{"title":"Name?","options":null}]}""");
        var a = CodexProvider.Said(d.RootElement);
        Assert.Equal("ask", a.Kind);
        Assert.Equal(["Which PC?", "Name?"], a.Questions!.Select(q => q.Text));
        Assert.Equal(["This", "Other"], a.Questions![0].Options!.Select(o => o.Label));
        Assert.Null(a.Questions[1].Options);
    }

    [Theory]
    [InlineData("""{"message":"x","codexErrorInfo":{"responseStreamDisconnected":{"httpStatusCode":null}}}""", true)]
    [InlineData("""{"message":"x","codexErrorInfo":"serverOverloaded"}""", true)]
    [InlineData("""{"message":"x","codexErrorInfo":"badRequest"}""", false)]
    [InlineData("""{"message":"x"}""", false)]
    public void Codex_connection_errors_are_told_apart(string error, bool offline)
    {
        using var d = JsonDocument.Parse(error);
        Assert.Equal(offline, CodexProvider.Unreachable(d.RootElement));
    }

    [Fact]
    public void Claude_tokens_count_only_this_turn()
    {
        using var d = JsonDocument.Parse("""{"usage":{"input_tokens":10,"cache_creation_input_tokens":20,"cache_read_input_tokens":300,"output_tokens":4},"modelUsage":{"x":{"inputTokens":999}}}""");
        Assert.Equal(new TokenUsage(330, 300, 4, 20), ClaudeProvider.ParseTokens(d.RootElement));
    }

    [Fact]
    public void Claude_models_come_from_the_CLI_so_new_ones_need_no_new_version_of_the_app()
    {
        using var d = JsonDocument.Parse("""
            [{"value":"default","resolvedModel":"claude-opus-9","displayName":"Default"},
             {"value":"opus","resolvedModel":"claude-opus-9-1","displayName":"Opus 9.1","supportedEffortLevels":["low","high"]},
             {"value":"claude-opus-9","resolvedModel":"claude-opus-9","displayName":"Opus 9","supportedEffortLevels":["low"]},
             {"value":"haiku","resolvedModel":"claude-haiku-9","displayName":"Haiku 9"}]
            """);
        var c = ClaudeProvider.ParseModels(d.RootElement);
        Assert.Equal(["opus", "claude-opus-9", "haiku"], c.Models.Select(m => m.Id));
        Assert.Equal(("Opus 9.1", "claude-opus-9-1", 2), (c.Models[0].Label, c.Models[0].Current, c.Models[0].Efforts.Count));
        Assert.Equal(["haiku", "opus", "opus"], new[] { "light", "strong", "lead" }.Select(t => c.Tiers[t]));
        Assert.False(c.Tiers.ContainsKey("standard"));
    }

    [Fact]
    public void The_newest_copy_of_a_CLI_is_used()
    {
        Dictionary<string, Version> all = new() { ["a"] = new(2, 1, 337), ["b"] = new(2, 1, 1000), ["c"] = new(2, 1, 358) };
        Assert.Equal("b", Cli.Newest(all.Keys, p => all[p]));
        Assert.Equal("a", Cli.Newest(["a", "A"], _ => new(1, 0))); // The first one wins when they are the same.
        Assert.Null(Cli.Newest([], _ => new(1, 0)));
    }

    [Fact]
    public void Codex_limits_are_read()
    {
        using var d = JsonDocument.Parse("""{"limitId":"codex","primary":{"usedPercent":14,"windowDurationMins":300,"resetsAt":1798551208},"secondary":{"usedPercent":2,"windowDurationMins":10080,"resetsAt":1799138008}}""");
        var q = CodexProvider.ParseLimits(d.RootElement)!;
        Assert.Equal(["5 saatlik", "Haftalık"], q.Windows.Select(w => w.Label));
        Assert.Equal(86, q.Remaining(Now));
    }

    [Fact]
    public void Codex_models_are_mapped_to_tiers()
    {
        using var d = JsonDocument.Parse("""[{"model":"big","displayName":"Big","description":"Most capable","isDefault":true,"hidden":false,"supportedReasoningEfforts":[{"reasoningEffort":"low"},{"reasoningEffort":"high"}]},{"model":"mid","description":"Fast, go-to model for coding and everyday work"},{"model":"tiny","description":"Fast and affordable model for easier tasks"},{"model":"x","hidden":true,"description":"affordable"}]""");
        var c = CodexProvider.ParseModels(d.RootElement);
        Assert.Equal(("tiny", "mid", "big"), (c.Tiers["light"], c.Tiers["standard"], c.Tiers["strong"]));
        Assert.Equal(["low", "high"], c.Models[0].Efforts);
        Assert.Equal(3, c.Models.Count);
    }

    [Fact]
    public void A_window_past_its_reset_counts_as_free() =>
        Assert.Equal(100, new Quota { Windows = [new("a", "a", 100, Now.AddMinutes(-1))] }.Remaining(Now));

    [Fact]
    public void Schemas_are_valid_json_and_strict()
    {
        foreach (var s in new[] { Prompts.AnswerSchema, Prompts.ProposalSchema, Prompts.CritiqueSchema, Prompts.PlanSchema(["claude"]), Prompts.InterjectSchema(["claude"]), Prompts.PlanReviewSchema, Prompts.WorkSchema, Prompts.ReviewSchema })
        {
            using var d = JsonDocument.Parse(s);
            Assert.Equal(d.RootElement.GetProperty("properties").EnumerateObject().Select(p => p.Name), d.RootElement.Strings("required"));
        }
    }
}

public class AllocatorTests
{
    static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    static Account Acc(string p, double used, double hours = 4) => new() { Provider = p, Quota = new Quota { Windows = [new("w", "w", used, Now.AddHours(hours))] } };
    static PlanTask T(string id, string files = "", string deps = "", string size = "M") => new()
        { Id = id, Title = id, Size = size, Files = [.. files.Split(' ', StringSplitOptions.RemoveEmptyEntries)], DependsOn = [.. deps.Split(' ', StringSplitOptions.RemoveEmptyEntries)] };

    [Fact]
    public void Picks_the_account_with_more_quota_and_never_an_exhausted_one()
    {
        Account a = Acc("claude", 80), b = Acc("codex", 20);
        Assert.Same(b, Allocator.Pick(T("1"), [a, b], [], 2, Now));
        Assert.Null(Allocator.Pick(T("1"), [Acc("claude", 100), Acc("codex", 98)], [], 2, Now));
    }

    [Fact]
    public void Preference_and_load_and_reset_time_count()
    {
        Account a = Acc("claude", 50), b = Acc("codex", 45);
        var t = T("1"); t.PreferredProvider = "claude";
        Assert.Same(a, Allocator.Pick(t, [a, b], [], 2, Now));
        Assert.Same(a, Allocator.Pick(T("1"), [a, b], [(b.Id, "M")], 2, Now));
        Assert.Same(a, Allocator.Pick(T("1"), [a, b], [(b.Id, "S"), (b.Id, "S")], 2, Now));
        var soon = Acc("claude", 50, 0.5);
        Assert.Same(soon, Allocator.Pick(T("1"), [soon, b], [], 2, Now));
    }

    [Fact]
    public void A_pinned_task_waits_for_its_provider_unless_the_quota_is_gone()
    {
        Account a = Acc("claude", 90), b = Acc("codex", 5);
        var t = T("1", size: "S"); (t.PreferredProvider, t.Pinned) = ("claude", true);
        Assert.Same(a, Allocator.Pick(t, [a, b], [], 2, Now));
        Assert.Null(Allocator.Pick(t, [a, b], [(a.Id, "S"), (a.Id, "S")], 2, Now));
        Assert.Same(b, Allocator.Pick(t, [Acc("claude", 100), b], [], 2, Now));
    }

    [Theory]
    [InlineData("src/api/**", "src/ui/**", false)]
    [InlineData("src/api/**", "src/api/user.cs", true)]
    [InlineData("src/api", "src/apiclient", false)]
    [InlineData("src\\A.cs", "src/a.cs", true)]
    [InlineData("**", "x", true)]
    [InlineData("", "x", true)]
    public void File_conflicts(string a, string b, bool conflict) => Assert.Equal(conflict, Allocator.Conflicts(T("1", a), T("2", b)));

    [Fact]
    public void Ready_respects_dependencies_and_running_files_and_prefers_the_long_chain()
    {
        var p = new Plan { Tasks = [T("a", "x"), T("b", "y"), T("c", "z", "b"), T("d", "x")] };
        Assert.Equal("b", Allocator.Ready(p)[0].Id);
        p.Tasks[0].Status = "running";
        Assert.Equal(["b"], Allocator.Ready(p).Select(t => t.Id));
    }

    [Fact]
    public void Bad_plans_are_rejected()
    {
        Assert.NotNull(Allocator.Validate(new Plan()));
        Assert.NotNull(Allocator.Validate(new Plan { Tasks = [T("a", "x", "b"), T("b", "y", "a")] }));
        Assert.NotNull(Allocator.Validate(new Plan { Tasks = [T("a", "x", "zz")] }));
        Assert.NotNull(Allocator.Validate(new Plan { Tasks = [T("a", "../x")] }));
        Assert.NotNull(Allocator.Validate(new Plan { Tasks = [T("a"), T("a")] }));
        Assert.Null(Allocator.Validate(new Plan { Tasks = [T("a", "x"), T("b", "y", "a")] }));
    }
}

public sealed class EngineTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "mao-test-" + NewId.Short());
    readonly DemoProvider _claude = new("claude", "Claude", TimeSpan.FromMilliseconds(5)), _codex = new("codex", "Codex", TimeSpan.FromMilliseconds(5));
    readonly Store _store;
    readonly AccountService _accounts;
    readonly Engine _engine;
    readonly Project _project;
    readonly Conversation _conv = new();
    readonly TeamTools _tools;
    readonly List<Schedule> _scheduled = [];

    public EngineTests()
    {
        _store = new(Path.Combine(_dir, "data"));
        _project = new Project { Path = Directory.CreateDirectory(Path.Combine(_dir, "proj")).FullName };
        var ui = new Hub();
        _accounts = new(_store, ui, [_claude, _codex]);
        _accounts.SaveSettings(new Settings { ApprovePlan = false });
        _tools = new(new Connections(_store, ui, _ => Task.FromResult(new List<Connection>())), new WebBrowser(Path.Combine(_dir, "browser"), _ => { })) { Url = "http://test" };
        _engine = new(_store, _accounts, new ActivityFeed(), ui) { MaxWait = TimeSpan.FromMilliseconds(100), OfflineWait = TimeSpan.FromMilliseconds(50), Tools = _tools, ScheduleAdded = _scheduled.Add };
    }
    public void Dispose()
    {
        foreach (var f in new DirectoryInfo(_dir).EnumerateFiles("*", SearchOption.AllDirectories)) f.IsReadOnly = false;
        Directory.Delete(_dir, true);
    }

    async Task AddBoth() { foreach (var p in new[] { "claude", "codex" }) await _accounts.RefreshAsync(_accounts.Add(p, null, false).Id); }
    async Task Until(Func<bool> ok) { for (var i = 0; i < 1000; i++) { if (ok()) return; await Task.Delay(10); } Assert.Fail("Zaman aşımı: " + string.Join(" | ", _conv.Messages.Select(m => m.Kind + ":" + m.Text))); }
    Task Done() => Until(() => !_engine.AnyRunning && _conv.Status is not "running");
    string Kinds => string.Join(' ', _conv.Messages.Where(m => m.Kind != "report").Select(m => m.Kind));
    Plan Plan => _conv.Messages.Last(m => m.Plan != null).Plan!;
    static AgentResult Reply(object o) => new(Failure.None, "", JsonSerializer.SerializeToElement(o, Json.Options), "s-1");

    [Fact]
    public async Task Whole_flow_debates_plans_builds_and_reviews()
    {
        await AddBoth();
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.Equal("text proposal proposal critique critique critique critique critique plan final", Kinds);
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
        Assert.True(Plan.Tasks[2].StartedAt >= Plan.Tasks[1].FinishedAt);
        Assert.Equal(3, _conv.Messages[^1].Changes!.Files.Count);
        Assert.Equal(["claude", "codex"], _conv.Messages[^1].Usage!.Keys.Order());
        Assert.All(Plan.Tasks, t => { Assert.NotNull(t.AssignReason); Assert.Equal(900, t.Usage!.Output); });
        Assert.Contains(_store.ReadLog(Plan.Tasks[0].AgentId!), e => e is { Kind: "output", Text: "1 test geçti" });
        var work = _claude.Requests.Concat(_codex.Requests).Single(r => r.Prompt.Contains("(t3)") && r.Schema == Prompts.WorkSchema);
        Assert.Equal((work.Account.Provider + "-large", "high"), (work.Model, work.Effort));
        Assert.Equal(_conv.Messages.Count, _store.LoadConversations().Single().Messages.Count);
    }

    [Fact]
    public async Task Next_message_goes_on_with_the_sessions_and_falls_back_to_the_whole_chat()
    {
        await AddBoth();
        _engine.Send(_conv, _project, "İlk istek", "quick");
        await Done();
        var first = _claude.Requests.Concat(_codex.Requests).Last(r => r.Schema == Prompts.AnswerSchema);
        var provider = first.Account.Provider == "claude" ? _claude : _codex;
        _engine.Send(_conv, _project, "İkinci istek", "quick");
        await Done();
        var second = provider.Requests.Last(r => r.Schema == Prompts.AnswerSchema);
        Assert.NotNull(second.ResumeId);
        Assert.DoesNotContain("İlk istek", second.Prompt);
        // The CLI no longer knows the session.
        provider.Override = r => r.ResumeId != null ? new(Failure.Other, "No conversation found") : null;
        _engine.Send(_conv, _project, "Üçüncü istek", "quick");
        await Done();
        var third = provider.Requests.Last(r => r.Schema == Prompts.AnswerSchema);
        Assert.Null(third.ResumeId);
        Assert.Contains("İlk istek", third.Prompt);
        Assert.Contains("İkinci istek", third.Prompt);
        Assert.NotEqual("error", _conv.Messages[^1].Kind);
    }

    [Fact]
    public async Task What_an_agent_tells_the_user_while_it_works_appears_at_once()
    {
        await AddBoth();
        var asked = 0;
        AgentResult? Work(AgentRequest r)
        {
            if (r.Schema == Prompts.WorkSchema && Interlocked.Increment(ref asked) == 1)
            {
                r.OnActivity!(new("message", "Şimdi kapatabilirsiniz."));
                Assert.Contains(_conv.Messages, m => m is { Kind: "text", Author: "agent", Text: "Şimdi kapatabilirsiniz." } && m.AgentId == Plan.Tasks[0].AgentId);
            }
            return null;
        }
        _claude.Override = _codex.Override = Work;
        _engine.Send(_conv, _project, "küçük iş yap", "team");
        await Done();
        Assert.Single(_conv.Messages, m => m.Text == "Şimdi kapatabilirsiniz.");
        Assert.Equal("done", Plan.Tasks[0].Status);
    }

    [Fact]
    public async Task Small_job_skips_the_debate_and_keeps_the_review()
    {
        await AddBoth();
        _engine.Send(_conv, _project, "Bu küçük iş: başlığı düzelt", "team");
        await Done();
        Assert.DoesNotContain("critique", Kinds);
        Assert.Equal("done", Assert.Single(Plan.Tasks).Status);
        var all = _claude.Requests.Concat(_codex.Requests).ToList();
        Assert.Contains("başlığı düzelt", all.Single(r => r.Schema == Prompts.WorkSchema).Prompt);
        Assert.Contains(all, r => r.Schema == Prompts.ReviewSchema);
        Assert.DoesNotContain(all, r => r.Prompt.Contains("critique", StringComparison.OrdinalIgnoreCase) && r.Schema == Prompts.CritiqueSchema);
    }

    [Fact]
    public async Task Usage_of_a_chat_is_counted_and_can_be_restored_from_the_logs()
    {
        await AddBoth();
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        var counted = _conv.Usage!.ToDictionary();
        Assert.Equal(["claude", "codex"], counted.Keys.Order());
        var report = UsageReport.Of(_store, _project, [_conv], true);
        Assert.Equal(counted.Values.Sum(u => u.Input + u.Output), report.Rows.Sum(r => r.Tokens));
        Assert.Equal(3, report.Tasks);
        Assert.Equal(3, report.Files);
        _conv.Usage = null;
        _store.CountUsage(_conv);
        Assert.Equal(counted.OrderBy(x => x.Key), _conv.Usage!.OrderBy(x => x.Key));
    }

    [Fact]
    public void Past_keeps_the_first_request_and_recent_messages_and_points_to_the_rest()
    {
        var first = new string('a', 5000) + "SON";
        List<ChatMessage> all = [new() { Author = "user", Text = first }];
        for (var i = 0; i < 100; i++) all.Add(new() { Author = "agent", Name = "Claude", Text = $"cevap {i} " + new string('b', 3000) });
        all.Add(new() { Author = "agent", Kind = "question", Text = "Hangi renk?", Question = new() { State = "answered", Answer = "mavi" } });
        var text = Past.Text(all, "T.md", _ => "");
        Assert.Contains(first, text);
        Assert.Contains("mavi", text);
        Assert.Contains(all[^2].Text, text);
        Assert.Contains("T.md", text);
        Assert.InRange(text.Length, 60_000, 115_000);
        Assert.True(text.IndexOf("SON", StringComparison.Ordinal) < text.IndexOf("mavi", StringComparison.Ordinal));
        Assert.Contains("left out", text[..(first.Length + 200)]);
    }

    [Fact]
    public async Task Memory_of_the_project_reaches_both_providers()
    {
        await AddBoth();
        _project.Memory = [new() { Text = "Düğmeler hep mavi olsun." }];
        File.WriteAllText(Path.Combine(_project.Path, "CLAUDE.md"), "kurallar");
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        var fresh = _claude.Requests.Concat(_codex.Requests).Where(r => r.ResumeId is null && r.Schema == Prompts.ProposalSchema).ToList();
        Assert.Equal(2, fresh.Count);
        Assert.All(fresh, r => Assert.Contains("Düğmeler hep mavi olsun.", r.Prompt));
        Assert.All(fresh, r => Assert.Equal(r.Account.Provider == "codex", r.Prompt.Contains("rules for agents in CLAUDE.md")));
    }

    [Fact]
    public async Task A_used_up_Claude_account_is_followed_by_the_next_one()
    {
        await AddBoth();
        var first = _accounts.ActiveReady().Single(a => a.Provider == "claude");
        var second = _accounts.Add("claude", "ikinci", false);
        await _accounts.RefreshAsync(second.Id);
        _claude.Override = r => r.Schema == Prompts.WorkSchema && r.Account.Id == first.Id ? new(Failure.Quota, "limit") { ResetsAt = DateTimeOffset.UtcNow.AddHours(2) } : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
        Assert.Contains(_claude.Requests, r => r.Account.Id == second.Id && r.Schema == Prompts.WorkSchema);
        Assert.Equal((false, true), (first.Active, second.Active));
        Assert.Contains(_conv.Messages, m => m.Kind == "notice" && m.Text.Contains("ikinci ile kaldığı yerden"));
    }

    [Fact]
    public async Task What_the_user_asks_one_agent_to_pass_on_reaches_the_team()
    {
        await AddBoth();
        _accounts.SaveSettings(new Settings { ApprovePlan = false, Help = false });
        _codex.Override = r => r.Schema == Prompts.DirectSchema ? Reply(new { answer = "İlettim.", forTeam = "Koşuyu videoyla kıyaslayın." }) : null;
        _engine.Ask(_conv, _project, "Önerini ekiple paylaş", "codex", null);
        await Until(() => _conv.Messages.Any(m => m.Plan != null));
        await Done();
        Assert.Contains(_conv.Messages, m => m.Author == "agent" && m.Target is null && m.Text == "Koşuyu videoyla kıyaslayın.");
        Assert.Single(_conv.Messages, m => m.Author == "user");
        Assert.Contains(_claude.Requests.Concat(_codex.Requests), r => r.Schema != Prompts.DirectSchema && r.Prompt.Contains("Koşuyu videoyla kıyaslayın."));
    }

    [Fact]
    public async Task A_task_for_a_named_Claude_account_runs_on_it()
    {
        await AddBoth();
        var second = _accounts.Add("claude", "ikinci", false);
        await _accounts.RefreshAsync(second.Id);
        _accounts.SaveSettings(new Settings { ApprovePlan = false, Help = false });
        Assert.DoesNotContain(second, _accounts.ActiveReady());
        var task = new PlanTask { Id = "t1", Title = "Koşu", Instructions = "Koşuyu ölç.", Files = ["a.txt"], Account = "ikinci", PreferredProvider = "claude" };
        _claude.Override = _codex.Override = r => r.Schema.Contains("\"verification\"") ? Reply(new { title = "Plan", summary = "s", decision = "d", tasks = new[] { task }, verification = Array.Empty<string>() }) : null;
        _engine.Send(_conv, _project, "Bunu ikinci hesap yapsın", "team");
        await Done();
        Assert.Equal(second.Id, _claude.Requests.Single(r => r.Schema == Prompts.WorkSchema).Account.Id);
        Assert.Equal("ikinci", Plan.Tasks[0].AssignedTo);
        Assert.Contains(_claude.Requests.Concat(_codex.Requests), r => r.Prompt.Contains("\"ikinci\" (claude): signed in, not in use"));
    }

    [Fact]
    public async Task The_account_the_user_switches_to_answers_from_then_on()
    {
        await _accounts.RefreshAsync(_accounts.Add("claude", null, false).Id);
        var second = _accounts.Add("claude", "ikinci", false);
        await _accounts.RefreshAsync(second.Id);
        _accounts.SaveSettings(new Settings { ApprovePlan = false, Help = false });
        _claude.OnWork = async r =>
        {
            if (!r.Prompt.Contains("(t1)")) return;
            _accounts.Activate(second.Id);
            _engine.Send(_conv, _project, "Nasıl gidiyor?", "team");
            for (var i = 0; i < 500 && !_claude.Requests.Any(q => q.Schema.Contains("\"forward\"")); i++) await Task.Delay(10);
        };
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        var asked = _claude.Requests.Single(r => r.Schema.Contains("\"forward\""));
        Assert.Equal((second.Id, null), (asked.Account.Id, asked.ResumeId));
    }

    [Fact]
    public async Task The_steps_an_agent_reports_are_kept_with_its_task()
    {
        AddBoth();
        _claude.OnWork = _codex.OnWork = r =>
        {
            if (r.Prompt.Contains("(t1)")) r.OnActivity!(new("steps", "") { Steps = TeamTools.StepList(System.Text.Json.JsonDocument.Parse("""{"plan":[{"step":"Oku","status":"completed"},{"step":"Eğit","status":"inProgress"},{"step":"Dene","status":"pending"}]}""").RootElement, "plan", "step") });
            return Task.CompletedTask;
        };
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        var task = Plan.Tasks.Single(t => t.Id == "t1");
        Assert.Equal([("Oku", "done"), ("Eğit", "doing"), ("Dene", "todo")], task.Steps!.Select(s => (s.Text, s.Status)));
    }

    [Fact]
    public async Task A_lock_that_a_stopped_git_left_behind_does_not_end_the_snapshots()
    {
        var project = new Project { Id = "locked", Path = Path.Combine(_dir, "locked") };
        Directory.CreateDirectory(project.Path);
        File.WriteAllText(Path.Combine(project.Path, "a.txt"), "a");
        var snapshots = new Snapshots(Path.Combine(_dir, "snaps"));
        await snapshots.TakeAsync(project);
        var lockFile = Path.Combine(_dir, "snaps", "locked", "index.lock");
        File.WriteAllText(Path.Combine(project.Path, "a.txt"), "b");
        // A git that runs since before the lock may be the one that holds it. This one waits for input.
        using (var git = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("git", "hash-object --stdin") { RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!)
        {
            await Task.Delay(500);
            File.WriteAllText(lockFile, "");
            try { await Assert.ThrowsAsync<IOException>(() => snapshots.TakeAsync(project)); }
            finally { git.Kill(true); await git.WaitForExitAsync(); }
        }
        File.SetLastWriteTimeUtc(lockFile, DateTime.UtcNow.AddDays(-2));
        await snapshots.TakeAsync(project);
        Assert.False(File.Exists(lockFile));
    }

    [Fact]
    public async Task A_used_up_ChatGPT_account_is_never_swapped_for_another()
    {
        await AddBoth();
        var second = _accounts.Add("codex", "ikinci", false);
        await _accounts.RefreshAsync(second.Id);
        _codex.Override = r => r.Schema == Prompts.WorkSchema ? new(Failure.Quota, "limit") { ResetsAt = DateTimeOffset.UtcNow.AddHours(2) } : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.All(Plan.Tasks, t => Assert.Equal(("done", "claude"), (t.Status, t.Provider)));
        Assert.DoesNotContain(_codex.Requests, r => r.Account.Id == second.Id);
        Assert.False(second.Active);
    }

    [Fact]
    public async Task Waits_for_the_reset_when_every_quota_is_used_up()
    {
        await _accounts.RefreshAsync(_accounts.Add("codex", null, false).Id);
        var hits = 0;
        _codex.Override = r => r.Schema == Prompts.WorkSchema && hits++ == 0 ? new(Failure.Quota, "limit") { ResetsAt = DateTimeOffset.UtcNow.AddMilliseconds(400) } : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
        Assert.Contains(Plan.Tasks, t => t.Attempts == 2);
    }

    [Fact]
    public async Task Approval_can_change_reject_and_stop()
    {
        await AddBoth();
        _accounts.SaveSettings(new Settings { DebateRounds = 0 });
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Until(() => _conv.Status == "approval");
        _engine.EditTask(_conv.Id, "t1", "codex", "strong", "codex-small", "high");
        Assert.Equal(("codex", "codex-small", true), (Plan.Tasks[0].ExpectedProvider, Plan.Tasks[0].UsedModel, Plan.Tasks[0].Pinned));
        Assert.Throws<UserError>(() => _engine.EditTask(_conv.Id, "t1", "yok", "strong", null, "high"));
        _engine.Send(_conv, _project, "Daha basit olsun", "team"); // A message at this point is a change request.
        await Until(() => _conv.Status == "approval" && _conv.Messages.Count(m => m.Plan != null) == 2);
        Assert.Contains(_claude.Requests.Concat(_codex.Requests), r => r.Prompt.Contains("Daha basit olsun"));
        _engine.Decide(_conv.Id, true, "");
        await Until(() => Plan.Tasks.Any(t => t.Status == "running"));
        _engine.Stop(_conv.Id);
        await Done();
        Assert.Equal("interrupted", _conv.Status);
        _conv.Messages.Add(new ChatMessage { Author = "user", Text = "Gerek yok" });
        _claude.Requests.Clear(); _codex.Requests.Clear();
        _engine.Resume(_conv, _project);
        await Until(() => Plan.Tasks.All(t => t.Status == "done"));
        await Done();
        Assert.Equal("idle", _conv.Status);
        // The review after a continued run still knows what was asked, and what came later.
        void Reviewed()
        {
            var prompt = _claude.Requests.Concat(_codex.Requests).Last(r => r.Schema == Prompts.ReviewSchema).Prompt;
            foreach (var said in new[] { "Uygulama yap", "Daha basit olsun", "Gerek yok" }) Assert.Contains(said, prompt);
        }
        Reviewed();
        // A plan from before the request was kept with it.
        (Plan.Request, Plan.Tasks[2].Status) = (null, "pending");
        _claude.Requests.Clear(); _codex.Requests.Clear();
        _engine.Resume(_conv, _project);
        await Done();
        Reviewed();
    }

    [Fact]
    public async Task A_question_is_answered_without_a_plan()
    {
        await AddBoth();
        _claude.Override = _codex.Override = r => r.Schema == Prompts.ProposalSchema ? Reply(new { kind = "answer", answer = "Merhaba", summary = "", approach = "", risks = Array.Empty<string>() }) : null;
        _engine.Send(_conv, _project, "Selam", "team");
        await Done();
        Assert.Equal(["Selam", "Merhaba"], _conv.Messages.Select(m => m.Text));
    }

    [Fact]
    public async Task Review_issues_become_fix_tasks()
    {
        await AddBoth();
        var n = 0;
        _claude.Override = _codex.Override = r => r.Schema == Prompts.ReviewSchema && n++ == 0 ? Reply(new { ok = false, summary = "Eksik", issues = new[] { new { title = "Test yok", detail = "Ekle", files = new[] { "demo/x.txt" } } } }) : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.Equal("done", Plan.Tasks.Single(t => t.Id == "fix1-1").Status);
        Assert.EndsWith("review final", Kinds);
    }

    [Fact]
    public async Task A_failing_task_is_retried_once_and_stops_its_dependants()
    {
        await AddBoth();
        _claude.Override = _codex.Override = r => r.Schema == Prompts.WorkSchema && r.Prompt.Contains("(t1)") ? new(Failure.Other, "bozuk") : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.Equal(["failed", "done", "pending"], Plan.Tasks.Select(t => t.Status));
        Assert.Equal(2, Plan.Tasks[0].Attempts);
        Assert.Equal("interrupted", _conv.Status);
    }

    static object Needs(string q) => new { status = "needs_input", summary = "", notes = "", question = q };

    [Fact]
    public async Task A_lost_connection_does_not_fail_the_task_but_goes_on_in_the_same_session()
    {
        await AddBoth();
        var n = 0;
        _claude.Override = _codex.Override = r => r.Schema == Prompts.WorkSchema && (r.Prompt.Contains("(t1)") || r.Prompt == Prompts.Reconnected) && n++ < 3 ? new(Failure.Offline, "no network", null, "demo-7") : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.Equal(("done", 1), (Plan.Tasks[0].Status, Plan.Tasks[0].Attempts));
        Assert.Null(Plan.Tasks[0].Warning);
        var again = _claude.Requests.Concat(_codex.Requests).Where(r => r.Prompt == Prompts.Reconnected).ToList();
        Assert.Equal(3, again.Count);
        Assert.All(again, r => Assert.Equal("demo-7", r.ResumeId));
        Assert.Single(_conv.Messages, m => m.Kind == "notice" && m.Text.Contains("bağlantı koptu"));
    }

    [Fact]
    public async Task A_question_on_the_way_is_shown_with_its_options_and_the_answer_reaches_the_working_agent()
    {
        await AddBoth();
        var release = new TaskCompletionSource();
        _claude.OnWork = _codex.OnWork = async r =>
        {
            if (!r.Prompt.Contains("(t1)")) return;
            r.OnActivity!(new("ask", "Hangi bilgisayar?") { Questions = [new("Hangi bilgisayar?", [new("Bu", ""), new("Diğeri", "")], false)] });
            await release.Task;
        };
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Until(() => _conv.Messages.Any(m => m.Question != null));
        var q = _conv.Messages.Single(m => m.Question != null);
        Assert.Equal(["Bu", "Diğeri"], q.Question!.Options!.Select(o => o.Label));
        Assert.Equal("running", Plan.Tasks[0].Status);
        _engine.Answer(_conv.Id, q.Id, "Bu");
        await Until(() => _claude.Steered.Concat(_codex.Steered).Any(s => s.Contains("the user answered: Bu")));
        release.SetResult();
        await Done();
        Assert.Equal("answered", q.Question.State);
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
    }

    [Fact]
    public async Task A_worker_can_ask_and_other_tasks_go_on_meanwhile()
    {
        await AddBoth();
        _claude.Override = _codex.Override = r => r.Schema == Prompts.WorkSchema && r.Prompt.Contains("(t1)") ? Reply(Needs("Hangi biçim?")) : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Until(() => _conv.Status == "question" && Plan.Tasks[1].Status == "done");
        Assert.Equal(("asking", "pending"), (Plan.Tasks[0].Status, Plan.Tasks[2].Status));
        var q = _conv.Messages.Single(m => m.Question != null);
        _engine.Answer(_conv.Id, q.Id, "JSON");
        await Done();
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
        Assert.Equal(("answered", "JSON"), (q.Question!.State, q.Question.Answer));
        var resumed = _claude.Requests.Concat(_codex.Requests).Single(r => r.Schema == Prompts.WorkSchema && r.ResumeId != null);
        Assert.Contains("JSON", resumed.Prompt);
        Assert.Throws<UserError>(() => _engine.Answer(_conv.Id, q.Id, "geç"));
    }

    [Fact]
    public async Task A_user_who_answers_is_asked_as_often_as_the_work_needs()
    {
        await AddBoth();
        var n = 0;
        _claude.Override = _codex.Override = r => r.Schema == Prompts.WorkSchema && (r.Prompt.Contains("(t1)") || r.ResumeId != null) && n < 5 ? Reply(Needs($"Deneme {++n}?")) : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        for (var i = 1; i <= 5; i++)
        {
            await Until(() => _conv.Messages.Count(m => m.Question != null) == i);
            _engine.Answer(_conv.Id, _conv.Messages.Last(m => m.Question != null).Id, "Başlat");
        }
        await Done();
        Assert.Equal(5, _conv.Messages.Count(m => m.Question != null));
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
    }

    [Fact]
    public async Task A_question_about_a_step_holds_only_its_own_task_and_is_skipped_when_nobody_answers()
    {
        await AddBoth();
        _accounts.SaveSettings(new Settings { ApprovePlan = false, Help = false, MaxParallel = 1 });
        var tools = new TeamTools(new Connections(_store, new Hub(), _ => Task.FromResult(new List<Connection>())), new WebBrowser(Path.Combine(Path.GetTempPath(), "mao-none"), _ => { })) { Url = "http://test" };
        _engine.Tools = tools;
        _engine.StepWait = TimeSpan.FromMilliseconds(100);
        var folder = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "disarida", "soru")).FullName;
        var got = new System.Collections.Concurrent.ConcurrentQueue<string>();
        _claude.OnWork = _codex.OnWork = async r =>
        {
            if (!r.Prompt.Contains("(t1)")) return;
            var s = tools.Find(r.Tools!.Token)!;
            got.Enqueue(await s.Folders.AllowAsync(s, [folder]) ? "allowed" : "refused");
            got.Enqueue(await s.Ask("Birinci adım", [new("yes", "Evet"), new("no", "Hayır")]));
            got.Enqueue(await s.Ask("İkinci adım", [new("yes", "Evet"), new("no", "Hayır")]));
        };
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Until(() => _conv.Status == "question" && Plan.Tasks[1].Status == "done"); // One slot is enough for the other task.
        Assert.Equal("asking", Plan.Tasks[0].Status);
        var q = _conv.Messages.Single(m => m.Question != null);
        Assert.Contains(folder, q.Text);
        _engine.Answer(_conv.Id, q.Id, "yes");
        await Done();
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
        Assert.Equal(["allowed", "", ""], got);
        Assert.Equal(["answered", "skipped"], _conv.Messages.Where(m => m.Question != null).Select(m => m.Question!.State)); // The second step is not even asked for.
        Assert.Equal([folder], _conv.Folders);
        var end = _conv.Messages.Last(m => m.Kind == "final").Text;
        Assert.Contains("- Birinci adım", end); Assert.Contains("- İkinci adım", end);
    }

    [Fact]
    public async Task A_commit_message_comes_from_another_account_when_the_first_fails()
    {
        await AddBoth();
        _codex.Override = r => r.Schema == Prompts.CommitSchema ? Reply(new { message = " Kediyi düzelt " }) : null;
        _claude.Override = r => new(Failure.Other, "olmadı");
        Assert.Equal("Kediyi düzelt", await _engine.CommitMessageAsync(_project, "M kedi.txt", "Köpeği düzelt", default));
        var sent = _codex.Requests.Last();
        Assert.Equal((Access.ReadOnly, "codex-small"), (sent.Access, sent.Model));
        Assert.Contains("Köpeği düzelt", sent.Prompt);
        _codex.Override = _claude.Override;
        await Assert.ThrowsAsync<UserError>(() => _engine.CommitMessageAsync(_project, "x", "", default));
    }

    [Fact]
    public async Task Questions_offer_the_answers_that_the_agent_suggests()
    {
        await AddBoth();
        static object Q(string text, bool multiple, params string[] labels) => new { question = text, multiple, options = labels.Select(l => new { label = l, description = "ne demek" }) };
        _claude.Override = _codex.Override = r => r.Schema == Prompts.WorkSchema && r.Prompt.Contains("(t1)") ? Reply(new { status = "needs_input", summary = "Paket hazır: C:/x.zip", notes = "", questions = new[] { Q("Hangi biçimler?", true, "JSON", " CSV ", "", "JSON"), Q("Hangi renk?", false, "Mavi", "Yeşil") } })
            : r.Schema == Prompts.ProposalSchema && r.ResumeId is null && r.Account.Provider == "claude" ? Reply(new { kind = "question", answer = "", questions = new[] { Q("Nerede?", true, "tek") }, summary = "", approach = "", risks = Array.Empty<string>() }) : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Until(() => _conv.Messages.Any(m => m.Question?.State == "open"));
        var first = _conv.Messages.Single(m => m.Question != null);
        Assert.Equal((null, false), (first.Question!.Options, first.Question.Multiple)); // One option is no choice.
        _engine.Answer(_conv.Id, first.Id, "Burada");
        await Until(() => _conv.Messages.Count(m => m.Question?.Options != null) == 2); // Both at once.
        var (many, one) = (_conv.Messages.Single(m => m.Text == "Hangi biçimler?"), _conv.Messages.Single(m => m.Text == "Hangi renk?"));
        // What was done comes before the question, or the user cannot know what it is about.
        Assert.True(_conv.Messages.FindIndex(m => m is { Kind: "report", Text: "Paket hazır: C:/x.zip" }) is >= 0 and var at && at < _conv.Messages.IndexOf(many));
        Assert.Equal([new("JSON", "ne demek"), new("CSV", "ne demek")], many.Question!.Options!);
        Assert.Equal((true, false), (many.Question.Multiple, one.Question!.Multiple));
        _engine.Answer(_conv.Id, many.Id, "JSON\nCSV");
        Assert.Equal("asking", Plan.Tasks[0].Status);
        _engine.Answer(_conv.Id, one.Id, "Kırmızı olsun"); // An own answer counts as well.
        await Done();
        var resumed = _claude.Requests.Concat(_codex.Requests).Single(r => r.Schema == Prompts.WorkSchema && r.ResumeId != null);
        Assert.Contains("JSON\nCSV", resumed.Prompt); Assert.Contains("Kırmızı olsun", resumed.Prompt);
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
    }

    [Fact]
    public async Task A_chat_message_during_the_build_answers_a_question_only_when_the_lead_says_so()
    {
        await AddBoth();
        _claude.Override = _codex.Override = r => r.Schema == Prompts.WorkSchema && r.Prompt.Contains("(t1)") ? Reply(Needs("Hangi biçim?"))
            : r.Schema.Contains("\"forward\"") ? Reply(new { reply = "", forward = Array.Empty<object>(), newTasks = Array.Empty<object>(), cancel = Array.Empty<string>(),
                answers = r.Prompt.Contains("CSV olsun") ? [new { taskId = "t1", answer = "CSV" }] : Array.Empty<object>() }) : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Until(() => _conv.Status == "question");
        var q = _conv.Messages.Single(m => m.Question != null).Question!;
        _engine.Send(_conv, _project, "Başka bir şey", "team");
        await Until(() => _claude.Requests.Concat(_codex.Requests).Any(r => r.Prompt.Contains("Hangi biçim?") && r.Prompt.Contains("Başka bir şey")));
        await Task.Delay(100);
        Assert.Equal("open", q.State);
        _engine.Send(_conv, _project, "CSV olsun", "team");
        await Done();
        Assert.Equal(("answered", "CSV"), (q.State, q.Answer));
    }

    [Fact]
    public void Agents_know_the_task_numbers_that_the_user_sees()
    {
        var plan = new Plan { Tasks = [new() { Id = "t1", Title = "A" }, new() { Id = "yrd-t1", Title = "B" }, new() { Id = "t2", Title = "C", Status = "running" }] };
        Assert.Contains("[t2] \"Görev 3\": C", Prompts.Render(plan));
        Assert.Contains("[t2] \"Görev 3\": running", Prompts.Interject("", plan, "", "Görev 3 nasıl?", ""));
        Assert.Contains("\"Görev 3\"", Prompts.Work(plan, plan.Tasks[2], ""));
        Assert.Contains("17:52 on the user's PC (UTC+05:00)", Prompts.Clock(new(2026, 12, 30, 17, 52, 0, TimeSpan.FromHours(5))));
    }

    [Fact]
    public async Task Agents_see_each_other_and_can_leave_messages()
    {
        await AddBoth();
        var status = "";
        async Task<string> Call(AgentRequest r, string name, object args) =>
            (await _tools.HandleAsync(_tools.Find(r.Tools!.Token)!, JsonSerializer.SerializeToElement(new { id = 1, method = "tools/call", @params = new { name, arguments = args } }), default))!["result"]!["content"]![0]!["text"]!.ToString();
        _claude.OnWork = _codex.OnWork = async r =>
        {
            if (r.Prompt.Contains("Your task (t1)"))
            {
                await Until(() => Plan.Tasks[1].Status == "running" && _claude.Requests.Concat(_codex.Requests).Any(x => x.Prompt.Contains("Your task (t2)")));
                status = await Call(r, "team_status", new { task = "" });
                Assert.StartsWith("Noted", await Call(r, "team_message", new { task = "3", message = "Alan adı: kayitNo" }));
                Assert.StartsWith("Delivered", await Call(r, "team_message", new { task = "Görev 2", message = "Liste sıralı gelir" }));
                Assert.StartsWith("This is your own", await Call(r, "team_message", new { task = "t1", message = "x" }));
                Assert.Contains("no such task", await Call(r, "team_status", new { task = "9" }));
            }
            if (r.Prompt.Contains("Your task (t2)")) await Until(() => Plan.Tasks[0].Status == "done" && _claude.Steered.Concat(_codex.Steered).Any(s => s.Contains("\"Görev 1\"") && s.Contains("is done")));
        };
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
        Assert.Contains("[t2] \"Görev 2\": running", status);
        Assert.Contains(_claude.Steered.Concat(_codex.Steered), s => s.Contains("Liste sıralı gelir"));
        var last = _claude.Requests.Concat(_codex.Requests).Single(r => r.Prompt.Contains("Your task (t3)")).Prompt;
        Assert.Contains("From the agent of \"Görev 1\"", last);
        Assert.Contains("kayitNo", last);
        Assert.Contains("[t1] \"Görev 1\": done", last);
        Assert.Equal(2, _conv.Messages.Count(m => m.Kind == "notice" && m.Text.Contains("not bıraktı")));
    }

    [Fact]
    public async Task Writing_to_go_on_resumes_the_interrupted_plan()
    {
        await AddBoth();
        var stop = true;
        _claude.Override = _codex.Override = r =>
        {
            if (r.Schema == Prompts.WorkSchema && r.Prompt.Contains("Your task (t3)") && stop) { stop = false; _engine.Stop(_conv.Id); }
            if (r.Schema == Prompts.ProposalSchema && r.Prompt.Contains("- \"resume\"")) return Reply(new { kind = "resume", answer = "Kalan görev sürüyor." });
            return null;
        };
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.Equal("interrupted", _conv.Status);
        _engine.Send(_conv, _project, "Devam et, renk mavi olsun", "team");
        await Done();
        Assert.Single(_conv.Messages, m => m.Plan != null);
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
        Assert.Equal([1, 1, 2], Plan.Tasks.Select(t => t.Attempts));
        Assert.Contains("renk mavi olsun", _claude.Requests.Concat(_codex.Requests).Last(r => r.Prompt.Contains("Your task (t3)")).Prompt);
    }

    [Fact]
    public async Task A_new_chat_knows_the_other_chats_of_the_project()
    {
        await AddBoth();
        _conv.ProjectId = _project.Id;
        _engine.Send(_conv, _project, "Giriş ekranı yap", "team");
        await Done();
        var other = new Conversation { ProjectId = _project.Id };
        _engine.Send(other, _project, "Ne durumda?", "quick");
        await Until(() => !_engine.AnyRunning);
        var asked = _claude.Requests.Concat(_codex.Requests).Last(r => r.Schema == Prompts.AnswerSchema).Prompt;
        Assert.Contains("<other_chats_of_this_project>", asked);
        Assert.Contains("Giriş ekranı yap", asked);
    }

    [Fact]
    public void A_long_plan_still_takes_new_tasks()
    {
        List<PlanTask> Tasks(int n, string status) => [.. Enumerable.Range(1, n).Select(i => new PlanTask { Id = status[..1] + i, Title = "T", Status = status })];
        Assert.Null(Allocator.Validate(new Plan { Tasks = [.. Tasks(23, "done"), .. Tasks(5, "pending")] }));
        Assert.NotNull(Allocator.Validate(new Plan { Tasks = Tasks(25, "pending") }));
    }

    [Fact]
    public async Task Each_finished_task_tells_the_user_how_it_went()
    {
        await AddBoth();
        _claude.Override = _codex.Override = r => r.Schema == Prompts.WorkSchema && r.Prompt.Contains("(t1)") ? Reply(new { status = "done", summary = "teknik", notes = "", report = "Kayıt hazır." }) : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        var told = _conv.Messages.Where(m => m.Kind == "report").ToList();
        Assert.Equal(Plan.Tasks.Select(t => t.AgentId).Order(), told.Select(m => m.AgentId).Order());
        Assert.Equal("Kayıt hazır.", told.Single(m => m.AgentId == Plan.Tasks[0].AgentId).Text);
        Assert.Contains("teknik", Plan.Tasks[0].Result);
    }

    [Fact]
    public async Task A_question_can_still_be_answered_after_the_work_stopped()
    {
        await AddBoth();
        _claude.Override = _codex.Override = r => r.Schema == Prompts.WorkSchema && r.Prompt.Contains("(t1)") && !r.Prompt.Contains("answered: CSV") ? Reply(Needs("Hangi biçim?")) : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Until(() => _conv.Status == "question");
        var q = _conv.Messages.Single(m => m.Question != null);
        _engine.Stop(_conv.Id);
        await Until(() => _conv.Status == "interrupted");
        Assert.True(_conv.Waits(q));
        _engine.Answer(_conv, _project, q.Id, "CSV");
        await Done();
        Assert.Equal(("answered", "done"), (q.Question!.State, Plan.Tasks[0].Status));
    }

    [Fact]
    public async Task A_model_that_gives_up_is_replaced_by_a_stronger_one()
    {
        await AddBoth();
        _claude.Override = _codex.Override = r => r.Schema == Prompts.WorkSchema && r.Model!.EndsWith("-small") ? Reply(new { status = "blocked", summary = "", notes = "araç yok", question = "" }) : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.Equal(("done", 2, "standard"), (Plan.Tasks[0].Status, Plan.Tasks[0].Attempts, Plan.Tasks[0].Tier));
    }

    [Fact]
    public async Task A_lead_question_waits_for_the_answer_and_every_lead_hears_it()
    {
        await AddBoth();
        _claude.Override = r => r.Schema == Prompts.ProposalSchema && r.ResumeId is null ? Reply(new { kind = "question", answer = "Web mi masaüstü mü?", summary = "", approach = "", risks = Array.Empty<string>() }) : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Until(() => _conv.Status == "question");
        _engine.Send(_conv, _project, "Masaüstü", "team"); // With one open question, a chat message is its answer.
        await Done();
        Assert.Contains(_claude.Requests, r => r.Prompt.Contains("Masaüstü"));
        Assert.Contains(_codex.Requests, r => r.Prompt.Contains("Masaüstü"));
        Assert.EndsWith("plan final", Kinds);
    }

    [Fact]
    public async Task A_message_during_the_build_reaches_the_running_agent_and_can_add_and_cancel_tasks()
    {
        await AddBoth();
        var hold = true;
        _claude.Override = _codex.Override = r =>
        {
            if (r.Schema.Contains("\"forward\""))
                return Reply(new
                {
                    reply = "Tamam", forward = new[] { new { taskId = "t2", message = "Mavi olsun" } }, cancel = new[] { "t3" },
                    newTasks = new[] { new { id = "t9", title = "Ek", instructions = "Yap", files = new[] { "z" }, dependsOn = new[] { "t1" }, size = "S", tier = "light", effort = "low", why = "", preferredProvider = "any", pinned = false } },
                });
            if (r.Schema == Prompts.WorkSchema && r.Prompt.Contains("(t2)")) SpinWait.SpinUntil(() => !hold, 5000);
            return null;
        };
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Until(() => _conv.Messages.Any(m => m.Plan != null) && Plan.Tasks[1].Status == "running");
        _engine.Send(_conv, _project, "Mavi olsun, t3 gerekmez", "team");
        await Until(() => _claude.Steered.Concat(_codex.Steered).Any(s => s.Contains("Mavi olsun")));
        hold = false;
        await Done();
        Assert.Single(_claude.Steered.Concat(_codex.Steered), s => s.Contains("Mavi olsun"));
        Assert.Contains(_claude.Steered.Concat(_codex.Steered), s => s.Contains("Cancelled: \"Görev 3\""));
        Assert.Equal(["done", "done", "skipped", "done"], Plan.Tasks.Select(t => t.Status));
        Assert.Equal("idle", _conv.Status);
    }

    [Fact]
    public async Task A_message_during_the_debate_is_told_to_the_leads_and_a_late_one_changes_the_plan()
    {
        await AddBoth();
        var sent = 0;
        _claude.Override = _codex.Override = r =>
        {
            if (r.Schema == Prompts.PlanReviewSchema && Interlocked.Exchange(ref sent, 1) == 0) _engine.Send(_conv, _project, "Python kullanın", "team");
            return null;
        };
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.Contains(_claude.Requests.Concat(_codex.Requests), r => r.Schema.Contains("\"verification\"") && r.Prompt.Contains("Python kullanın"));
        Assert.Single(_conv.Messages, m => m.Plan != null);
        Assert.Equal("idle", _conv.Status);
    }

    [Fact]
    public async Task A_refused_model_falls_back_to_the_default()
    {
        await AddBoth();
        _claude.Override = _codex.Override = r => r.Schema == Prompts.WorkSchema && r.Model != null ? new(Failure.Other, "model yok") : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.All(Plan.Tasks, t => Assert.Equal(("done", 2), (t.Status, t.Attempts)));
    }

    [Fact]
    public async Task Changes_can_be_undone_and_redone_without_touching_later_edits()
    {
        string P(string n) => Path.Combine(_project.Path, n);
        File.WriteAllText(P("a.txt"), "bir\r\niki\n");
        File.WriteAllText(P("sil.txt"), "x");
        File.WriteAllText(P(".gitignore"), "gizli.txt\n");
        File.WriteAllText(P("gizli.txt"), "kullanıcının dosyası");
        var s = _engine.Snapshots;
        var before = await s.TakeAsync(_project);
        File.WriteAllText(P("a.txt"), "bir\r\nüç\n");
        File.Delete(P("sil.txt"));
        File.WriteAllText(P(".gitignore"), "");
        Directory.CreateDirectory(P("yeni klasör"));
        File.WriteAllText(P("yeni klasör/ğ [1].txt"), "y");
        var c = await s.CompareAsync(_project, before, await s.TakeAsync(_project));
        Assert.Equal([".gitignore M", "a.txt M", "sil.txt D", "yeni klasör/ğ [1].txt A"], c.Files.Select(f => f.Path + " " + f.Status));
        var diff = await s.DiffAsync(_project, c, "a.txt");
        Assert.Contains("-iki", diff);
        Assert.Contains("+üç", diff);

        Assert.Empty(await s.ApplyAsync(_project, c, c.Files.Select(f => f.Path).ToList(), true));
        Assert.Equal("bir\r\niki\n", File.ReadAllText(P("a.txt")));
        Assert.True(File.Exists(P("sil.txt")));
        Assert.False(Directory.Exists(P("yeni klasör")));
        Assert.Equal("kullanıcının dosyası", File.ReadAllText(P("gizli.txt")));

        File.WriteAllText(P("a.txt"), "elle");
        Assert.Equal(["a.txt"], await s.ApplyAsync(_project, c, c.Files.Select(f => f.Path).ToList(), false));
        Assert.Equal("elle", File.ReadAllText(P("a.txt")));
        Assert.False(File.Exists(P("sil.txt")));
        Assert.Equal("y", File.ReadAllText(P("yeni klasör/ğ [1].txt")));
        Assert.False(Directory.Exists(P(".git")));
    }

    [Fact]
    public async Task Stopping_keeps_the_partial_changes_undoable()
    {
        await AddBoth();
        _claude.Override = _codex.Override = r => { if (r.Schema == Prompts.WorkSchema) { File.WriteAllText(Path.Combine(r.Cwd, "yarim.txt"), "x"); } return null; };
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Until(() => File.Exists(Path.Combine(_project.Path, "yarim.txt")));
        _engine.Stop(_conv.Id);
        await Done();
        var m = _conv.Messages.Single(m => m.Kind == "changes");
        Assert.Empty(await _engine.ApplyChangesAsync(_conv, _project, m.Id, null, true));
        Assert.Empty(Directory.EnumerateFiles(_project.Path, "*", SearchOption.AllDirectories)); // A stopped task can leave an empty folder behind.
        Assert.All(m.Changes!.Files, f => Assert.True(f.Undone));
    }

    [Fact]
    public async Task A_permission_is_given_only_by_its_buttons_and_only_workers_get_tools()
    {
        await AddBoth();
        _accounts.Settings.ApprovePlan = false;
        _project.Instructions = "Türkçe yaz.";
        var asked = 0;
        var looks = new System.Collections.Concurrent.ConcurrentBag<(Access Access, bool ReadOnly)>();
        foreach (var p in new[] { _claude, _codex }) p.OnCall = r => looks.Add((r.Access, _tools.Find(r.Tools!.Token)!.ReadOnly));
        foreach (var p in new[] { _claude, _codex }) p.OnWork = async r => { if (Interlocked.Increment(ref asked) == 1) await _tools.Find(r.Tools!.Token)!.Ask("Gönderilsin mi?", [new("yes", "İzin ver"), new("no", "Reddet")]); };
        _engine.Send(_conv, _project, "Bir şey yap", "team");
        await Until(() => _conv.Messages.Any(m => m.Question?.Choices != null));
        var ask = _conv.Messages.First(m => m.Question?.Choices != null);
        Assert.Throws<UserError>(() => _engine.Answer(_conv.Id, ask.Id, "evet, tabii"));
        _engine.Answer(_conv.Id, ask.Id, "yes");
        await Done();
        Assert.Equal(("answered", "yes"), (ask.Question!.State, ask.Question.Answer));
        var all = _claude.Requests.Concat(_codex.Requests).ToList();
        Assert.NotEmpty(looks); // Whoever discusses gets only the tools that read.
        Assert.All(looks, l => Assert.Equal(l.Access != Access.Write, l.ReadOnly));
        Assert.All(all.Where(r => r.ResumeId is null), r => Assert.Contains("Türkçe yaz.", r.Prompt));
        Assert.All(all.Where(r => r.Tools != null), r => Assert.Null(_tools.Find(r.Tools!.Token)));
    }

    [Fact]
    public async Task Recurring_work_asked_for_in_the_chat_is_scheduled()
    {
        await AddBoth();
        foreach (var p in new[] { _claude, _codex }) p.Override = r => r.Schema != Prompts.ProposalSchema ? null : new(Failure.None, "",
            JsonDocument.Parse("""{"kind":"schedule","answer":"Her sabah özetlerim.","summary":"","approach":"","risks":[],"schedule":{"title":"Sabah özeti","request":"Özetle","time":"09:00","days":[1,9]}}""").RootElement.Clone(), "s");
        _engine.Send(_conv, _project, "Her pazartesi 9'da özetle", "team");
        await Done();
        var s = Assert.Single(_scheduled);
        Assert.Equal(("Sabah özeti", "Özetle", "09:00", _project.Id), (s.Title, s.Request, s.Time, s.ProjectId));
        Assert.Equal([1], s.Days);
        Assert.DoesNotContain(_conv.Messages, m => m.Plan != null);
    }

    async Task<string> Upload(string name, string content = "x") => (await _store.Attachments.AddAsync(name, new MemoryStream(System.Text.Encoding.UTF8.GetBytes(content)), default)).Id;

    [Fact]
    public async Task Attached_files_reach_the_agents_and_stay_out_of_the_shown_text()
    {
        await AddBoth();
        _engine.Send(_conv, _project, "Buna bak", "team", files: [await Upload("ekran 1.png"), await Upload("not.txt")]);
        await Done();
        var user = _conv.Messages[0];
        Assert.Equal(("Buna bak", "Buna bak"), (user.Text, _conv.Title));
        Assert.Equal([("ekran 1.png", true), ("not.txt", false)], user.Files!.Select(f => (f.Name, f.Image)));
        var picture = _store.Attachments.Find(_conv.Id, user.Files![0].Id)!;
        Assert.All(_claude.Requests.Concat(_codex.Requests), r => Assert.Equal(_store.Attachments.Folder(_conv.Id), r.Files));
        Assert.All(_claude.Requests.Concat(_codex.Requests).Where(r => r.Schema == Prompts.ProposalSchema || r.Schema == Prompts.WorkSchema), r => Assert.Equal([picture], Attachments.Pictures(r.Files, r.Prompt)));

        // A later message still knows them, and a message may be only a file.
        _engine.Send(_conv, _project, "", "team", files: [await Upload("tek.pdf")]);
        await Done();
        Assert.Contains(_claude.Requests.Concat(_codex.Requests), r => r.Prompt.Contains(picture) && r.Prompt.Contains("tek.pdf"));
        Assert.Contains(_conv.Messages, m => m.Author == "user" && m.Text == "" && m.Files!.Count == 1);

        var folder = _store.Attachments.Folder(_conv.Id);
        _store.DeleteConversation(_conv);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task Attachments_stay_in_their_folder()
    {
        var files = _store.Attachments;
        var a = await files.AddAsync("..\\..\\kötü:ad.png", new MemoryStream([1]), default);
        Assert.DoesNotContain(a.Name, c => c is '\\' or '/' or ':');
        Assert.Equal(80 + 4, (await files.AddAsync(new string('a', 300) + ".png", new MemoryStream([1]), default)).Name.Length);
        Assert.Throws<UserError>(() => files.Attach(_conv.Id, "x", ["../../etc"]));
        Assert.Throws<UserError>(() => files.Attach(_conv.Id, "x", [NewId.Short()]));
        Assert.Null(files.Find("..", a.Id));
        // A path that someone types into a message does not become an attachment.
        var typed = $"x\n\n<attached_files>\nnote\n{Path.Combine(_dir, "data", "settings.json")}\n</attached_files>";
        Assert.Equal((typed, 0), files.Split(_conv.Id, typed) is var (t, f) ? (t, f.Count) : default);
        // A refused message keeps its files for the next try.
        Assert.Throws<UserError>(() => _engine.Send(_conv, new Project { Path = Path.Combine(_dir, "yok") }, "x", "team", files: [a.Id]));
        Assert.Contains(a.Name, files.Attach(_conv.Id, "x", [a.Id]));
    }

    [Fact]
    public async Task One_member_answers_alone_while_the_team_works()
    {
        await AddBoth();
        var hold = new TaskCompletionSource();
        _claude.OnWork = _codex.OnWork = _ => hold.Task;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        // A task is "running" a moment before its agent is called, and two start here.
        await Until(() => _claude.Requests.Concat(_codex.Requests).Count(r => r.Schema == Prompts.WorkSchema) == 2);
        var task = Plan.Tasks.First(t => t.Status == "running");
        var before = _claude.Requests.Concat(_codex.Requests).Count(r => r.Schema == Prompts.WorkSchema);
        var id = _engine.Ask(_conv, _project, "Neredesin?", task.Provider!, task.AgentId);
        Assert.True(_engine.Asking(_conv.Id));
        await Until(() => _conv.Messages.Any(m => m.ReplyTo == id));
        await Until(() => !_engine.Asking(_conv.Id));
        var (question, answer) = (_conv.Messages.Single(m => m.Id == id), _conv.Messages.Single(m => m.ReplyTo == id));
        Assert.Equal((task.AgentId, task.AgentId, task.Provider, "text"), (question.Target, answer.Target, answer.Provider, answer.Kind));
        var request = _claude.Requests.Concat(_codex.Requests).Single(r => r.Prompt.Contains("Neredesin?"));
        Assert.Equal((Access.ReadOnly, task.Provider), (request.Access, request.Account.Provider));
        Assert.Contains(task.Title, request.Prompt);
        Assert.Equal("running", task.Status);
        Assert.Equal(before, _claude.Requests.Concat(_codex.Requests).Count(r => r.Schema == Prompts.WorkSchema));
        Assert.Throws<UserError>(() => _engine.Ask(_conv, _project, "x", "antigravity", null));
        hold.SetResult();
        await Done();
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
    }

    [Fact]
    public async Task Idle_provider_takes_a_part_of_a_running_task()
    {
        await AddBoth();
        var helped = new TaskCompletionSource();
        // Only the UI task runs long; the other provider has nothing to do until it ends.
        _claude.OnWork = _codex.OnWork = r => r.Prompt.Contains("(t2)") ? helped.Task : Task.CompletedTask;
        AgentResult? Part(AgentRequest r)
        {
            if (r.Schema == Prompts.WorkSchema && r.Prompt.Contains("(yrd-t2)")) helped.TrySetResult();
            return r.Schema == Prompts.SplitSchema ? Reply(new { possible = true, title = "Form", instructions = "Formu yaz", files = new[] { "demo/ui/form.js" }, tier = "standard", effort = "medium" }) : null;
        }
        _claude.Override = _codex.Override = Part;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        var (whole, part) = (Plan.Tasks.Single(t => t.Id == "t2"), Plan.Tasks.Single(t => t.Id == "yrd-t2"));
        Assert.Equal(("t2", "done", "done"), (part.PartOf, part.Status, whole.Status));
        Assert.NotEqual(whole.Provider, part.Provider);
        Assert.True(part.StartedAt < whole.FinishedAt);
        Assert.Contains("yrd-t2", Plan.Tasks.Single(t => t.Id == "t3").DependsOn);
        Assert.Contains((whole.Provider == "claude" ? _claude : _codex).Steered, s => s.Contains("demo/ui/form.js"));
    }

    [Fact]
    public async Task Help_can_be_turned_off_and_a_failed_search_changes_nothing()
    {
        await AddBoth();
        _claude.Override = _codex.Override = r => r.Schema == Prompts.SplitSchema ? throw new InvalidOperationException("x") : null;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
        Assert.DoesNotContain(_conv.Messages, m => m.Kind == "error");
        _claude.Requests.Clear(); _codex.Requests.Clear();
        _accounts.SaveSettings(new Settings { ApprovePlan = false, Help = false });
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.DoesNotContain(_claude.Requests.Concat(_codex.Requests), r => r.Schema == Prompts.SplitSchema);
    }

    [Fact]
    public async Task Work_moves_to_the_other_provider_before_the_quota_ends()
    {
        await AddBoth();
        _accounts.SaveSettings(new Settings { ApprovePlan = false, Help = false });
        AgentRequest? first = null;
        _claude.OnWork = async r =>
        {
            if (!r.Prompt.Contains("(t2)")) return;
            first = r;
            r.OnQuota!(new Quota { Windows = [new("five_hour", "5", 95, DateTimeOffset.UtcNow.AddHours(3))] });
            for (var i = 0; i < 300 && !_claude.Steered.Contains(Prompts.HandOver); i++) await Task.Delay(10);
        };
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Until(() => _claude.Steered.Contains(Prompts.HandOver));
        await Done();
        Assert.NotNull(first);
        Assert.Single(_claude.Steered, s => s == Prompts.HandOver);
        Assert.All(Plan.Tasks, t => Assert.Equal("done", t.Status));
    }

    [Fact]
    public async Task A_handed_over_task_continues_with_the_notes_of_the_first_agent()
    {
        await AddBoth();
        _accounts.SaveSettings(new Settings { ApprovePlan = false, Help = false });
        _claude.Override = r =>
        {
            if (r.Schema != Prompts.WorkSchema || !r.Prompt.Contains("(t2)")) return null;
            r.OnQuota!(new Quota { Windows = [new("five_hour", "5", 95, DateTimeOffset.UtcNow.AddHours(3))] });
            for (var i = 0; i < 300 && !_claude.Steered.Contains(Prompts.HandOver); i++) Thread.Sleep(10);
            return Reply(new { status = "handover", summary = "Liste bitti", notes = "Form kaldı", question = "" });
        };
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        var t = Plan.Tasks.Single(t => t.Id == "t2");
        Assert.Equal(("done", "codex", 2, "claude"), (t.Status, t.Provider, t.Attempts, t.Avoid));
        Assert.Contains(_codex.Requests, r => r.Schema == Prompts.WorkSchema && r.Prompt.Contains("Liste bitti") && r.Prompt.Contains("Form kaldı"));
        Assert.Contains(_conv.Messages, m => m.Kind == "notice" && m.Text.Contains(t.Title));
    }

    [Fact]
    public async Task Fast_mode_lowers_the_effort_of_claude_only_and_hurries_running_agents()
    {
        await AddBoth();
        _accounts.SaveSettings(new Settings { ApprovePlan = false, Help = false });
        Assert.Equal("high", _accounts.Speed("claude", "high"));
        var hold = new TaskCompletionSource();
        _claude.OnWork = _codex.OnWork = _ => hold.Task;
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Until(() => _conv.Messages.Any(m => m.Plan?.Tasks.Any(t => t.Status == "running") == true));
        Assert.True(_engine.Working);
        _accounts.Settings.Fast = true;
        Assert.True(_engine.Hurry() > 0);
        Assert.Equal(0, _engine.Hurry()); // Once is enough for each agent.
        await Until(() => _claude.Steered.Concat(_codex.Steered).Contains(Prompts.Hurry));
        Assert.Equal(["high", "medium", "medium", "low"], new[] { "xhigh", "high", null, "medium" }.Select(e => _accounts.Speed("claude", e)));
        Assert.Equal("high", _accounts.Speed("codex", "high"));
        // The effort chosen under the message box goes before the plan's, but not before one chosen for a single task.
        _accounts.Settings.TaskEffort["codex"] = "low";
        Assert.Equal(["low", "high", "high"], new[] { _accounts.EffortFor("codex", null, "high", false), _accounts.EffortFor("codex", null, "high", true), _accounts.EffortFor("claude", null, "high", false) });
        _accounts.Settings.TaskEffort.Clear();
        hold.SetResult();
        await Done();
        Assert.False(_engine.Working);
    }

    [Fact]
    public async Task Account_model_effort_and_speed_are_kept_with_what_an_agent_did()
    {
        await AddBoth();
        _accounts.SaveSettings(new Settings { ApprovePlan = false, Help = false, Fast = true });
        _engine.Send(_conv, _project, "Uygulama yap", "team");
        await Done();
        Assert.All(Plan.Tasks, t => Assert.True(t.UsedFast));
        var said = _conv.Messages.Where(m => m.Author == "agent" && m.AgentId != null && m.Kind != "final").ToList();
        Assert.NotEmpty(said);
        Assert.All(said, m => Assert.True(m.Fast && m.Model != null && m.Effort != null && _accounts.All.Single(a => a.Provider == m.Provider).Label == m.Account, m.Kind));

        // An alias shows the version that it stood for, also after the list of models is read again.
        var alias = _accounts.CatalogsCopy()["claude"].Models[0].Id;
        _accounts.Resolved("claude", alias, "claude-sonnet-4-6");
        Assert.Equal("claude-sonnet-4-6", _accounts.CatalogsCopy()["claude"].Models[0].Current);
    }
}
