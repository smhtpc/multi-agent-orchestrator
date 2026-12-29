using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Orchestrator.Core.Tools;

/// <summary>Started tells two processes with the same number apart.</summary>
public record DesktopWindow(long Id, string Title, string Program, int Pid, long Started);
/// <summary>A part of a window. The rectangle is in pixels of the picture of the window.</summary>
public record DesktopElement(int Id, string Kind, string Label, string Value, bool Enabled, bool Secret, int X, int Y, int Width, int Height);
/// <summary>Jpeg is empty when no picture was asked for or could be taken.</summary>
public record DesktopView(int Width, int Height, IReadOnlyList<DesktopElement> Elements, string Jpeg);

/// <summary>The user's screen. Every step names one window; input goes only to windows that "allowed" accepts.</summary>
public interface IDesktop
{
    /// <summary>The full path of a program given as a path or by its name. Null when there is none.</summary>
    string? Find(string program, string root);
    /// <summary>Starts a program on the user's desktop and waits for its window. Exit is set when it has already ended.</summary>
    Task<(int Pid, long Started, int? Exit, string? Moved)> StartAsync(string path, IReadOnlyList<string> args, string folder, CancellationToken ct);
    IReadOnlyList<DesktopWindow> Windows();
    Task<DesktopView> ViewAsync(long window, bool picture, CancellationToken ct);
    /// <summary>Uses a control without the mouse. False when that is not possible.</summary>
    Task<bool> PressAsync(long window, int element, CancellationToken ct);
    Task<bool> FillAsync(long window, int element, string text, CancellationToken ct);
    /// <summary>Presses the mouse button at the first point, moves through the others and lets go at the last one.</summary>
    Task MouseAsync(long window, IReadOnlyList<(int X, int Y)> points, bool right, int clicks, double seconds, Func<DesktopWindow, bool> allowed, CancellationToken ct);
    Task TypeAsync(long window, string text, Func<DesktopWindow, bool> allowed, CancellationToken ct);
    Task KeyAsync(long window, string keys, Func<DesktopWindow, bool> allowed, CancellationToken ct);
    /// <summary>Asks the window to close, like its X. False when it is still open after a few seconds.</summary>
    Task<bool> CloseAsync(long window, CancellationToken ct);
    /// <summary>Ends a program that an agent started.</summary>
    Task EndAsync(int pid, long started);
}

/// <summary>Tools with which an agent opens a program on the user's screen, looks at it and uses it.</summary>
sealed class AppTools(IDesktop desktop)
{
    const string Window = """ "window":{"type":"integer","description":"Number from app_open or app_windows"} """;
    const string Effect = """ "effect":{"type":"string","enum":["none","sends","deletes","pays","changes"],"description":"What this step does to anything outside the program you are testing. Be honest: 'none' only for looking around and for steps that change nothing the user keeps."} """;
    const string Point = """{"type":"integer","description":"Pixel in the picture of the window"}""";
    static string Schema(string props, params string[] required) => $$"""{"type":"object","properties":{{{props}}},"required":[{{string.Join(',', required.Select(r => $"\"{r}\""))}}],"additionalProperties":false}""";

