using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orchestrator.Core.Providers;

/// <summary>Drives "codex app-server" (JSON-RPC over stdio), one process per turn.</summary>
public class CodexProvider(string scratchDir) : IProvider
{
    public string Id => "codex";
    public string Name => "ChatGPT";
    public bool MultipleAccounts => true;
    public string? InstallScript => "https://chatgpt.com/codex/install.ps1";
    // Otherwise the script asks whether to start Codex at the end.
    public Dictionary<string, string> InstallEnv => new() { ["CODEX_NON_INTERACTIVE"] = "1" };
    public IReadOnlyList<string> LoginArgs => ["login"];
    public IReadOnlyList<string> LogoutArgs => ["logout"];

    static readonly string Installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "OpenAI", "Codex", "bin", "codex.exe");
    public IReadOnlyList<string>? UpdateArgs(Settings s) => Installed.Equals(FindExecutable(s), StringComparison.OrdinalIgnoreCase) ? ["update"] : null;

    public string? FindExecutable(Settings s)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // The Codex desktop app keeps its CLI in a folder named after the build, so take the newest.
        var bin = Path.Combine(local, "OpenAI", "Codex", "bin");
        var bundled = Directory.Exists(bin)
            ? new DirectoryInfo(bin).EnumerateDirectories().Select(d => new FileInfo(Path.Combine(d.FullName, "codex.exe")))
                .Where(f => f.Exists).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName : null;
        // The install script puts its folder on PATH, but an app that is already open does not see the change.
        return Cli.Find(s, Id, "codex.exe", Installed, Path.Combine(bin, "codex.exe"), bundled);
    }

    public Dictionary<string, string> Env(Account a) => a.Home is null ? [] : new() { ["CODEX_HOME"] = a.Home };

    // A new CODEX_HOME reports its Windows sandbox as "notConfigured". "elevated" would need an administrator prompt per account.
    public void PrepareHome(string home) => File.WriteAllText(Path.Combine(home, "config.toml"), "[windows]\nsandbox = \"unelevated\"\n");

    public async Task<Identity> IdentifyAsync(Account a, Settings s, CancellationToken ct)
    {
        await using var c = await ConnectAsync(a, s, scratchDir, ct);
        var acc = (await c.CallAsync("account/read", new { refreshToken = false })).Obj("account");
        if (acc is not { } x) return new(false);
        string? workspace = null;
        // Only the usage reading names the workspace. Without it the login still counts.
        if (x.Str("email") != null)
            try { workspace = (await c.CallAsync("account/rateLimits/read", null).WaitAsync(TimeSpan.FromSeconds(15), ct)).Str("accountId"); }
            catch (Exception e) when (e is RpcException or IOException or TimeoutException) { }
        return new(true, x.Str("email"), x.Str("planType") ?? x.Str("type"), workspace, x.Str("workspaceName"));
    }

    public async Task<Quota?> ReadQuotaAsync(Account a, Settings s, CancellationToken ct)
    {
        await using var c = await ConnectAsync(a, s, scratchDir, ct);
        var res = await c.CallAsync("account/rateLimits/read", null);
        return res.Obj("rateLimits") is { } rl ? ParseLimits(rl) : null;
    }

    public static Quota? ParseLimits(JsonElement rl)
    {
        // Other buckets are separate, per-model limits; "codex" is the one that covers ordinary use.
        if (rl.Str("limitId") is { } id && id != "codex") return null;
        var list = new List<QuotaWindow>();
        foreach (var key in new[] { "primary", "secondary" })
            if (rl.Obj(key) is { } w && w.Num("usedPercent") is { } used)
            {
                var mins = w.Num("windowDurationMins");
                var label = mins switch { null => key, 1440 => I18n.T("Günlük"), <= 720 => I18n.T("{0} saatlik", (mins.Value / 60).ToString("0.#", I18n.Culture)), >= 9000 and <= 11000 => I18n.T("Haftalık"), _ => I18n.T("{0} günlük", (mins.Value / 1440).ToString("0.#", I18n.Culture)) };
                list.Add(new(mins switch { 300 => "five_hour", >= 9000 and <= 11000 => "seven_day", _ => key }, label, used, w.Num("resetsAt") is { } r ? DateTimeOffset.FromUnixTimeSeconds((long)r) : null));
            }
        return list.Count == 0 ? null : new Quota { Windows = list };
    }

    public async Task<ModelCatalog> ModelsAsync(Account a, Settings s, CancellationToken ct)
    {
        await using var c = await ConnectAsync(a, s, scratchDir, ct);
        var data = (await c.CallAsync("model/list", new { })).Obj("data");
        return data is { ValueKind: JsonValueKind.Array } d ? ParseModels(d) : ModelCatalog.Empty;
    }

    public static ModelCatalog ParseModels(JsonElement data)
    {
        var all = data.EnumerateArray().Where(m => !m.Bool("hidden") && m.Str("model") != null).ToList();
        var models = all.Select(m => new ModelInfo(m.Str("model")!, m.Str("displayName") ?? m.Str("model")!, m.Str("description") ?? "",
            m.Obj("supportedReasoningEfforts")?.EnumerateArray().Select(e => e.Str("reasoningEffort")!).ToList() ?? []) { DefaultEffort = m.Str("defaultReasoningEffort") }).ToList();
        // The list has no tier field, only descriptions such as "Fast and affordable model for easier tasks". Settings can override the match.
        string? Match(params string[] words) => models.FirstOrDefault(m => words.Any(w => m.Description.Contains(w, StringComparison.OrdinalIgnoreCase))
            && !m.Description.StartsWith("Previous") && !m.Description.StartsWith("Legacy"))?.Id;
        var tiers = new Dictionary<string, string>();
        if (Match("affordable", "easier tasks", "simpler tasks") is { } light) tiers["light"] = light;
        if (Match("go-to", "everyday work") is { } standard) tiers["standard"] = standard;
        if (all.FirstOrDefault(m => m.Bool("isDefault")).Str("model") is { } strong) tiers["strong"] = strong;
        return new(models, tiers);
    }

    static JsonArray Input(string text, string? files) => new([new JsonObject { ["type"] = "text", ["text"] = text, ["text_elements"] = new JsonArray() },
        .. Attachments.Pictures(files, text).Select(p => new JsonObject { ["type"] = "localImage", ["path"] = p })]);

    public async Task<AgentResult> RunAsync(AgentRequest r, CancellationToken ct)
    {
        if (r.Account.Home is { } home) OwnFiles.Bring(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"), home, "AGENTS.md", "skills", "prompts");
        await using var c = await ConnectAsync(r.Account, r.Settings, r.Cwd, ct);
        var write = r.Access == Access.Write;
        var thread = new JsonObject
        {
            ["cwd"] = r.Cwd, ["sandbox"] = write ? "workspace-write" : "read-only", ["approvalPolicy"] = write && r.Permit != null ? "on-request" : "never",
        };
        if (!string.IsNullOrWhiteSpace(r.Model)) thread["model"] = r.Model;
        // The user's servers reach the agent through the app, which asks before changes. The CLI's own copies would bypass that.
        var config = new JsonObject { ["features.plugins"] = false, ["features.apps"] = false, ["features.multi_agent"] = r.Helpers, ["web_search"] = "live" };
        if (r.Tools is { } tools)
            config["mcp_servers.team"] = new JsonObject
            {
                ["url"] = tools.Url, ["http_headers"] = new JsonObject { ["Authorization"] = "Bearer " + tools.Token },
                ["tool_timeout_sec"] = 86400, ["startup_timeout_sec"] = 60, ["default_tools_approval_mode"] = "approve",
            };
        thread["config"] = config;
        if (r.ResumeId != null) thread["threadId"] = r.ResumeId;

        string? session = r.ResumeId;
        TokenUsage? usage = null;
        try
        {
            var own = (await c.CallAsync("config/read", new { includeLayers = false, cwd = r.Cwd })).Obj("config")?.Obj("mcp_servers");
            foreach (var s in own is { ValueKind: JsonValueKind.Object } o ? o.EnumerateObject().Select(x => x.Name).ToList() : [])
                config[$"mcp_servers.{(s.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-') ? s : JsonSerializer.Serialize(s))}.enabled"] = false;
            var started = await c.CallAsync(r.ResumeId != null ? "thread/resume" : "thread/start", thread);
            session = started.Obj("thread")?.Str("id") ?? session;
            if (started.Str("model") is { } model) r.OnActivity?.Invoke(new("model", model));
            if (r.Effort is null && started.Str("reasoningEffort") is { } level) r.OnActivity?.Invoke(new("effort", level));
            var turn = new JsonObject
            {
                ["threadId"] = session,
                ["input"] = Input(r.Prompt, r.Files),
                ["outputSchema"] = JsonNode.Parse(r.Schema),
                ["sandboxPolicy"] = write
                    ? new JsonObject { ["type"] = "workspaceWrite", ["writableRoots"] = new JsonArray(), ["networkAccess"] = true,
                        ["excludeTmpdirEnvVar"] = false, ["excludeSlashTmp"] = false }
                    : new JsonObject { ["type"] = "readOnly", ["networkAccess"] = false },
            };
            if (r.Effort != null) turn["effort"] = r.Effort;
            if (r.Settings.Fast) turn["serviceTier"] = "priority"; // Listed as "Fast" by model/list.
            var text = "";
            var done = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            // The files of an edit are named when it begins; the question about it carries only its id.
            var edits = new System.Collections.Concurrent.ConcurrentDictionary<string, List<string>>();
            if (write && r.Permit is { } permit) c.OnApproval = async (method, p) => method switch
            {
                "item/commandExecution/requestApproval" => await permit(new(ShortCommand(p.Str("command")), [p.Str("cwd")], p.Str("cwd"), p.Str("reason"))),
                "item/fileChange/requestApproval" => await permit(new(null, [p.Str("grantRoot"), .. edits.GetValueOrDefault(p.Str("itemId") ?? "") ?? []], r.Cwd, p.Str("reason"))),
                _ => false,
            };
            var steps = new OpenSteps(r.OnActivity);
            // Helpers of the agent are threads of their own that report through the same pipe.
            var helpers = new Dictionary<string, OpenSteps>();
            OpenSteps Helper(string id, string title = "", string prompt = "", string? uses = null)
            {
                if (!helpers.TryGetValue(id, out var open))
                {
                    helpers[id] = open = new(x => r.OnActivity?.Invoke(x with { Helper = id }));
                    r.OnActivity?.Invoke(new("helper", title, On: prompt, Helper: id));
                }
                else if (title != "") r.OnActivity?.Invoke(new("helper", title, On: prompt, Helper: id));
                if (uses != null) r.OnActivity?.Invoke(new("model", uses, Helper: id));
                return open;
            }
            void End(string id) { if (helpers.Remove(id)) r.OnActivity?.Invoke(new("helper-end", "", Helper: id)); }
            void Item(bool begins, JsonElement i, string? helper)
            {
                void Report(Activity x) => r.OnActivity?.Invoke(x with { Helper = helper });
                var open = helper is null ? steps : Helper(helper);
                var id = i.Str("id") ?? "";
                void Step(string act, string on, string? log)
                {
                    open.Start(id, act, on);
                    Report(new(log is null ? "now" : "tool", log ?? "", Act: act, On: on));
                }
                switch (i.Str("type"))
                {
                    case "reasoning" when begins: Report(new("now", "", Act: "think")); break;
                    case "contextCompaction" when begins: Step("compact", "", null); break;
                    case "contextCompaction": open.End(id); break;
                    case "commandExecution" when begins:
                        var command = ShortCommand(i.Str("command"));
                        var (act, on) = Purpose(i, command);
                        Step(act, on, I18n.T("Komut:") + " " + command);
                        break;
                    case "commandExecution":
                        Report(new("output", I18n.T("{0}\n[çıkış kodu {1}]", i.Str("aggregatedOutput"), i.Num("exitCode")).Trim()));
                        open.End(id);
                        break;
                    case "imageGeneration" when begins: Step("image", "", I18n.T("Resim üretiyor")); break;
                    case "webSearch" when begins: Step("web", i.Str("query") ?? "", null); break;
                    case "webSearch":
                        Report(new("tool", I18n.T("Webde aradı:") + " " + i.Str("query"), Act: i.Obj("action")?.Str("type") == "openPage" ? "page" : "web", On: i.Obj("action")?.Str("url") ?? i.Str("query") ?? ""));
                        open.End(id);
                        break;
                    case "imageGeneration" when !begins:
                        if (i.Str("savedPath") is { Length: > 0 } made) Report(new("image", "", Path: made));
                        open.End(id);
                        break;
                    case "mcpToolCall" when !begins: open.End(id); break;
                    case "fileChange" when i.Obj("changes") is { ValueKind: JsonValueKind.Array } ch:
                        var paths = ch.EnumerateArray().Select(f => f.Str("path")).OfType<string>().ToList();
                        edits[id] = paths;
                        if (begins) { Step("edit", string.Join(", ", paths.Select(Path.GetFileName)), null); break; }
                        foreach (var path in paths) Report(new("edit", I18n.T("Düzenledi:") + " " + Path.GetFileName(path), path, "edit", Path.GetFileName(path)));
                        open.End(id);
                        break;
                    case "agentMessage" when !begins:
                        var said = Said(i);
                        if (said.Kind == "final" && helper is null) text = said.Text; else Report(said with { Kind = helper is null ? said.Kind : "text" });
                        break;
                    case "imageView" when begins: Step("read", Path.GetFileName(i.Str("path") ?? ""), null); break;
                    case "imageView": open.End(id); break;
                    case "sleep" when begins: Step("sleep", I18n.T("en geç {0}", DateTime.Now.AddMilliseconds(i.Num("durationMs") ?? 0).ToString("t", I18n.Culture)), null); break;
                    case "sleep": open.End(id); break;
                    case "subAgentActivity" when i.Str("agentThreadId") is { } thread && i.Str("kind") is { } kind:
                        if (kind is "completed" or "interrupted") End(thread);
                        else if (kind == "started") Helper(thread, (i.Str("agentPath") ?? "").Split('/')[^1].Replace('_', ' '), uses: i.Str("model"));
                        break;
                    case "collabAgentToolCall":
                        var ids = i.Strings("receiverThreadIds").ToList();
                        if (!begins && i.Str("tool") == "spawnAgent") foreach (var x in ids) Helper(x, ActivityFeed.Trim(i.Str("prompt"), 70), i.Str("prompt") ?? "", i.Str("model"));
                        if (begins && i.Str("tool") == "wait") Step("team", "", null); else if (!begins) open.End(id);
                        if (i.Obj("agentsStates") is { ValueKind: JsonValueKind.Object } states)
                            foreach (var x in states.EnumerateObject().Where(x => x.Value.Str("status") is "completed" or "errored" or "shutdown" or "interrupted")) End(x.Name);
                        break;
                }
            }
            c.OnNotification = (method, p) =>
            {
                var helper = p.Str("threadId") is { } t && t != session ? t : null;
                switch (method)
                {
                    case "item/started" when p.Obj("item") is { } i: Item(true, i, helper); break;
                    case "item/completed" when p.Obj("item") is { } i: Item(false, i, helper); break;
                    // "last" covers one model request; "total" would also count earlier turns of a resumed thread.
                    case "thread/tokenUsage/updated" when p.Obj("tokenUsage")?.Obj("last") is { } u:
                        usage += new TokenUsage((long)(u.Num("inputTokens") ?? 0), (long)(u.Num("cachedInputTokens") ?? 0), (long)(u.Num("outputTokens") ?? 0));
                        break;
                    case "account/rateLimits/updated" when p.Obj("rateLimits") is { } rl && ParseLimits(rl) is { } q: r.OnQuota?.Invoke(q); break;
                    // Without a connection the CLI can go on trying for hours, and says so only here.
                    case "error" when p.Bool("willRetry"): r.OnActivity?.Invoke(new("now", "", Act: "retry", Helper: helper)); break;
                    case "model/rerouted" when p.Str("toModel") is { } other: r.OnActivity?.Invoke(new("model", other, Helper: helper)); break;
                    case "turn/plan/updated": r.OnActivity?.Invoke(new("steps", "", Helper: helper) { Steps = Tools.TeamTools.StepList(p, "plan", "step") }); break;
                    case "turn/completed" when helper != null: End(helper); break;
                    case "turn/completed" when p.Obj("turn") is { } tn: done.TrySetResult(tn.Clone()); break;
                }
            };
            c.OnClosed = m => done.TrySetException(new IOException(m));
            var turnId = (await c.CallAsync("turn/start", turn)).Obj("turn")?.Str("id");
            r.Steering?.Open(async message =>
            {
                if (done.Task.IsCompleted) return false;
                try
                {
                    await c.CallAsync("turn/steer", new { threadId = session, expectedTurnId = turnId, input = Input(message, r.Files) });
                    return true;
                }
                catch (Exception e) when (e is RpcException or IOException or OperationCanceledException) { return false; }
            });
            var end = await done.Task;
            ct.ThrowIfCancellationRequested();
            if (end.Str("status") == "completed") return AgentResult.FromText(text, session) with { Usage = usage };
            var error = end.Obj("error") ?? default;
            var msg = error.Str("message") ?? I18n.T("ChatGPT görevi tamamlayamadı.");
            return error.Str("codexErrorInfo") switch
            {
                "usageLimitExceeded" => new(Failure.Quota, msg, null, session) { Usage = usage },
                "unauthorized" => new(Failure.Auth, msg, null, session),
                _ => new(Unreachable(error) ? Failure.Offline : Failure.Other, msg, null, session) { Usage = usage },
            };
        }
        catch (Exception e) when (e is IOException or RpcException)
        {
            ct.ThrowIfCancellationRequested();
            return new(Failure.Other, e.Message, null, session);
        }
    }

    /// <summary>The MCP servers set up in this Codex home, as the CLI's own JSON.</summary>
    public async Task<string> ListServersAsync(Account a, Settings s, CancellationToken ct)
    {
        var (code, output, error) = await Processes.CaptureAsync(Processes.Info(this.Require(s), ["mcp", "list", "--json"], scratchDir, Env(a)), null, TimeSpan.FromSeconds(30), ct);
        return code == 0 && output.TrimStart().StartsWith('[') ? output : throw new IOException(I18n.T("ChatGPT bağlantı listesi okunamadı.") + " " + ActivityFeed.Trim(error, 200));
    }

    /// <summary>The turn ended because of the connection or the provider's servers, not because of the work.</summary>
    public static bool Unreachable(JsonElement error) => error.Str("codexErrorInfo") is "serverOverloaded" or "internalServerError"
        || error.Obj("codexErrorInfo") is { ValueKind: JsonValueKind.Object } o && o.EnumerateObject().Any(x => x.Name is "httpConnectionFailed" or "responseStreamConnectionFailed" or "responseStreamDisconnected" or "responseTooManyFailedAttempts");

    /// <summary>What a message of the agent is: its reply ("final"), a remark while it works ("text"), or something it tells ("message") or asks ("ask") the user before it goes on.
    /// The last one also has the phase of a final answer, and the turn does not end with it.</summary>
    public static Activity Said(JsonElement item)
    {
        var text = item.Str("text") ?? "";
        if (item.Str("delivery") != "async") return new(item.Str("phase") == "commentary" ? "text" : "final", text);
        var questions = (item.Obj("questions") is { ValueKind: JsonValueKind.Array } q ? q.EnumerateArray().ToList() : []).Where(x => !string.IsNullOrWhiteSpace(x.Str("title")))
            .Select(x => new Asked(x.Str("title")!.Trim(), x.Strings("options").Where(o => o.Trim() != "").Distinct().Select(o => new Option(o.Trim(), "")).ToList() is { Count: > 1 } o ? o : null, false)).ToList();
        return questions.Count > 0 ? new("ask", text) { Questions = questions } : new("message", text);
    }

    /// <summary>Most commands only look at files. The CLI says so, and that tells the user more than the command itself.</summary>
    static (string Act, string On) Purpose(JsonElement item, string command)
    {
        var actions = item.Obj("commandActions") is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().ToList() : [];
        if (actions.Count == 0 || actions.Any(x => x.Str("type") is not ("read" or "search" or "listFiles"))) return ("run", command);
        var reads = actions.Where(x => x.Str("type") == "read").Select(x => x.Str("name")).OfType<string>().Distinct().ToList();
        return reads.Count > 0 ? ("read", string.Join(", ", reads)) : ("find", actions.Select(x => x.Str("query") ?? x.Str("path")).OfType<string>().FirstOrDefault() ?? "");
    }

    static string ShortCommand(string? command)
    {
        var s = command ?? "";
        var i = s.IndexOf("-Command ", StringComparison.Ordinal);
        return i >= 0 ? s[(i + 9)..].Trim('\'', '"') : s;
    }

    async Task<Rpc> ConnectAsync(Account a, Settings s, string cwd, CancellationToken ct)
    {
        var c = new Rpc(Processes.Start(Processes.Info(this.Require(s), ["app-server"], cwd, Env(a))), ct);
        try
        {
            await c.CallAsync("initialize", new { clientInfo = new { name = "multi_agent_orchestrator", title = "Multi-Agent Orchestrator", version = "0.1.0" } });
            c.Notify("initialized");
            return c;
        }
        catch { await c.DisposeAsync(); throw; }
    }

    sealed class RpcException(string m) : Exception(m);

    sealed class Rpc : IAsyncDisposable
    {
        readonly Process _p;
        readonly CancellationToken _ct;
        readonly CancellationTokenRegistration _reg;
        readonly Dictionary<int, TaskCompletionSource<JsonElement>> _calls = [];
        readonly object _gate = new();
        readonly Task _reader, _errors;
        string _lastError = "";
        int _next;
        bool _closed;
        public Action<string, JsonElement>? OnNotification;
        public Action<string>? OnClosed;
        public Func<string, JsonElement, Task<bool>>? OnApproval;

        public Rpc(Process p, CancellationToken ct)
        {
            _p = p; _ct = ct;
            _reg = ct.Register(() => Processes.Kill(p));
            _errors = Task.Run(async () => { while (await p.StandardError.ReadLineAsync() is { } l) if (l.Trim().Length > 0) _lastError = l; });
            _reader = Task.Run(ReadAsync);
        }

        async Task ReadAsync()
        {
            while (await _p.StandardOutput.ReadLineAsync() is { } line)
            {
                JsonElement e;
                try { using var d = JsonDocument.Parse(line); e = d.RootElement.Clone(); } catch (JsonException) { continue; }
                var method = e.Str("method");
                if (method != null && e.TryGetProperty("id", out var reqId))
                {
                    // Other questions have no place in the app and are refused.
                    if (method.EndsWith("/requestApproval") && method != "item/permissions/requestApproval") _ = AnswerAsync(reqId, method, e.Obj("params") ?? default);
                    else Send(new { id = reqId, error = new { code = -32601, message = "Not supported by this client" } });
                }
                else if (method != null) OnNotification?.Invoke(method, e.TryGetProperty("params", out var p) ? p : default);
                else if (e.Num("id") is { } id)
                {
                    TaskCompletionSource<JsonElement>? tcs;
                    lock (_gate) _calls.Remove((int)id, out tcs);
                    if (e.Obj("error") is { } err) tcs?.TrySetException(new RpcException(err.Str("message") ?? I18n.T("ChatGPT hatası")));
                    else tcs?.TrySetResult(e.TryGetProperty("result", out var res) ? res : default);
                }
            }
            await _errors;
            var why = I18n.T("ChatGPT bağlantısı kapandı.") + " " + ActivityFeed.Trim(_lastError, 300);
            List<TaskCompletionSource<JsonElement>> open;
            lock (_gate) { _closed = true; open = [.. _calls.Values]; _calls.Clear(); }
            foreach (var t in open) t.TrySetException(new IOException(why));
            OnClosed?.Invoke(why);
        }

        // The answer can take the user hours, while the reader has to go on.
        async Task AnswerAsync(JsonElement id, string method, JsonElement p)
        {
            var yes = false;
            try { yes = OnApproval != null && await OnApproval(method, p); } catch (Exception e) when (e is not OutOfMemoryException) { }
            Send(new { id, result = new { decision = yes ? "accept" : "decline" } });
        }

        void Send(object o)
        {
            lock (_gate) { try { _p.StandardInput.WriteLine(Json.Write(o)); _p.StandardInput.Flush(); } catch (Exception e) when (e is IOException or ObjectDisposedException) { } }
        }
        public void Notify(string method) => Send(new { method, @params = new { } });

        public async Task<JsonElement> CallAsync(string method, object? args)
        {
            var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            int id;
            lock (_gate)
            {
                if (_closed) throw new IOException(I18n.T("ChatGPT bağlantısı kapalı.") + " " + _lastError);
                _calls[id = ++_next] = tcs;
            }
            Send(new { id, method, @params = args });
            try { return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(60)); }
            catch (Exception) when (_ct.IsCancellationRequested) { throw new OperationCanceledException(_ct); }
            catch (TimeoutException) { throw new IOException(I18n.T("ChatGPT yanıt vermedi:") + " " + method); }
        }

        public async ValueTask DisposeAsync()
        {
            OnClosed = null;
            Processes.Kill(_p);
            await _reader;
            _reg.Dispose();
            _p.Dispose();
        }
    }
}
