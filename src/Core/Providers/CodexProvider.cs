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

    public string? FindExecutable(Settings s)
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        // The install script puts its folder on PATH, but an app that is already open does not see the change.
        var installed = Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe");
        // The Codex desktop app keeps its CLI in a folder named after the build, so take the newest.
        var bin = Path.Combine(local, "OpenAI", "Codex", "bin");
        var bundled = Directory.Exists(bin)
            ? new DirectoryInfo(bin).EnumerateDirectories().Select(d => new FileInfo(Path.Combine(d.FullName, "codex.exe")))
                .Where(f => f.Exists).OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName : null;
        return Cli.Find(s, Id, "codex.exe", installed, Path.Combine(bin, "codex.exe"), bundled);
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
                list.Add(new(key, label, used, w.Num("resetsAt") is { } r ? DateTimeOffset.FromUnixTimeSeconds((long)r) : null));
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
            m.Obj("supportedReasoningEfforts")?.EnumerateArray().Select(e => e.Str("reasoningEffort")!).ToList() ?? [])).ToList();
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
        var config = new JsonObject { ["features.plugins"] = false, ["features.apps"] = false, ["web_search"] = "live" };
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
            var turn = new JsonObject
            {
                ["threadId"] = session,
                ["input"] = Input(r.Prompt, r.Files),
                ["outputSchema"] = JsonNode.Parse(r.Schema),
                ["sandboxPolicy"] = write
                    ? new JsonObject { ["type"] = "workspaceWrite", ["writableRoots"] = new JsonArray(), ["networkAccess"] = r.Settings.CodexNetwork,
                        ["excludeTmpdirEnvVar"] = false, ["excludeSlashTmp"] = false }
                    : new JsonObject { ["type"] = "readOnly", ["networkAccess"] = false },
            };
            if (r.Effort != null) turn["effort"] = r.Effort;
            if (r.Settings.Fast) turn["serviceTier"] = "priority"; // Listed as "Fast" by model/list.
            var text = "";
            var done = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (write && r.Permit is { } permit) c.OnApproval = async (method, p) => method switch
            {
                "item/commandExecution/requestApproval" => await permit(I18n.T("Komut"), string.Join("\n\n", new[] { ShortCommand(p.Str("command")), p.Obj("networkApprovalContext")?.Str("host"), p.Str("reason") }.Where(x => !string.IsNullOrWhiteSpace(x))), ct),
                "item/fileChange/requestApproval" => await permit(I18n.T("Dosya değişikliği"), string.Join("\n\n", new[] { p.Str("grantRoot"), p.Str("reason") }.Where(x => !string.IsNullOrWhiteSpace(x))), ct),
                _ => false,
            };
            c.OnNotification = (method, p) =>
            {
                // Sub-threads would report through the same pipe.
                if (p.Str("threadId") is { } t && t != session) return;
                switch (method)
                {
                    case "item/started" when p.Obj("item") is { } i && i.Str("type") == "commandExecution":
                        r.OnActivity?.Invoke(new("tool", "Komut: " + ShortCommand(i.Str("command"))));
                        break;
                    case "item/started" when p.Obj("item") is { } i && i.Str("type") == "imageGeneration": r.OnActivity?.Invoke(new("tool", I18n.T("Resim üretiyor"))); break;
                    // "last" covers one model request; "total" would also count earlier turns of a resumed thread.
                    case "thread/tokenUsage/updated" when p.Obj("tokenUsage")?.Obj("last") is { } u:
                        usage += new TokenUsage((long)(u.Num("inputTokens") ?? 0), (long)(u.Num("cachedInputTokens") ?? 0), (long)(u.Num("outputTokens") ?? 0));
                        break;
                    case "item/completed" when p.Obj("item") is { } i:
                        if (i.Str("type") == "commandExecution")
                            r.OnActivity?.Invoke(new("output", I18n.T("{0}\n[çıkış kodu {1}]", i.Str("aggregatedOutput"), i.Num("exitCode")).Trim()));
                        if (i.Str("type") == "webSearch") r.OnActivity?.Invoke(new("tool", I18n.T("Webde aradı:") + " " + i.Str("query")));
                        if (i.Str("type") == "agentMessage")
                        {
                            var final = i.Str("phase") != "commentary";
                            if (final) text = i.Str("text") ?? ""; else r.OnActivity?.Invoke(new("text", i.Str("text") ?? ""));
                        }
                        else if (i.Str("type") == "fileChange" && i.Obj("changes") is { ValueKind: JsonValueKind.Array } ch)
                            foreach (var f in ch.EnumerateArray())
                                if (f.Str("path") is { } path) r.OnActivity?.Invoke(new("edit", I18n.T("Düzenledi:") + " " + Path.GetFileName(path), path));
                        break;
                    case "account/rateLimits/updated" when p.Obj("rateLimits") is { } rl && ParseLimits(rl) is { } q: r.OnQuota?.Invoke(q); break;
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
                _ => new(Failure.Other, msg, null, session) { Usage = usage },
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