    public static readonly (string Name, string Description, string Schema)[] All =
    [
        ("app_open", "Starts a desktop program on the user's own screen, outside your sandbox, and returns its windows. The user is asked once per program. Give the path of an .exe (project-relative or full) or the name of an installed program. The program is closed when you finish, unless \"keep\" is true: use that when the user should see or try it.",
            Schema(""" "program":{"type":"string"},"args":{"type":"array","items":{"type":"string"}},"keep":{"type":"boolean"} """, "program", "args", "keep")),
        ("app_windows", "Lists the open windows of the programs you may use.", Schema("")),
        ("app_look", "Shows a window: a picture, and its controls with numbers. Works while other windows cover it and does not disturb the user. Numbers are valid until the next reading. \"pictures\" above 1 takes several, \"every\" milliseconds apart, to see movement.",
            Schema($$"""{{Window}},"pictures":{"type":"integer"},"every":{"type":"integer"} """, "window")),
        ("app_click", "Clicks a control by its number, or a point of the picture. A number is better: most controls then work without the user's mouse. Otherwise the mouse is borrowed as soon as the user has not used it for a few seconds.",
            Schema($$"""{{Window}},"element":{"type":"integer"},"x":{{Point}},"y":{{Point}},"button":{"type":"string","enum":["left","right"]},"clicks":{"type":"integer","description":"2 for a double click"},{{Effect}} """, "window", "effect")),
        ("app_drag", "Holds the left mouse button at the first point, moves through the others in \"seconds\" and lets go at the last. Points are pixels of the picture and may lie outside the window. Borrows the user's mouse.",
            Schema($$"""{{Window}},"points":{"type":"array","items":{"type":"object","properties":{"x":{{Point}},"y":{{Point}}},"required":["x","y"],"additionalProperties":false} },"seconds":{"type":"number"},{{Effect}} """, "window", "points", "seconds", "effect")),
        ("app_type", "Puts text into a field given by its number, replacing what is there. Without a number, types at the cursor of the window, which borrows the user's keyboard. Never for passwords, codes or card details; only the user fills those in.",
            Schema($$"""{{Window}},"element":{"type":"integer"},"text":{"type":"string"},{{Effect}} """, "window", "text", "effect")),
        ("app_key", "Presses a key or a combination in a window, such as Enter, F5 or ctrl+s. Borrows the user's keyboard.", Schema($$"""{{Window}},"keys":{"type":"string"},{{Effect}} """, "window", "keys", "effect")),
        ("app_close", "Closes a window like its X does.", Schema(Window, "window")),
    ];

