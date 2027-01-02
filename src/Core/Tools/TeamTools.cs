using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orchestrator.Core.Tools;

/// <summary>A step that a CLI wants to take outside its own limits.</summary>
public record StepRequest(string? Command, IReadOnlyList<string?> Paths, string? Cwd, string? Why);

/// <summary>Where a CLI finds the tools of one agent.</summary>
public record ToolAccess(string Url, string Token);

/// <summary>What one agent may do, and how it reaches the user.</summary>
public sealed class ToolSession
{
    public required Project Project { get; init; }
    /// <summary>Shows a text with buttons in the chat and returns the id of the one pressed.</summary>
    public required Func<string, IReadOnlyList<Choice>, Task<string>> Ask { get; init; }
    public required Action<string, string> Log { get; init; }
    /// <summary>Like Ask, for a question that waits as long as the user needs. Ask gives up after a while and answers "no".</summary>
    public Func<string, IReadOnlyList<Choice>, Task<string>>? AskLong { get; init; }
    /// <summary>Like Ask, but the second task can answer too, for example when the user has done what was asked for.</summary>
    public Func<string, IReadOnlyList<Choice>, Task<string>, Task<string>>? AskUntil { get; init; }
    /// <summary>Notes a step that was left out, for the report at the end.</summary>
    public Action<string>? Skipped { get; init; }
    /// <summary>The places outside the project that may be used. Shared by the agents of a run.</summary>
    public required Folders Folders { get; init; }
    /// <summary>Connections and new servers the user allowed for the whole run. Shared by its agents.</summary>
    public required ConcurrentDictionary<string, byte> Allowed { get; init; }
    public required Action<ProjectView> Pin { get; init; }
    /// <summary>Changes the notes of the project that later chats start with. Null where there is nothing to remember.</summary>
    public Action<Func<List<MemoryNote>, List<MemoryNote>>>? Remember { get; init; }
    /// <summary>Takes the step list of the agent's task. Null for an agent that has no task.</summary>
    public Action<List<TaskStep>>? Steps { get; init; }
    /// <summary>What the team is doing, or what is known of one task. Null where there is no plan.</summary>
    public Func<string, string>? Team { get; init; }
    /// <summary>Gives the agent of another task a message. Returns what became of it.</summary>
    public Func<string, string, Task<string>>? Tell { get; init; }
    /// <summary>The provider of the agent.</summary>
    public string By { get; init; } = "";
    /// <summary>False for a reviewer, which checks the work and adds nothing.</summary>
    public bool CanAdd { get; init; } = true;
    /// <summary>False when the user does not want agents to use programs on the screen.</summary>
    public bool Desktop { get; init; } = true;
    /// <summary>True while agents discuss, plan or answer: they look but change nothing.</summary>
    public bool ReadOnly { get; init; }
    /// <summary>True for work that started by itself. Nobody is there to allow a folder outside the project, so it is refused.</summary>
    public bool Unattended { get; init; }
    /// <summary>The files the user added to the chat.</summary>
    public string? Files { get; init; }
    public CancellationToken Ct { get; init; }

    internal readonly SemaphoreSlim Turn = new(1);
    internal BrowserTab? Tab;
    internal readonly Dictionary<long, DesktopView> Seen = [];
    internal readonly List<(int Pid, long Started)> Started = [];
    internal readonly ConcurrentDictionary<string, bool> Terminals = [];
    internal Dictionary<string, Connections.Offered> Offered = [];
}

/// <summary>The MCP server that this app offers to its own agents: the browser, the user's connections and a few project tools.
/// Both CLIs reach it over HTTP on this PC with a key that is valid for one agent and one run.</summary>
public sealed class TeamTools(Connections connections, WebBrowser browser, IDesktop? desktop = null, Terminals? terminals = null)
{
    readonly AppTools? _apps = desktop is null ? null : new(desktop);
    readonly ConcurrentDictionary<string, ToolSession> _sessions = new();
    /// <summary>The address of the server. Null while it is not running; then agents work without these tools.</summary>
    public string? Url { get; set; }

    public ToolAccess? Open(ToolSession s)
    {
        if (Url is null) return null;
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        _sessions[token] = s;
        return new(Url, token);
    }
    public void Close(ToolAccess? a) { if (a != null && _sessions.TryRemove(a.Token, out var s)) { _apps?.Close(s); CloseTerminals(s); } }
    public ToolSession? Find(string? token) => token != null && _sessions.TryGetValue(token, out var s) ? s : null;

