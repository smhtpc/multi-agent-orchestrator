using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Orchestrator.Core.Providers;

public partial class ClaudeProvider(string scratchDir) : IProvider
{
    public string Id => "claude";
    public string Name => "Claude";
    public bool MultipleAccounts => true;
    public string? InstallScript => "https://claude.ai/install.ps1";
    public IReadOnlyList<string> LoginArgs => ["auth", "login"];
    public IReadOnlyList<string> LogoutArgs => ["auth", "logout"];

    static readonly string Installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
    public IReadOnlyList<string>? UpdateArgs(Settings s) => Installed.Equals(FindExecutable(s), StringComparison.OrdinalIgnoreCase) ? ["update"] : null;

    public string? FindExecutable(Settings s)
    {
        var npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe");
        return Cli.Newest(s, Id, "claude.exe", Installed, npm, FromDesktopApp(DesktopFolders()));
    }

    /// <summary>Where the Claude desktop app keeps its own copy of Claude Code: the Store package, its older location and the classic installer.</summary>
    static IEnumerable<string> DesktopFolders()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        static IEnumerable<string> Sub(string dir, string pattern) => Directory.Exists(dir) ? Directory.EnumerateDirectories(dir, pattern) : [];
        return [.. Sub(Path.Combine(local, "Claude-Data"), "claude_*").Select(d => Path.Combine(d, "claude-code")),
            .. Sub(Path.Combine(local, "Packages"), "Claude_*").Select(d => Path.Combine(d, "LocalCache", "Roaming", "Claude", "claude-code")),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude-code")];
    }

