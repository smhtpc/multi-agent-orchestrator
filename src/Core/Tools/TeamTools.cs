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
    /// <summary>Notes a step that was left out, for the report at the end.</summary>
    public Action<string>? Skipped { get; init; }
    /// <summary>The places outside the project that may be used. Shared by the agents of a run.</summary>
    public required Folders Folders { get; init; }
    /// <summary>Connections and new servers the user allowed for the whole run. Shared by its agents.</summary>
    public required ConcurrentDictionary<string, byte> Allowed { get; init; }
    public required Action<ProjectView> Pin { get; init; }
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
    internal Dictionary<string, Connections.Offered> Offered = [];
}

/// <summary>The MCP server that this app offers to its own agents: the browser, the user's connections and a few project tools.
/// Both CLIs reach it over HTTP on this PC with a key that is valid for one agent and one run.</summary>
public sealed class TeamTools(Connections connections, WebBrowser browser, IDesktop? desktop = null)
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
    public void Close(ToolAccess? a) { if (a != null && _sessions.TryRemove(a.Token, out var s)) _apps?.Close(s); }
    public ToolSession? Find(string? token) => token != null && _sessions.TryGetValue(token, out var s) ? s : null;

    const string Effect = """{"type":"string","enum":["none","sends","deletes","pays","changes"],"description":"What this step does to anything outside the page. Be honest: 'none' only for looking around, filling in or navigating."}""";
    static string Schema(string props, params string[] required) => $$"""{"type":"object","properties":{{{props}}},"required":[{{string.Join(',', required.Select(r => $"\"{r}\""))}}],"additionalProperties":false}""";

    static readonly (string Name, string Description, string Schema, bool Add)[] Own =
    [
        ("browser_open", "Opens a web address in your own tab of a real browser window that the user can see, and returns the page: its text and its elements with numbers. The user's sign-ins from earlier runs are kept in this browser.",
            Schema("""  "url":{"type":"string"}  """, "url"), false),
        ("browser_read", "Returns the current page again: address, text, and the elements with numbers. Numbers are valid until the next reading.", Schema(""), false),
        ("browser_click", "Clicks an element by its number and returns the page after it. The user is asked first when the click may send, delete, buy, publish or confirm something.",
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
        ("view_pin", "Shows a file of the project, such as a dashboard, a checklist or a report you made, in the user's side panel. HTML must be a single self-contained file, because it is shown without network access. Also: md, txt, csv, png, jpg, svg, webp.",
            Schema($""" "path":{Text},"title":{Text} """, "path", "title"), true),
    ];
    static readonly (string Name, string Description, string Schema) FolderAsk =
        ("folder_ask", "Asks the user whether you may use a folder outside the project that the user did not name. Call it before you look into such a folder in any way, and go on only when the answer is yes.",
            Schema($""" "path":{Text},"why":{Text} """, "path", "why"));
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
        if (s.ReadOnly)
            return [.. ask, .. Archives.All.Where(t => !t.Writes).Select(t => Tool(t.Name, t.Description, JsonNode.Parse(t.Schema)!)),
                .. offered.Where(o => o.Tool.ReadOnly).Select(o => Tool(o.Name, $"[{o.Connection.Name}] {o.Tool.Description}", JsonNode.Parse(o.Tool.Schema.GetRawText())!))];
        return [.. ask, .. Archives.All.Select(t => Tool(t.Name, t.Description, JsonNode.Parse(t.Schema)!)), .. Own.Where(t => s.CanAdd || !t.Add).Select(t => Tool(t.Name, t.Description, JsonNode.Parse(t.Schema)!)),
            .. (_apps != null && s.Desktop ? AppTools.All : []).Select(t => Tool(t.Name, t.Description, JsonNode.Parse(t.Schema)!)),
            .. offered.Select(o => Tool(o.Name, $"[{o.Connection.Name}] {o.Tool.Description}{(o.Tool.ReadOnly || o.Trusted ? "" : " (The user is asked before this runs.)")}", JsonNode.Parse(o.Tool.Schema.GetRawText())!))];
    }

    static string Arg(JsonElement a, string name) => a.Str(name) is { Length: > 0 } v ? v : throw new McpException($"\"{name}\" is missing.");
    static int ElementId(JsonElement a) => a.Num("element") is { } n ? (int)n : throw new McpException("\"element\" is missing.");
    static Choice[] YesNo => [new("yes", I18n.T("İzin ver")), new("no", I18n.T("Reddet"))];

    /// <summary>Decides on a step that a CLI does not allow by itself, such as one that needs the network. Work in the project needs no question; a folder outside does.</summary>
    public static Task<bool> PermitAsync(ToolSession s, StepRequest step) => s.ReadOnly ? Task.FromResult(false) : s.Folders.AllowAsync(s, step.Paths, step.Command, step.Cwd, step.Why);

    /// <summary>Answers Claude Code's question before each of its file tools and commands. An empty answer leaves the step to the CLI's own checks.</summary>
    public static async Task<JsonObject> BeforeToolAsync(ToolSession s, JsonElement p)
    {
        static JsonObject Decide(string what, string why) => new() { ["hookSpecificOutput"] = new JsonObject { ["hookEventName"] = "PreToolUse", ["permissionDecision"] = what, ["permissionDecisionReason"] = why } };
        var (tool, input, cwd) = (p.Str("tool_name") ?? "", p.Obj("tool_input") ?? default, p.Str("cwd"));
        var shell = tool is "Bash" or "PowerShell";
        string?[] paths = shell ? [] : [input.Str("file_path") ?? input.Str("notebook_path") ?? input.Str("path"), tool == "Glob" && Path.IsPathRooted(input.Str("pattern") ?? "") ? input.Str("pattern") : null];
        if (s.Folders.Outside(paths, shell ? input.Str("command") : null, cwd, s.Files).Count == 0 && !paths.Any(x => x != null && ProjectFiles.Resolve(s.Project.Path, x) is null)) return [];
        if (!await s.Folders.AllowAsync(s, paths, shell ? input.Str("command") : null, cwd)) return Decide("deny", "The user did not allow this folder outside the project. Do not try to reach it another way; go on without it and report what is missing.");
        // A command still goes through the CLI's own safety check.
        return shell ? [] : Decide("allow", "Allowed by the user.");
    }

    async Task<JsonObject> CallAsync(ToolSession s, string name, JsonElement a, CancellationToken ct)
    {
        if (name == FolderAsk.Name)
            return Content(await s.Folders.AllowAsync(s, [Arg(a, "path")], why: a.Str("why")) ? "You may use this folder." : "The user did not allow this folder. Go on without it and say in your result what is missing.");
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
        if (!o.Tool.ReadOnly && !o.Trusted && !s.Allowed.ContainsKey(o.Connection.Id))
        {
            var answer = await s.Ask(I18n.T("**{0}** bağlantısında **{1}** çalıştırılacak.\n\n```\n{2}\n```", o.Connection.Name, o.Tool.Name, Fenced(shown, 1500)),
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
                [new("yes", I18n.T("Bağla")), new("ask", I18n.T("Bağla, değişiklikten önce sor")), new("no", I18n.T("Reddet"))]);
            if (answer is not ("yes" or "ask")) throw new McpException("The user does not want this connection. Finish the task without it.");
            s.Allowed.TryAdd(key, (byte)(answer == "yes" ? 1 : 0));
        }
        List<McpTool> tools;
        try { tools = await connections.InstallAsync(name, about, s.Project.Path, folder, command, args, s.Allowed.GetValueOrDefault(key) == 1, ct); }
        catch (Exception e) when (e is McpException or IOException or UnauthorizedAccessException) { throw new McpException("The server did not start correctly, so it was not connected: " + e.Message + " Fix it and call connection_add again."); }
        s.Log("tool", I18n.T("Bağladı: {0} ({1} araç)", name, tools.Count));
        return Content($"Connected. Tools: {string.Join(", ", tools.Select(t => t.Name))}. Use connection_call to try them.");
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