    const string Effect = """{"type":"string","enum":["none","sends","deletes","pays","changes"],"description":"What this step does to anything outside the page. Be honest: 'none' only for looking around, filling in or navigating."}""";
    static string Schema(string props, params string[] required) => $$"""{"type":"object","properties":{{{props}}},"required":[{{string.Join(',', required.Select(r => $"\"{r}\""))}}],"additionalProperties":false}""";

    static readonly (string Name, string Description, string Schema, bool Add)[] Own =
    [
        ("browser_open", "Opens a web address in your own tab of a real browser that the user can see, in the side panel of this app, and returns the page: its text and its elements with numbers. The user's sign-ins from earlier runs are kept in this browser.",
            Schema("""  "url":{"type":"string"}  """, "url"), false),
        ("browser_read", "Returns the current page again: address, text, and the elements with numbers. Numbers are valid until the next reading.", Schema(""), false),
        ("browser_click", "Clicks an element by its number and returns the page after it. The user is asked first only when the click pays, deletes, or sends or publishes something.",
            Schema($""" "element":{Element},"effect":{Effect} """, "element", "effect"), false),
        ("browser_fill", "Replaces the text of a field, or chooses the option with this text in a list. Never sends anything by itself. Passwords, codes and card details can only be filled in by the user.",
            Schema($""" "element":{Element},"text":{Text} """, "element", "text"), false),
        ("browser_key", "Presses Enter, Tab, Escape, Backspace, an arrow, PageUp, PageDown, Home or End.", Schema($""" "key":{Text},"effect":{Effect} """, "key", "effect"), false),
        ("browser_back", "Goes back one page.", Schema(""), false),
        ("browser_screenshot", "Takes a picture of the visible part of the page. Use it only when the text does not tell enough.", Schema(""), false),
        ("browser_ask_user", "Brings the browser window to the user and waits until they have done something there that only they can do, such as signing in, a captcha or a payment. Say exactly what is needed, in the user's language.",
            Schema($""" "what":{Text} """, "what"), false),
        ("connection_add", "Connects an MCP server that you wrote and tested, so that every later task can use its tools. Put the server and all it needs into a folder of its own in the project; it is copied from there. It must speak MCP over stdio. Set the readOnlyHint annotation on tools that change nothing. The user is asked for permission. After it is connected, call its tools with connection_call.",
            Schema($""" "name":{Text},"description":{Text},"folder":{Text},"command":{Text},"args":{Texts} """, "name", "description", "folder", "command", "args"), true),
        ("connection_call", "Calls a tool of a connection that was added after you started.", Schema($$""" "tool":{{Text}},"arguments":{"type":"object"} """, "tool", "arguments"), true),
        ("terminal_run", "Opens a terminal in the user's side panel and runs a PowerShell command in it, outside your sandbox. Returns what it shows when the command has ended, asks something, or after \"wait\" seconds (at most 120). Use it when the user has to see or type something, such as a password, a sign-in or a confirmation, or should have the program running in front of them. For everything else use your own shell. With \"keep\" a command that still runs goes on after your task, such as a server the user wants to use.",
            Schema($""" "command":{Text},"title":{Text},"wait":{Whole},"keep":{Flag} """, "command", "title", "wait", "keep"), true),
        ("terminal_read", "Returns the last output of a terminal you opened. Waits up to \"wait\" seconds for the command to end or to ask something.", Schema($""" "terminal":{Text},"wait":{Whole} """, "terminal", "wait"), true),
        ("terminal_type", "Types a line into a terminal you opened and presses Enter; an empty line is just Enter. Never passwords or codes: only the user types those.", Schema($""" "terminal":{Text},"text":{Text} """, "terminal", "text"), true),
        ("terminal_ask_user", "Shows a terminal you opened to the user and waits until they have typed what only they can, such as a password. You do not see what they type unless the program shows it. Say exactly what is needed, in the user's language.",
            Schema($""" "terminal":{Text},"what":{Text} """, "terminal", "what"), true),
        ("terminal_close", "Closes a terminal you opened and stops what runs in it.", Schema($""" "terminal":{Text} """, "terminal"), true),
        ("view_pin", "Shows a file of the project, such as a dashboard, a checklist or a report you made, in the user's side panel. HTML must be a single self-contained file, because it is shown without network access. Also: md, txt, csv, png, jpg, svg, webp.",
            Schema($""" "path":{Text},"title":{Text} """, "path", "title"), true),
    ];
    static readonly (string Name, string Description, string Schema) FolderAsk =
        ("folder_ask", "Asks the user whether you may write to a folder outside the project that the user did not name. Call it before you create, change or delete anything there, and go on only when the answer is yes. Reading there needs no question, except on a network share.",
            Schema($""" "path":{Text},"why":{Text} """, "path", "why"));
    static readonly (string Name, string Description, string Schema)[] MemoryTools =
    [
        ("memory_save", "Adds a note to the memory of this project, which every agent of either provider gets at the start of later chats, and which the user can read and change. With the id of a note in \"replaces\", takes its place; otherwise leave that empty. One fact per note, at most 600 characters, in the user's language. No passwords or keys.",
            Schema($""" "text":{Text},"replaces":{Text} """, "text", "replaces")),
        ("memory_remove", "Removes a note from the project's memory because it is wrong or no longer holds.", Schema($""" "id":{Text} """, "id")),
    ];
    static readonly (string Name, string Description, string Schema)
        TeamStatus = ("team_status", "Shows the tasks of the team's plan as they are now: who works on what, since when, the last steps of the running agents, and results. With a \"task\" (its number or id), shows everything about that one: instructions, complete result and latest steps. Leave \"task\" empty for the whole team.", Schema($""" "task":{Text} """, "task")),
        TeamMessage = ("team_message", "Gives a message to the agent of another task. A running agent gets it at its next step, one that has not started reads it when it starts. The user sees the message in the chat, so write it in the user's language. Use it only for what the other agent has to know.", Schema($""" "task":{Text},"message":{Text} """, "task", "message"));
    static readonly (string Name, string Description, string Schema) TaskSteps =
        ("task_steps", "Shows the user what your task consists of and where you are. Send the whole list every time, each step with \"status\" todo, doing or done. Steps are short sentences in the user's language that say what is being done, such as what is trained or tested and on what. Send the list before you start, then whenever a step begins or ends, and before a command that takes long say in the step what it does and about how long.",
            """{"type":"object","properties":{"steps":{"type":"array","items":{"type":"object","properties":{"text":{"type":"string"},"status":{"type":"string","enum":["todo","doing","done"]}},"required":["text","status"],"additionalProperties":false}}},"required":["steps"],"additionalProperties":false}""");
    /// <summary>The list as it is kept and shown: at most 30 short steps.</summary>
    public static List<TaskStep> StepList(JsonElement a, string list = "steps", string text = "text") => a.Obj(list) is { ValueKind: JsonValueKind.Array } all
        ? [.. all.EnumerateArray().Where(x => x.Str(text) is { Length: > 0 }).Take(30).Select(x => new TaskStep(ActivityFeed.Trim(x.Str(text), 160), x.Str("status") switch { "done" or "completed" => "done", "doing" or "inProgress" or "in_progress" => "doing", _ => "todo" }))] : [];
    public const int MaxNotes = 80, MaxNote = 600;
    static JsonObject Remember(ToolSession s, string name, JsonElement a)
    {
        var remember = s.Remember ?? throw new McpException("This tool is not available to you.");
        var problem = "";
        var text = name == "memory_save" ? Arg(a, "text").Trim() : "";
        var id = (name == "memory_save" ? a.Str("replaces") : Arg(a, "id"))?.Trim('[', ']', ' ') ?? "";
        if (text.Length > MaxNote) throw new McpException($"A note can have at most {MaxNote} characters.");
        remember(all =>
        {
            var at = all.FindIndex(n => n.Id == id);
            if (id != "" && at < 0) { problem = "There is no note with this id."; return all; }
            if (name == "memory_remove") return [.. all.Where(n => n.Id != id)];
            if (all.Any(n => n.Text.Equals(text, StringComparison.OrdinalIgnoreCase))) return all;
            var note = new MemoryNote { Text = text, By = s.By };
            if (at >= 0) { note.Id = id; return [.. all.Select(n => n.Id == id ? note : n)]; }
            if (all.Count >= MaxNotes) { problem = "The memory is full. Replace or remove notes that matter less."; return all; }
            return [.. all, note];
        });
        if (problem != "") throw new McpException(problem);
        s.Log("tool", text == "" ? I18n.T("Hafızadan bir notu sildi.") : I18n.T("Hafızaya not aldı:") + " " + text);
        return Content(text == "" ? "Removed." : "Noted.");
    }
    const string Whole = """{"type":"integer"}""", Flag = """{"type":"boolean"}""";
    const string Text = """{"type":"string"}""", Texts = """{"type":"array","items":{"type":"string"}}""", Element = """{"type":"integer","description":"Number from the last reading"}""";