    // These could run anything or answer the app's own questions, so a permission for one program would mean all of them.
    static readonly HashSet<string> Barred = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "powershell", "powershell_ise", "pwsh", "wt", "WindowsTerminal", "OpenConsole", "conhost", "bash", "wsl", "mintty", "git-bash", "wscript", "cscript", "mshta", "rundll32", "regsvr32", "msiexec", "schtasks", "reg", "runas",
        "regedit", "mmc", "taskmgr", "control", "SystemSettings", "explorer", "Code", "Cursor", "devenv", "MultiAgentOrchestrator", "msedgewebview2", "claude", "ChatGPT", "Codex",
        "1Password", "Bitwarden", "KeePass", "KeePassXC", "CredentialUIBroker", "consent",
    };
    static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase) { "msedge", "chrome", "firefox", "brave", "opera", "vivaldi", "iexplore", "arc" };
    // One of these stands for whatever it runs, so the permission covers only the process that was started.
    static readonly HashSet<string> Runners = new(StringComparer.OrdinalIgnoreCase) { "python", "pythonw", "py", "pyw", "node", "dotnet", "java", "javaw", "electron", "ruby", "perl", "php", "deno", "bun" };

    static string AppName(string path) => Path.GetFileNameWithoutExtension(path);
    static string Key(string path) => "app:" + path.ToLowerInvariant();
    static string Key(int pid, long started) => $"pid:{pid}:{started}";

    /// <summary>Why a program is never used, or null.</summary>
    public static string? Refused(string path) =>
        Browsers.Contains(AppName(path)) ? "Use the browser_* tools for web pages; the user's own browser is not available." :
        Barred.Contains(AppName(path)) ? "This program is not available to agents, because it could be used to run or permit anything. Start the program you need directly." : null;

    static bool May(ToolSession s, DesktopWindow w) => Refused(w.Program) is null && (s.Allowed.ContainsKey(Key(w.Program)) || s.Allowed.ContainsKey(Key(w.Pid, w.Started)));

    DesktopWindow Of(ToolSession s, JsonElement a)
    {
        var id = (long)(a.Num("window") ?? throw new McpException("\"window\" is missing."));
        return desktop.Windows().FirstOrDefault(w => w.Id == id && May(s, w)) ?? throw new McpException("There is no such window among the programs you may use. Call app_windows.");
    }

    string List(ToolSession s)
    {
        var mine = desktop.Windows().Where(w => May(s, w)).ToList();
        return mine.Count == 0 ? "No windows are open." : "Windows:\n" + string.Join('\n', mine.Select(w => $"- {w.Id}: \"{ActivityFeed.Trim(w.Title, 120)}\" ({Path.GetFileName(w.Program)})"));
    }

    static JsonObject Text(string text) => new() { ["type"] = "text", ["text"] = text };
    static JsonObject Result(params JsonObject[] content) => new() { ["content"] = new JsonArray([.. content]), ["isError"] = false };

    static string Describe(DesktopWindow w, DesktopView v)
    {
        var b = new StringBuilder($"Window {w.Id} \"{ActivityFeed.Trim(w.Title, 120)}\", {v.Width}x{v.Height} pixels.\n");
        foreach (var e in v.Elements)
            b.Append($"[{e.Id}] {e.Kind} \"{ActivityFeed.Trim(e.Label, 120)}\"{(e.Secret || e.Value == "" ? "" : $" = \"{ActivityFeed.Trim(e.Value, 300)}\"")}{(e.Enabled ? "" : " (disabled)")} at {e.X + e.Width / 2},{e.Y + e.Height / 2}\n");
        if (v.Elements.Count == 0) b.Append("It names no controls; use the picture and points.\n");
        return b.ToString();
    }

    /// <summary>What the window looks like after a step, without a picture.</summary>
    async Task<JsonObject> AfterAsync(ToolSession s, DesktopWindow w, CancellationToken ct)
    {
        await Task.Delay(400, ct);
        var list = List(s);
        if (desktop.Windows().All(x => x.Id != w.Id)) return Result(Text("The window is closed now. " + list));
        var v = s.Seen[w.Id] = await desktop.ViewAsync(w.Id, false, ct);
        return Result(Text(Describe(w, v) + list));
    }

    static bool Inside(ToolSession s, string program) => ProjectFiles.Resolve(s.Project.Path, program) != null;

    async Task PermitAsync(ToolSession s, DesktopWindow w, DesktopElement? e, string? effect, bool enter)
    {
        // The project's own program is what is being tested, so only what the agent declares counts there.
        var own = Inside(s, w.Program);
        var why = effect switch { "sends" => I18n.T("gönderme"), "deletes" => I18n.T("silme"), "pays" => I18n.T("ödeme"), "changes" when !own => I18n.T("değişiklik"), _ => null };
        if (!own && e is { Label: not "" }) why = BrowserTab.Consequence(new(e.Kind, e.Label, "", false, false, "")) ?? why;
        var free = "enter:" + w.Program.ToLowerInvariant();
        var onlyEnter = why is null && !own && enter;
        if (onlyEnter && !s.Allowed.ContainsKey(free)) why = I18n.T("Enter ile gönderme");
        if (why is null) return;
        var what = e is { Label: not "" } ? $"**{ActivityFeed.Trim(e.Label.Replace("*", ""), 120)}**" : I18n.T("adı olmayan bir öğe");
        List<Choice> choices = [new("yes", I18n.T("İzin ver")), new("no", I18n.T("Reddet"))];
        if (onlyEnter) choices.Insert(1, new("run", I18n.T("Bu iş boyunca sorma")));
        var answer = await s.Ask(I18n.T("{0} programında {1} kullanılacak ({2}).", AppName(w.Program), what, why), choices);
        if (answer == "run") s.Allowed.TryAdd(free, 0);
        else if (answer != "yes") throw new McpException("The user refused this step. Do not try to reach the same result another way; report what is left to do.");
    }

    public async Task<JsonObject> CallAsync(ToolSession s, string name, JsonElement a, CancellationToken ct)
    {
        if (name == "app_open") return await OpenAsync(s, a, ct);
        if (name == "app_windows") return Result(Text(List(s)));
        var w = Of(s, a);
        var app = AppName(w.Program);
        DesktopElement? Element()
        {
            if (a.Num("element") is not { } n) return null;
            return s.Seen.GetValueOrDefault(w.Id)?.Elements.FirstOrDefault(e => e.Id == (int)n) ?? throw new McpException("There is no such control in the last reading. Call app_look.");
        }
        switch (name)
        {
            case "app_look":
            {
                s.Log("tool", I18n.T("Pencereye baktı:") + " " + app);
                var count = Math.Clamp((int)(a.Num("pictures") ?? 1), 1, 6);
                var every = Math.Clamp((int)(a.Num("every") ?? 300), 50, 5000);
                var content = new List<JsonObject>();
                DesktopView v = null!;
                for (var i = 0; i < count; i++)
                {
                    if (i > 0) await Task.Delay(every, ct);
                    v = await desktop.ViewAsync(w.Id, true, ct);
                    if (v.Jpeg != "") content.Add(new() { ["type"] = "image", ["data"] = v.Jpeg, ["mimeType"] = "image/jpeg" });
                }
                s.Seen[w.Id] = v;
                return Result([Text(Describe(w, v) + (content.Count == 0 ? "No picture could be taken; another window may cover it.\n" : "") + List(s)), .. content]);
            }
            case "app_click":
            {
                var e = Element();
                int x, y;
                if (e != null) (x, y) = (e.X + e.Width / 2, e.Y + e.Height / 2);
                else
                {
                    (x, y) = ((int)(a.Num("x") ?? throw new McpException("Give \"element\" or \"x\" and \"y\".")), (int)(a.Num("y") ?? throw new McpException("\"y\" is missing.")));
                    var seen = s.Seen.GetValueOrDefault(w.Id) ?? throw new McpException("Look at the window with app_look first.");
                    e = seen.Elements.Where(q => x >= q.X && y >= q.Y && x < q.X + q.Width && y < q.Y + q.Height).MinBy(q => (long)q.Width * q.Height);
                }
                if (e is { Enabled: false }) throw new McpException("This control is disabled.");
                await PermitAsync(s, w, e, a.Str("effect"), false);
                s.Log("tool", I18n.T("Programda tıkladı:") + $" {app}{(e is { Label: not "" } ? ", " + ActivityFeed.Trim(e.Label, 60) : "")}");
                var (right, clicks) = (a.Str("button") == "right", Math.Clamp((int)(a.Num("clicks") ?? 1), 1, 3));
                if (a.Num("element") is null || right || clicks > 1 || !await desktop.PressAsync(w.Id, e!.Id, ct))
                    await desktop.MouseAsync(w.Id, [(x, y)], right, clicks, 0, o => May(s, o), ct);
                return await AfterAsync(s, w, ct);
            }
            case "app_drag":
            {
                var points = (a.Obj("points") is { ValueKind: JsonValueKind.Array } p ? p.EnumerateArray().ToList() : []).Take(200).Select(q => ((int)(q.Num("x") ?? 0), (int)(q.Num("y") ?? 0))).ToList();
                if (points.Count < 2) throw new McpException("Give at least two points.");
                if (!s.Seen.ContainsKey(w.Id)) throw new McpException("Look at the window with app_look first.");
                await PermitAsync(s, w, null, a.Str("effect"), false);
                s.Log("tool", I18n.T("Programda sürükledi:") + " " + app);
                await desktop.MouseAsync(w.Id, points, false, 1, Math.Clamp(a.Num("seconds") ?? 1, 0.05, 20), o => May(s, o), ct);
                return await AfterAsync(s, w, ct);
            }
            case "app_type":
            {
                var (e, text) = (Element(), a.Str("text") ?? "");
                if (e is { Secret: true }) throw new McpException("Only the user can fill in this field. Ask for it in your result.");
                if (text.Length > 20000) throw new McpException("The text is too long.");
                // Outside a known field a line break is the Enter key, which may send something.
                await PermitAsync(s, w, e is null ? null : e with { Label = "" }, a.Str("effect"), text.Contains('\n'));
                s.Log("tool", I18n.T("Programda yazdı:") + " " + app);
                if (e is null) await desktop.TypeAsync(w.Id, text, o => May(s, o), ct);
                else if (!await desktop.FillAsync(w.Id, e.Id, text, ct))
                {
                    await desktop.MouseAsync(w.Id, [(e.X + e.Width / 2, e.Y + e.Height / 2)], false, 1, 0, o => May(s, o), ct);
                    await desktop.KeyAsync(w.Id, "ctrl+a", o => May(s, o), ct);
                    await desktop.TypeAsync(w.Id, text, o => May(s, o), ct);
                }
                return await AfterAsync(s, w, ct);
            }
            case "app_key":
            {
                var keys = a.Str("keys") ?? "";
                await PermitAsync(s, w, null, a.Str("effect"), keys.Contains("enter", StringComparison.OrdinalIgnoreCase));
                s.Log("tool", I18n.T("Tuşa bastı:") + " " + ActivityFeed.Trim(keys, 40));
                await desktop.KeyAsync(w.Id, keys, o => May(s, o), ct);
                return await AfterAsync(s, w, ct);
            }
            case "app_close":
                s.Log("tool", I18n.T("Pencereyi kapattı:") + " " + app);
                return Result(Text(await desktop.CloseAsync(w.Id, ct) ? "Closed. " + List(s) : "It is still open; it may be asking something. " + List(s)));
            default: throw new McpException("Unknown tool: " + name);
        }
    }

    async Task<JsonObject> OpenAsync(ToolSession s, JsonElement a, CancellationToken ct)
    {
        var asked = a.Str("program") is { Length: > 0 } p ? p : throw new McpException("\"program\" is missing.");
        var path = desktop.Find(asked, s.Project.Path) ?? throw new McpException("No such program. Give the path of an .exe file, or the name of an installed program.");
        if (Refused(path) is { } no) throw new McpException(no);
        var args = a.Strings("args");
        var line = string.Join(' ', args.Prepend(path).Select(x => x.Contains(' ') ? $"\"{x}\"" : x));
        var runner = Runners.Contains(AppName(path));
        var key = runner ? "run:" + line : Key(path);
        if (!s.Allowed.ContainsKey(key))
        {
            var answer = await s.Ask(I18n.T("**{0}** programını ekranınızda açıp kullanmak istiyor. Program sizin kullanıcınızla, korumalı alanın dışında çalışır. Ajan yalnızca bu programın pencerelerini görür; saydam bir pencerede arkasındaki kısım da görünür. Fareniz gerekirse önce durmanızı bekler, siz oynatınca bırakır.\n\n```\n{1}\n```", Path.GetFileName(path).Replace("*", ""), TeamTools.Fenced(line, 1500)),
                [new("yes", I18n.T("Bu iş boyunca izin ver")), new("no", I18n.T("Reddet"))]);
            if (answer != "yes") throw new McpException("The user does not want this program to be used. Do not try to open it another way; report what could not be checked.");
            s.Allowed.TryAdd(key, 0);
        }
        s.Log("tool", I18n.T("Program açtı:") + " " + ActivityFeed.Trim(line, 200));
        var (pid, started, exit, moved) = await desktop.StartAsync(path, args, s.Project.Path, ct);
        s.Allowed.TryAdd(Key(pid, started), 0);
        // Some programs, such as those from the Store, are started by a small file of the same name.
        if (moved != null && !runner && Refused(moved) is null) s.Allowed.TryAdd(Key(moved), 0);
        if (!a.Bool("keep")) lock (s.Started) s.Started.Add((pid, started));
        return Result(Text((exit is { } code ? $"The program has ended with code {code}{(code == 0 ? ". It may have handed over to a copy that was already open" : "")}.\n" : $"It is running (process {pid}).\n") + List(s)));
    }

    /// <summary>Ends what the agent opened for itself.</summary>
    public void Close(ToolSession s)
    {
        List<(int Pid, long Started)> own;
        lock (s.Started) { own = [.. s.Started]; s.Started.Clear(); }
        foreach (var (pid, started) in own) _ = Task.Run(() => desktop.EndAsync(pid, started));
    }
}