    /// <summary>The newest copy. Each update gets a new folder (version, then sometimes a build id), so the path is looked up on every use.</summary>
    public static string? FromDesktopApp(IEnumerable<string> folders)
    {
        try
        {
            var deep = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2, IgnoreInaccessible = true };
            return folders.Where(Directory.Exists).SelectMany(d => new DirectoryInfo(d).EnumerateFiles("claude.exe", deep))
                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
        }
        catch (IOException) { return null; } // The app is replacing its copy right now.
    }

    public Dictionary<string, string> Env(Account a) => a.Home is null ? [] : new() { ["CLAUDE_CONFIG_DIR"] = a.Home };

    public async Task<Identity> IdentifyAsync(Account a, Settings s, CancellationToken ct)
    {
        var (_, output, _) = await Processes.CaptureAsync(
            Processes.Info(this.Require(s), ["auth", "status"], scratchDir, Env(a)), null, TimeSpan.FromSeconds(30), ct);
        try
        {
            using var d = JsonDocument.Parse(output);
            return new(d.RootElement.Bool("loggedIn"), d.RootElement.Str("email"), d.RootElement.Str("subscriptionType"),
                d.RootElement.Str("orgId"), d.RootElement.Str("orgName"));
        }
        catch (JsonException) { return new(false); }
    }

    public async Task<Quota?> ReadQuotaAsync(Account a, Settings s, CancellationToken ct)
    {
        // "/usage" is answered by the CLI itself: no model call, no cost.
        var (_, output, _) = await Processes.CaptureAsync(Processes.Info(this.Require(s),
            ["-p", "--output-format", "json", "--strict-mcp-config", "--no-session-persistence"], scratchDir, Env(a)), "/usage", TimeSpan.FromSeconds(45), ct);
        try
        {
            using var d = JsonDocument.Parse(output);
            return ParseUsage(d.RootElement.Str("result") ?? "", DateTimeOffset.UtcNow);
        }
        catch (JsonException) { return null; }
    }

    public static Quota? ParseUsage(string text, DateTimeOffset now)
    {
        var list = new List<QuotaWindow>();
        foreach (Match m in UsageLine().Matches(text))
        {
            var name = m.Groups[1].Value.Trim();
            var (id, label, scoped) = name switch
            {
                "session" => ("five_hour", I18n.T("5 saatlik"), false),
                "week (all models)" or "week" => ("seven_day", I18n.T("Haftalık"), false),
                _ => (name, I18n.T("Haftalık") + " " + name.Replace("week", "").Trim(' ', '(', ')'), true),
            };
            list.Add(new(id, label, double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), ParseReset(m.Groups[3].Value, now), scoped));
        }
        return list.Count == 0 ? null : new Quota { Windows = list, FetchedAt = now };
    }

    static DateTimeOffset? ParseReset(string text, DateTimeOffset now)
    {
        var m = ResetText().Match(text);
        if (!m.Success) return null;
        TimeZoneInfo tz;
        try { tz = TimeZoneInfo.FindSystemTimeZoneById(m.Groups[2].Value); }
        catch (Exception e) when (e is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
        var local = TimeZoneInfo.ConvertTime(now, tz);
        foreach (var f in new[] { "MMM d, h:mmtt", "MMM d, htt", "h:mmtt", "htt" })
            if (DateTime.TryParseExact(m.Groups[1].Value.Trim(), f, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out var t))
            {
                var dated = f.StartsWith("MMM");
                var day = dated ? new DateTime(local.Year, t.Month, t.Day) : local.Date;
                var at = day + t.TimeOfDay;
                if (at < local.DateTime.AddHours(-1)) at = dated ? at.AddYears(1) : at.AddDays(1);
                return new DateTimeOffset(at, tz.GetUtcOffset(at)).ToUniversalTime();
            }
        return null;
    }

    public static Quota? ParseRateLimit(JsonElement info)
    {
        var list = new List<QuotaWindow>();
        if (info.Obj("unifiedWindows") is { ValueKind: JsonValueKind.Object } w)
            foreach (var p in w.EnumerateObject())
                if (p.Value.Num("utilization") is { } u)
                    list.Add(new(p.Name, p.Name switch { "five_hour" => I18n.T("5 saatlik"), "seven_day" => I18n.T("Haftalık"), _ => p.Name }, Math.Round(u * 100, 1),
                        Unix(p.Value.Num("resetsAt")), p.Name is not ("five_hour" or "seven_day")));
        var rejected = info.Str("status") == "rejected";
        if (list.Count == 0 && !rejected) return null;
        return new Quota { Windows = list, BlockedUntil = rejected ? Unix(info.Num("resetsAt")) ?? DateTimeOffset.UtcNow.AddMinutes(30) : null };
    }

    static DateTimeOffset? Unix(double? s) => s is { } v ? DateTimeOffset.FromUnixTimeSeconds((long)v) : null;

    /// <summary>Asks the CLI what the account can use. That starts no turn and spends nothing.</summary>
    public async Task<ModelCatalog> ModelsAsync(Account a, Settings s, CancellationToken ct)
    {
        var (_, output, _) = await Processes.CaptureAsync(Processes.Info(this.Require(s), ["-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--strict-mcp-config"], scratchDir, Env(a)),
            Json.Write(new { type = "control_request", request_id = "models", request = new { subtype = "initialize" } }) + "\n", TimeSpan.FromSeconds(60), ct);
        foreach (var line in output.Split('\n'))
            try
            {
                using var d = JsonDocument.Parse(line);
                if (d.RootElement.Obj("response")?.Obj("response")?.Obj("models") is { ValueKind: JsonValueKind.Array } list && ParseModels(list) is { Models.Count: > 0 } found) return found;
            }
            catch (JsonException) { }
        return Families;
    }

    /// <summary>The CLI lists the newest model of each family under an alias such as "opus", and earlier ones by their id.</summary>
    public static ModelCatalog ParseModels(JsonElement list)
    {
        var all = list.EnumerateArray().Where(m => m.Str("value") is { Length: > 0 }).ToList();
        var models = all.Where(m => m.Str("value") != "default").Select(m => new ModelInfo(m.Str("value")!, m.Str("displayName") ?? m.Str("value")!, m.Str("description") ?? "", [.. m.Strings("supportedEffortLevels")])
            { Current = m.Str("resolvedModel") }).ToList();
        var tiers = Families.Tiers.Where(t => models.Exists(m => m.Id == t.Value)).ToDictionary();
        // The CLI's default can stay on the model before for a while. The family's alias does not.
        if (all.Find(m => m.Str("value") == "default") is { ValueKind: JsonValueKind.Object } d && models.Find(m => (d.Str("resolvedModel") ?? "").StartsWith($"claude-{m.Id}-")) is { } usual) tiers["lead"] = usual.Id;
        return new(models, tiers);
    }

    // Used when the CLI does not answer. The aliases always point to the current model of each family.
    static readonly List<string> Efforts = ["low", "medium", "high", "xhigh", "max"];
    static readonly ModelCatalog Families = new(
        [new("fable", "Fable", "", Efforts), new("opus", "Opus", "", Efforts), new("sonnet", "Sonnet", "", Efforts), new("haiku", "Haiku", "", Efforts)],
        new() { ["light"] = "haiku", ["standard"] = "sonnet", ["strong"] = "opus" });

    static string UserLine(string text) => Json.Write(new { type = "user", message = new { role = "user", content = text } });

    public async Task<AgentResult> RunAsync(AgentRequest r, CancellationToken ct)
    {
        // Helpers of its own are for tasks only: a discussion or a review that calls them would spend quota without making anything faster.
        var args = new List<string> { "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--strict-mcp-config",
            "--disallowedTools", r.Helpers ? "AskUserQuestion" : "Agent,Task,AskUserQuestion", "--json-schema", r.Schema };
        // Nothing stops for a question here: what the CLI's own safety check refuses stays undone, and the agent reports it.
        // The app itself asks about folders outside the project, through the hook below.
        args.AddRange(["--permission-prompts", "none", "--allowedTools", "WebSearch,WebFetch,Skill" + (r.Tools is null ? "" : ",mcp__team")]);
        if (r.Access == Access.ReadOnly) args.AddRange(["--tools", "Read,Glob,Grep,WebSearch,WebFetch,Skill", "--permission-mode", "dontAsk"]);
        else args.AddRange(["--permission-mode", r.Settings.Permission == "auto" ? "auto" : "acceptEdits"]);
        if (!string.IsNullOrWhiteSpace(r.Model)) args.AddRange(["--model", r.Model]);
        if (r.Effort != null) args.AddRange(["--effort", r.Effort]);
        if (r.Files != null) args.AddRange(["--add-dir", r.Files]);
        if (r.ResumeId != null) args.AddRange(["--resume", r.ResumeId]);
        var env = Env(r.Account);
        if (r.Helpers) { args.Add("--forward-subagent-text"); env["CLAUDE_CODE_PRINT_BG_WAIT_CEILING_MS"] = "3600000"; } // Helpers may still work when the agent ends its turn.
        if (r.Account.Home is { } home) OwnFiles.Bring(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude"), home, "CLAUDE.md", "rules", "skills", "commands");
        // The project's memory in this app takes its place, because ChatGPT and the other accounts see that one too.
        if (r.Account.Home != null && r.Tools != null) env["CLAUDE_CODE_DISABLE_AUTO_MEMORY"] = "1";
        if (r.Tools is { } tools)
        {
            var server = new { type = "http", url = tools.Url, headers = new { Authorization = "Bearer " + tools.Token } };
            args.AddRange(["--mcp-config", Json.Write(new { mcpServers = new { team = server } })]);
            var hook = new { type = "http", url = tools.Url + "/before", headers = new { Authorization = "Bearer " + tools.Token }, timeout = 86400 };
            args.AddRange(["--settings", Json.Write(new { hooks = new { PreToolUse = new[] { new { matcher = "Read|Glob|Grep|LSP|Edit|Write|MultiEdit|NotebookEdit|Bash|PowerShell", hooks = new[] { hook } } } } })]);
            // A tool may wait for the user's answer. Long waits must not move to the background, where the agent would go on without it.
            (env["MCP_TOOL_TIMEOUT"], env["CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT"], env["CLAUDE_CODE_MCP_AUTO_BACKGROUND_MS"]) = ("86400000", "86400000", "0");
        }

        AgentResult? result = null;
        string? session = null;
        DateTimeOffset? blocked = null;
        TokenUsage? usage = null;
        var steps = new OpenSteps(r.OnActivity);
        var helpers = new Dictionary<string, HelperWork>();
        // Messages written here reach the model at its next step. Closing stdin after the last result lets the process end.
        var gate = new object();
        StreamWriter? stdin = null;
        var finished = false;
        var background = false;
        void Ready(StreamWriter w)
        {
            lock (gate) { stdin = w; if (finished) { w.Close(); return; } }
            r.Steering?.Open(text =>
            {
                lock (gate)
                {
                    if (finished) return Task.FromResult(false);
                    try { w.WriteLine(UserLine(text)); w.Flush(); return Task.FromResult(true); }
                    catch (Exception e) when (e is IOException or ObjectDisposedException) { return Task.FromResult(false); }
                }
            });
        }
        void OnLine(string line)
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); } catch (JsonException) { return; }
            using (doc)
            {
                var e = doc.RootElement;
                session = e.Str("session_id") ?? session;
                switch (e.Str("type"))
                {
                    case "system" when e.Str("subtype") == "init" && e.Str("model") is { } m: r.OnActivity?.Invoke(new("model", m)); break;
                    case "system" when e.Str("subtype") == "status" && e.Str("status") == "compacting": r.OnActivity?.Invoke(new("now", "", Act: "compact")); break;
                    case "system" when e.Str("subtype") == "api_retry": r.OnActivity?.Invoke(new("now", "", Act: "retry")); break;
                    case "system" when e.Str("subtype") == "task_notification" && e.Str("tool_use_id") is { } ended: End(ended); break;
                    case "assistant":
                        background |= e.Obj("message")?.Obj("content") is { ValueKind: JsonValueKind.Array } parts && parts.EnumerateArray().Any(c => c.Str("name") == "Monitor" || c.Obj("input")?.Bool("run_in_background") == true);
                        OnAssistant(e, r, e.Str("parent_tool_use_id") is { } by ? Helper(by) : null, steps, Helper);
                        break;
                    case "user" when e.Str("parent_tool_use_id") is { } of: OnToolResult(e, r, Helper(of), Helper(of).Steps); break;
                    case "user":
                        foreach (var id in OnToolResult(e, r, null, steps))
                            if (helpers.ContainsKey(id) && e.Obj("tool_use_result")?.Str("status") != "async_launched") End(id);
                        break;
                    case "rate_limit_event" when e.Obj("rate_limit_info") is { } info && ParseRateLimit(info) is { } q:
                        blocked = q.BlockedUntil ?? blocked;
                        r.OnQuota?.Invoke(q);
                        break;
                    case "result":
                        // A turn that only took note of a late helper must not hide the answer given before.
                        if (ParseResult(e, session, blocked) is var next && (next.Ok || result is not { Ok: true })) result = next;
                        if (ParseTokens(e) is { } u) usage += u;
                        if (helpers.Values.Any(h => !h.Ended)) r.OnActivity?.Invoke(new("now", "", Act: "team"));
                        else if (background) r.OnActivity?.Invoke(new("now", "", Act: "wait")); // The CLI may wait for its commands before it ends.
                        if (e.Num("queued_turn_count") is > 0) break;
                        lock (gate) { finished = true; try { stdin?.Close(); } catch (IOException) { } }
                        break;
                }
            }
        }
        HelperWork Helper(string id)
        {
            if (helpers.TryGetValue(id, out var h)) return h;
            return helpers[id] = new(id, new(a => r.OnActivity?.Invoke(a with { Helper = id })));
        }
        void End(string id)
        {
            if (helpers.TryGetValue(id, out var h) && !h.Ended) { h.Ended = true; r.OnActivity?.Invoke(new("helper-end", "", Helper: id)); }
        }
        var (code, err) = await Processes.RunAsync(Processes.Info(this.Require(r.Settings), args, r.Cwd, env), UserLine(r.Prompt) + "\n", OnLine, ct, Ready);
        foreach (var h in helpers.Values) foreach (var u in h.Usage.Values) usage += u;
        if (result != null) return result with { Usage = usage };
        return new(Failure.Other, I18n.T("Claude sonuç vermeden kapandı (kod {0}). {1}", code, ActivityFeed.Trim(err, 400)), null, session);
    }

    public static AgentResult ParseResult(JsonElement e, string? session, DateTimeOffset? blocked)
    {
        var text = e.Str("result") ?? string.Join("; ", e.Strings("errors"));
        if (!e.Bool("is_error") && e.Str("subtype") == "success")
            return e.Obj("structured_output") is { } data ? new(Failure.None, text, data.Clone(), session) : AgentResult.FromText(text, session);
        var status = e.Num("api_error_status");
        if (blocked != null || (status == 429 && LimitText().IsMatch(text))) return new(Failure.Quota, text, null, session) { ResetsAt = blocked };
        // The CLI gives up after a few minutes without a connection.
        if (e.Str("terminal_reason") == "api_error" && (status >= 500 || status is null && NetworkText().IsMatch(text))) return new(Failure.Offline, text, null, session);
        return new(status is 401 or 403 ? Failure.Auth : Failure.Other, text.Length > 0 ? text : e.Str("subtype") ?? I18n.T("Bilinmeyen hata"), null, session);
    }

    /// <summary>Tokens of this turn. "modelUsage" would also count the earlier turns of a resumed session.</summary>
    public static TokenUsage? ParseTokens(JsonElement e)
    {
        if (e.Obj("usage") is not { } u) return null;
        long N(string k) => (long)(u.Num(k) ?? 0);
        return new(N("input_tokens") + N("cache_creation_input_tokens") + N("cache_read_input_tokens"), N("cache_read_input_tokens"), N("output_tokens"), N("cache_creation_input_tokens"));
    }

    /// <summary>A helper that the agent called with its Agent tool, known by the id of that call.</summary>
    sealed class HelperWork(string id, OpenSteps steps)
    {
        public string Id => id;
        public OpenSteps Steps => steps;
        public bool Ended;
        public string? Model;
        /// <summary>By message, because each one is reported once for every block in it.</summary>
        public Dictionary<string, TokenUsage> Usage { get; } = [];
    }

    static List<string> OnToolResult(JsonElement e, AgentRequest r, HelperWork? helper, OpenSteps steps)
    {
        var ended = new List<string>();
        if (e.Obj("message")?.Obj("content") is not { ValueKind: JsonValueKind.Array } content) return ended;
        foreach (var c in content.EnumerateArray().Where(c => c.Str("type") == "tool_result"))
        {
            var text = c.Str("content") ?? (c.Obj("content") is { ValueKind: JsonValueKind.Array } parts ? string.Join("\n", parts.EnumerateArray().Select(p => p.Str("text"))) : "");
            if (text != "Structured output provided successfully") r.OnActivity?.Invoke(new("output", text, Helper: helper?.Id));
            if (c.Str("tool_use_id") is not { } id) continue;
            steps.End(id);
            ended.Add(id);
        }
        return ended;
    }

    static void OnAssistant(JsonElement e, AgentRequest r, HelperWork? helper, OpenSteps steps, Func<string, HelperWork> find)
    {
        if (e.Obj("message") is not { } message || message.Obj("content") is not { ValueKind: JsonValueKind.Array } content) return;
        void Report(Activity a) => r.OnActivity?.Invoke(a with { Helper = helper?.Id });
        steps = helper?.Steps ?? steps;
        if (helper != null)
        {
            if (message.Str("model") is { } model && model != helper.Model) Report(new("model", helper.Model = model));
            if (message.Str("id") is { } m && ParseTokens(message) is { } u) helper.Usage[m] = u;
        }
        foreach (var c in content.EnumerateArray())
        {
            if (c.Str("type") is "thinking" or "redacted_thinking") Report(new("now", "", Act: "think"));
            else if (c.Str("type") == "text") Report(new("text", c.Str("text") ?? ""));
            else if (c.Str("type") == "tool_use" && c.Str("name") is { } tool && tool != "StructuredOutput" && !tool.StartsWith("mcp__team__")) // The tool server logs its own calls.
            {
                var input = c.Obj("input") ?? default;
                var id = c.Str("id") ?? "";
                if (tool is "Agent" or "Task")
                {
                    find(id);
                    r.OnActivity?.Invoke(new("helper", input.Str("description") ?? "", On: input.Str("prompt") ?? "", Helper: id));
                    if (input.Str("model") is { } wanted) r.OnActivity?.Invoke(new("model", wanted, Helper: id));
                    steps.Start(id, "team", input.Str("description") ?? "");
                    Report(new("now", "", Act: "team", On: input.Str("description") ?? ""));
                    continue;
                }
                var path = input.Str("file_path") ?? input.Str("notebook_path");
                var edit = tool is "Edit" or "Write" or "MultiEdit" or "NotebookEdit";
                // A command is told by what it is for, where the agent said so.
                var on = path != null ? Path.GetFileName(path) : (tool is "Bash" or "PowerShell" && input.Str("description") is { Length: > 0 } about ? about : input.Str("command")) ?? input.Str("pattern") ?? input.Str("query") ?? input.Str("url") ?? input.Str("skill") ?? "";
                var act = edit ? "edit" : tool switch
                {
                    "Read" => "read", "Glob" or "Grep" or "LSP" => "find", "WebSearch" => "web", "WebFetch" => "page", "Bash" or "PowerShell" => "run", "Skill" => "skill",
                    "TodoWrite" or "TaskCreate" or "TaskUpdate" or "TaskList" or "TaskGet" => "plan", "TaskOutput" or "BashOutput" or "Monitor" => "wait", "ToolSearch" => "think", _ => "tool",
                };
                steps.Start(id, act, act == "tool" && on == "" ? tool : on);
                Report(new(edit ? "edit" : "tool", $"{tool}: {on}", edit ? path : null, act, act == "tool" && on == "" ? tool : on));
            }
        }
    }

    [GeneratedRegex(@"^Current (.+?): (\d+(?:\.\d+)?)% used(.*)$", RegexOptions.Multiline)] private static partial Regex UsageLine();
    [GeneratedRegex(@"resets (.+?) \(([^)]+)\)")] private static partial Regex ResetText();
    [GeneratedRegex(@"connect|network|socket|timed? ?out|fetch failed|\bE(CONN|NOTFOUND|AI_AGAIN|TIMEDOUT|PIPE)", RegexOptions.IgnoreCase)] private static partial Regex NetworkText();
    [GeneratedRegex("limit", RegexOptions.IgnoreCase)] private static partial Regex LimitText();
}