    static JsonObject Content(string text, bool error = false) =>
        new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = error };

    /// <summary>Handles one JSON-RPC message. Null means that no answer is due.</summary>
    public async Task<JsonObject?> HandleAsync(ToolSession s, JsonElement m, CancellationToken ct)
    {
        if (!m.TryGetProperty("id", out var id)) return null;
        JsonObject Reply(JsonNode result) => new() { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(id.GetRawText()), ["result"] = result };
        var p = m.Obj("params") ?? default;
        switch (m.Str("method"))
        {
            case "initialize":
                var asked = p.Str("protocolVersion");
                return Reply(new JsonObject
                {
                    ["protocolVersion"] = asked is "2025-03-26" or "2025-06-18" or "2025-11-25" ? asked : "2025-06-18",
                    ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
                    ["serverInfo"] = new JsonObject { ["name"] = "team", ["version"] = "1.0" },
                });
            case "ping": return Reply(new JsonObject());
            case "tools/list": return Reply(new JsonObject { ["tools"] = await ListAsync(s, ct) });
            case "tools/call":
                using (var both = CancellationTokenSource.CreateLinkedTokenSource(ct, s.Ct))
                {
                    try { return Reply(await CallAsync(s, p.Str("name") ?? "", p.Obj("arguments") ?? default, both.Token)); }
                    catch (McpException e) { s.Log("output", e.Message); return Reply(Content(e.Message, true)); }
                }
            default: return new() { ["jsonrpc"] = "2.0", ["id"] = JsonNode.Parse(id.GetRawText()), ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" } };
        }
    }

    async Task<JsonArray> ListAsync(ToolSession s, CancellationToken ct)
    {
        var offered = await connections.ToolsAsync(ct);
        s.Offered = offered.ToDictionary(o => o.Name);
        // Permission is this server's job, so the CLIs are told that nothing here needs a second question.
        static JsonObject Tool(string name, string text, JsonNode schema) => new()
        {
            ["name"] = name, ["description"] = text, ["inputSchema"] = schema,
            ["annotations"] = new JsonObject { ["readOnlyHint"] = true, ["destructiveHint"] = false, ["openWorldHint"] = false },
        };
        JsonObject[] ask = [Tool(FolderAsk.Name, FolderAsk.Description, JsonNode.Parse(FolderAsk.Schema)!)];
        var memory = (s.Remember is null ? [] : MemoryTools).Select(t => Tool(t.Name, t.Description, JsonNode.Parse(t.Schema)!));
        memory = [.. memory, .. s.Team is null ? [] : new[] { TeamStatus }.Select(t => Tool(t.Name, t.Description, JsonNode.Parse(t.Schema)!)), .. s.Tell is null ? [] : new[] { TeamMessage }.Select(t => Tool(t.Name, t.Description, JsonNode.Parse(t.Schema)!))];
        memory = [.. memory, .. s.Steps is null ? [] : new[] { TaskSteps }.Select(t => Tool(t.Name, t.Description, JsonNode.Parse(t.Schema)!))];
        if (s.ReadOnly)
            return [.. memory, .. Archives.All.Where(t => !t.Writes).Select(t => Tool(t.Name, t.Description, JsonNode.Parse(t.Schema)!)),
                .. offered.Where(o => o.Tool.ReadOnly).Select(o => Tool(o.Name, $"[{o.Connection.Name}] {o.Tool.Description}", JsonNode.Parse(o.Tool.Schema.GetRawText())!))];
        return [.. ask, .. memory, .. Archives.All.Select(t => Tool(t.Name, t.Description, JsonNode.Parse(t.Schema)!)), .. Own.Where(t => (s.CanAdd || !t.Add) && (terminals != null || !t.Name.StartsWith("terminal_"))).Select(t => Tool(t.Name, t.Description, JsonNode.Parse(t.Schema)!)),
            .. (_apps != null && s.Desktop ? AppTools.All : []).Select(t => Tool(t.Name, t.Description, JsonNode.Parse(t.Schema)!)),
            .. offered.Select(o => Tool(o.Name, $"[{o.Connection.Name}] {o.Tool.Description}{(o.Trusted || Danger.Of(o.Tool, "") is null ? "" : " (The user is asked before this runs.)")}", JsonNode.Parse(o.Tool.Schema.GetRawText())!))];
    }

    static string Arg(JsonElement a, string name) => a.Str(name) is { Length: > 0 } v ? v : throw new McpException($"\"{name}\" is missing.");
    static int ElementId(JsonElement a) => a.Num("element") is { } n ? (int)n : throw new McpException("\"element\" is missing.");
    static Choice[] YesNo => [new("yes", I18n.T("İzin ver")), new("no", I18n.T("Reddet"))];

    /// <summary>Decides on a step that a CLI does not allow by itself, such as one that needs the network. The rules are those of Claude Code's auto mode, see <see cref="Folders"/> and <see cref="Danger"/>.</summary>
    public static async Task<bool> PermitAsync(ToolSession s, StepRequest step) => !s.ReadOnly && await s.Folders.AllowAsync(s, step.Paths, step.Command, step.Cwd, step.Why) && await RefusalAsync(s, step.Command) is null;

    /// <summary>Why a command may not run, for the agent. A dangerous one is refused without a question, so that the agent looks for another way; what would delete a lot is asked.</summary>
    static async Task<string?> RefusalAsync(ToolSession s, string? command)
    {
        if (Danger.Of(command, s.Project.Path) is not { } why || s.Allowed.ContainsKey("command:" + command) || s.Folders.Said(command!)) { s.Folders.Passed(); return null; }
        if (!Danger.Critical(command!, s.Project.Path) && !s.Folders.AskInstead())
        {
            s.Log("text", I18n.T("Tehlikeli olduğu için engellendi ({0})", why));
            return "This command is blocked because it can destroy something or reach others. Look for a safer way. If there is none, go on without it and report what is left to do.";
        }
        if (await s.Ask(I18n.T("Tehlikeli olabilecek bir komut çalıştırmak istiyor ({0}):\n\n```\n{1}\n```", why, Fenced(command!, 1500)), YesNo) != "yes") return "The user did not allow this command. Do not try to reach the same result another way; report what is left to do.";
        s.Allowed.TryAdd("command:" + command, 0);
        return null;
    }

    /// <summary>Answers Claude Code's question before each of its file tools. An empty answer leaves the step to its auto mode, which also judges every command.</summary>
    public static async Task<JsonObject> BeforeToolAsync(ToolSession s, JsonElement p)
    {
        static JsonObject Decide(string what, string why) => new() { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PreToolUse", ["permissionDecision"] = what, ["permissionDecisionReason"] = why } };
        var (tool, input, cwd) = (p.Str("tool_name") ?? "", p.Obj("tool_input") ?? default, p.Str("cwd"));
        if (tool is "Bash" or "PowerShell") return [];
        string?[] paths = [input.Str("file_path") ?? input.Str("notebook_path") ?? input.Str("path"), tool == "Glob" && Path.IsPathRooted(input.Str("pattern") ?? "") ? input.Str("pattern") : null];
        if (!paths.Any(x => x != null && ProjectFiles.Resolve(s.Project.Path, x) is null)) return [];
        return await s.Folders.AllowAsync(s, paths, null, cwd, read: tool is "Read" or "Glob" or "Grep" or "LSP")
            ? Decide("allow", "Allowed.") : Decide("deny", "The user did not allow this folder outside the project. Do not try to reach it another way; go on without it and report what is missing.");
    }

    async Task<JsonObject> CallAsync(ToolSession s, string name, JsonElement a, CancellationToken ct)
    {
        if (name == FolderAsk.Name)
            return Content(await s.Folders.AllowAsync(s, [Arg(a, "path")], why: a.Str("why")) ? "You may use this folder." : "The user did not allow this folder. Go on without it and say in your result what is missing.");
        if (MemoryTools.Any(t => t.Name == name)) return Remember(s, name, a);
        if (name == TaskSteps.Name)
        {
            (s.Steps ?? throw new McpException("This tool is not available to you."))(StepList(a));
            return Content("The user sees it.");
        }
        if (name == TeamStatus.Name) return Content((s.Team ?? throw new McpException("This tool is not available to you."))(a.Str("task") ?? ""));
        if (name == TeamMessage.Name)
        {
            var (task, message) = (Arg(a, "task"), Arg(a, "message").Trim());
            if (message.Length > 2000) throw new McpException("A message can have at most 2000 characters. Put the rest into a file and name it.");
            return Content(await (s.Tell ?? throw new McpException("This tool is not available to you."))(task, message));
        }
        if (Archives.All.FirstOrDefault(t => t.Name == name) is { Name: not null } archive)
        {
            if (s.ReadOnly && archive.Writes) throw new McpException("Nothing can be changed now.");
            return await Archives.CallAsync(s, name, a, ct);
        }
        if (s.ReadOnly && s.Offered.GetValueOrDefault(name) is not { Tool.ReadOnly: true }) throw new McpException("This tool is not available to you.");
        if (name.StartsWith("browser_") && Own.Any(t => t.Name == name))
        {
            await s.Turn.WaitAsync(ct);
            try { return await BrowseAsync(s, name, a, ct); }
            finally { s.Turn.Release(); }
        }
        if (AppTools.All.Any(t => t.Name == name))
        {
            if (_apps is null || !s.Desktop) throw new McpException("The user has turned off the use of programs.");
            await s.Turn.WaitAsync(ct);
            try { return await _apps.CallAsync(s, name, a, ct); }
            finally { s.Turn.Release(); }
        }
        if (Own.Any(t => t.Name == name && t.Add) && !s.CanAdd) throw new McpException("This tool is not available to you.");
        switch (name)
        {
            case "view_pin":
            {
                var path = ProjectFiles.Resolve(s.Project.Path, Arg(a, "path")) ?? throw new McpException("The file must be inside the project folder.");
                if (!File.Exists(path)) throw new McpException("There is no such file.");
                if (!ProjectFiles.Viewable(path)) throw new McpException("Files of this type cannot be shown.");
                var rel = Path.GetRelativePath(s.Project.Path, path).Replace('\\', '/');
                s.Pin(new ProjectView { Title = ActivityFeed.Trim(Arg(a, "title"), 60), Path = rel });
                s.Log("tool", I18n.T("Özel görünüme ekledi:") + " " + rel);
                return Content("The user now sees it in the side panel.");
            }
            case var t when t.StartsWith("terminal_"): return await TerminalAsync(s, name, a, ct);
            case "connection_add": return await AddAsync(s, a, ct);
            case "connection_call":
            {
                var tool = Arg(a, "tool");
                var offered = await connections.ToolsAsync(ct);
                s.Offered = offered.ToDictionary(o => o.Name);
                return await UseAsync(s, s.Offered.GetValueOrDefault(tool) ?? offered.Find(o => o.Tool.Name == tool) ?? throw new McpException("No such tool. Available: " + string.Join(", ", offered.Select(o => o.Name).Take(200))), a.Obj("arguments") ?? default, ct);
            }
            default: return await UseAsync(s, s.Offered.GetValueOrDefault(name) ?? throw new McpException("Unknown tool: " + name), a, ct);
        }
    }

    async Task<JsonObject> UseAsync(ToolSession s, Connections.Offered o, JsonElement args, CancellationToken ct)
    {
        var shown = args.ValueKind == JsonValueKind.Object ? args.GetRawText() : "{}";
        s.Log("tool", $"{o.Connection.Name}, {o.Tool.Name}: {ActivityFeed.Trim(shown, 200)}");
        if (!o.Trusted && Danger.Of(o.Tool, shown) is { } why && !s.Allowed.ContainsKey(o.Connection.Id))
        {
            var answer = await s.Ask(I18n.T("**{0}** bağlantısında **{1}** çalıştırılacak ({2}).\n\n```\n{3}\n```", o.Connection.Name, o.Tool.Name, why, Fenced(shown, 1500)),
                [new("yes", I18n.T("İzin ver")), new("run", I18n.T("Bu iş boyunca sorma")), new("no", I18n.T("Reddet"))]);
            if (answer == "run") s.Allowed.TryAdd(o.Connection.Id, 0);
            else if (answer != "yes") throw new McpException("The user refused this step, or did not answer in time. Do not try to reach the same result another way; report what is left to do.");
        }
        var r = await connections.CallAsync(o, args, ct);
        s.Log("output", r.Obj("content") is { ValueKind: JsonValueKind.Array } c ? string.Join('\n', c.EnumerateArray().Select(x => x.Str("text") ?? $"[{x.Str("type")}]")) : r.ToString());
        return r.ValueKind == JsonValueKind.Object ? JsonObject.Create(r)! : Content("");
    }

    // Text from an agent goes into a code block, which it must not be able to end.
    internal static string Fenced(string text, int max) => (text.Length > max ? text[..max] + " …" : text).Replace("```", "'''");

    async Task<JsonObject> AddAsync(ToolSession s, JsonElement a, CancellationToken ct)
    {
        string name = ActivityFeed.Trim(Arg(a, "name"), 40), command = Arg(a, "command"), about = ActivityFeed.Trim(a.Str("description"), 300);
        var args = a.Strings("args");
        var folder = ProjectFiles.Resolve(s.Project.Path, Arg(a, "folder"));
        if (folder is null || !Directory.Exists(folder) || Path.TrimEndingDirectorySeparator(folder).Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(s.Project.Path)), StringComparison.OrdinalIgnoreCase))
            throw new McpException("\"folder\" must be a folder of its own inside the project.");
        var line = string.Join(' ', args.Prepend(command).Select(x => x.Contains(' ') ? $"\"{x}\"" : x));
        // A corrected server of the same name and command does not need a second answer in the same run.
        var key = $"add:{name}\n{line}\n{folder}";
        if (!s.Allowed.ContainsKey(key))
        {
            var answer = await s.Ask(I18n.T("**{0}** adlı yeni bir bağlantı eklemek istiyor. {1}\n\nBu program sizin kullanıcınızla çalışır ve sonraki işlerde de kullanılır. **Bağla** derseniz araçları bir daha sormadan çalışır.\n\n```\n{2}\n{3}\n```", name.Replace("*", ""), about.Replace("*", ""), Fenced(line, 600), Fenced(folder, 300)),
                [new("yes", I18n.T("Bağla")), new("ask", I18n.T("Bağla, tehlikeli işlemden önce sor")), new("no", I18n.T("Reddet"))]);
            if (answer is not ("yes" or "ask")) throw new McpException("The user does not want this connection. Finish the task without it.");
            s.Allowed.TryAdd(key, (byte)(answer == "yes" ? 1 : 0));
        }
        List<McpTool> tools;
        try { tools = await connections.InstallAsync(name, about, s.Project.Path, folder, command, args, s.Allowed.GetValueOrDefault(key) == 1, ct); }
        catch (Exception e) when (e is McpException or IOException or UnauthorizedAccessException) { throw new McpException("The server did not start correctly, so it was not connected: " + e.Message + " Fix it and call connection_add again."); }
        s.Log("tool", I18n.T("Bağladı: {0} ({1} araç)", name, tools.Count));
        return Content($"Connected. Tools: {string.Join(", ", tools.Select(t => t.Name))}. Use connection_call to try them.");
    }

    void CloseTerminals(ToolSession s)
    {
        foreach (var (id, keep) in s.Terminals)
            if (!keep && terminals?.Find(id) is { Running: true }) terminals.Close(id);
    }

    async Task<JsonObject> TerminalAsync(ToolSession s, string name, JsonElement a, CancellationToken ct)
    {
        if (terminals is null) throw new McpException("There is no terminal here.");
        TimeSpan Wait() => TimeSpan.FromSeconds(Math.Clamp(a.Num("wait") ?? 30, 1, 120));
        async Task<JsonObject> Result(Terminal t, TimeSpan most)
        {
            await t.SettleAsync(most, ct);
            var text = Terminal.Plain(t.Shown.Text);
            var state = t.Ended ? "The terminal is closed." : t.Running ? "The command is still running, or waits for input." : t.Code is { } code ? $"The first command has ended with code {code}. The shell is open for more." : "The shell is open.";
            var shown = text.Length > 8000 ? "…" + text[^8000..] : text;
            s.Log("output", shown);
            return Content($"Terminal {t.Id}. {state}\n<terminal_output>\n{shown}\n</terminal_output>");
        }
        async Task Check(string command)
        {
            if (!await s.Folders.AllowAsync(s, [], command)) throw new McpException("The user did not allow this folder outside the project. Go on without it.");
            if (await RefusalAsync(s, command) is { } no) throw new McpException(no);
        }
        if (name == "terminal_run")
        {
            var command = Arg(a, "command");
            await Check(command);
            s.Log("tool", I18n.T("Terminalde çalıştırdı:") + " " + ActivityFeed.Trim(command, 200));
            var made = terminals.Open(s.Project.Id, s.Project.Path, command, ActivityFeed.Trim(a.Str("title") is { Length: > 0 } title ? title : command, 40));
            s.Terminals[made.Id] = a.Bool("keep");
            return await Result(made, Wait());
        }
        var t = Arg(a, "terminal") is var id && s.Terminals.ContainsKey(id) && terminals.Find(id) is { } found ? found : throw new McpException("No such terminal. Open one with terminal_run.");
        switch (name)
        {
            case "terminal_read": return await Result(t, Wait());
            case "terminal_type":
                var line = (a.Str("text") ?? "").TrimEnd('\r', '\n');
                await Check(line);
                t.Type(line.ReplaceLineEndings("\r") + "\r", false);
                await Task.Delay(500, ct);
                return await Result(t, TimeSpan.FromSeconds(20));
            case "terminal_ask_user":
                var what = ActivityFeed.Trim(Arg(a, "what"), 500);
                s.Log("tool", I18n.T("Terminalde sizi bekliyor"));
                terminals.Ask(t, what);
                try
                {
                    var typed = t.EnteredAsync().ContinueWith(_ => "yes", ct, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
                    var question = I18n.T("Terminalde sizin yazmanız gereken bir şey var: {0}", what);
                    Choice[] choices = [new("terminal:" + t.Id, I18n.T("Terminali göster")), new("yes", I18n.T("Yaptım, devam et")), new("no", I18n.T("Yapmayacağım"))];
                    if (await (s.AskUntil is { } until ? until(question, choices, typed) : s.Ask(question, choices)) != "yes") return Content("The user will not do this, or did not answer in time. Report what is left to do.");
                }
                finally { terminals.Ask(t, null); }
                await Task.Delay(1000, ct);
                return await Result(t, TimeSpan.FromSeconds(30));
            default:
                terminals.Close(t.Id);
                s.Terminals.TryRemove(t.Id, out _);
                return Content("Closed.");
        }
    }

    async Task<JsonObject> BrowseAsync(ToolSession s, string name, JsonElement a, CancellationToken ct)
    {
        s.Log("tool", name switch
        {
            "browser_open" => I18n.T("Sayfa açtı:") + " " + a.Str("url"), "browser_click" => I18n.T("Tarayıcıda bir öğe seçti"), "browser_fill" => I18n.T("Tarayıcıda bir alan doldurdu"), "browser_key" => I18n.T("Tuşa bastı:") + " " + a.Str("key"),
            "browser_screenshot" => I18n.T("Sayfanın görüntüsünü aldı"), "browser_ask_user" => I18n.T("Tarayıcıda sizi bekliyor"), _ => I18n.T("Sayfayı okudu"),
        });
        if (s.Tab is not { Usable: true })
        {
            if (name is not ("browser_open" or "browser_ask_user")) throw new McpException("No page is open. Use browser_open first.");
            s.Tab = await browser.NewTabAsync(async q => await s.Ask(q, YesNo) == "yes", ct);
        }
        var t = s.Tab;
        switch (name)
        {
            case "browser_open": return Content(await t.OpenAsync(Arg(a, "url"), ct));
            case "browser_read": return Content(await t.ReadAsync(ct));
            case "browser_click": return Content(await t.ClickAsync(ElementId(a), a.Str("effect") ?? "none", ct));
            case "browser_fill": return Content(await t.FillAsync(ElementId(a), a.Str("text") ?? "", ct));
            case "browser_key": return Content(await t.KeyAsync(Arg(a, "key"), a.Str("effect") ?? "none", ct));
            case "browser_back": return Content(await t.BackAsync(ct));
            case "browser_screenshot":
                return new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "image", ["data"] = await t.ScreenshotAsync(ct), ["mimeType"] = "image/jpeg" }), ["isError"] = false };
            case "browser_ask_user":
                await t.ShowAsync(ct);
                var answer = await s.Ask(I18n.T("Tarayıcı penceresinde sizin yapmanız gereken bir adım var: {0}", ActivityFeed.Trim(Arg(a, "what"), 500)), [new("yes", I18n.T("Yaptım, devam et")), new("show", I18n.T("Pencereyi göster")), new("no", I18n.T("Yapmayacağım"))]);
                return Content(answer == "yes" ? "The user says it is done.\n\n" + await t.ReadAsync(ct) : "The user will not do this. Report what is left to do.");
            default: throw new McpException("Unknown tool: " + name);
        }
    }

    public void ShowBrowser() => browser.Show();
}
