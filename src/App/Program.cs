using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.FileProviders;
using Orchestrator.Core;
using Orchestrator.Core.Providers;
using Orchestrator.Core.Tools;

namespace Orchestrator.App;

static class Program
{
    record AddAccount(string Provider, string? Label, bool Existing);
    record PatchAccount(string? Label, bool? Active);
    record AddProject(string Path);
    record NewConversation(string ProjectId);
    /// <param name="To">A provider that alone answers, and optionally the agent the question is about.</param>
    record NewMessage(string Text, string? Mode, List<string>? Files, string? To, string? AgentId);
    record NewTitle(string Title);
    record Speed(bool Fast);
    record NewAnswer(string MessageId, string? Text);
    record EditTask(string Provider, string Tier, string? Model, string Effort);
    record Apply(string MessageId, List<string>? Paths, bool Undo);
    record Decision(bool Ok, string? Feedback);
    record AddConnection(string? Name, string Target, string? Key);
    record Keys(string? Text);
    record Size(int Columns, int Rows);
    record PatchConnection(bool? Enabled, bool? Trusted);
    record PatchProject(string? Instructions, List<string>? Pinned);
    record PutNote(string? Id, string Text);
    record AddView(string Path, string? Title);
    record Connect(string Url, string? Name);
    record PcName(string Name);
    record Hide(bool Hidden);
    record HandOver(string? Repo, bool AllowPublic);
    record Take(bool Force);
    record Git(string? Url, string? Message, List<string>? Files, string? Name, string? Email, bool Secrets, string? Branch, bool Create, string? Keep = null, List<string>? Except = null);
    record Fetch(string Path);
    record Show(string Path, bool Open);

    [STAThread]
    static void Main(string[] args)
    {
        var demo = args.Contains("--demo");
        var headless = args.Contains("--no-window");
        var dataArg = args.FirstOrDefault(a => a.StartsWith("--data="))?["--data=".Length..];
        var data = dataArg ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), demo ? ".multi-agent-orchestrator-demo" : ".multi-agent-orchestrator");
        data = Path.GetFullPath(data);
        Directory.CreateDirectory(data);

        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(data.ToLowerInvariant())))[..16];
        using var mutex = new Mutex(true, "Local\\MultiAgentOrchestrator-" + key, out var first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\MultiAgentOrchestrator-show-" + key);
        using var quit = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\MultiAgentOrchestrator-quit-" + key);
        // "--quit" does what the tray icon's exit does, e.g. before the files are updated.
        if (args.Contains("--quit")) { if (!first) quit.Set(); return; }
        // A click on a project in the taskbar menu.
        var projectId = args.FirstOrDefault(a => a.StartsWith("--project="))?["--project=".Length..];
        var request = Path.Combine(data, "open-project.txt");
        if (projectId != null) File.WriteAllText(request, projectId);
        if (!first) { Windows.LetOthersRaise(); show.Set(); return; }

        ApplicationConfiguration.Initialize();
        Windows.HideCrashDialogs();
        // The tray icon's program and the window's share one taskbar button and its menu.
        var appId = "MultiAgentOrchestrator" + (demo || dataArg != null ? "." + key : "");
        _ = SetCurrentProcessExplicitAppUserModelID(appId);
        try { Run(data, demo, headless, show, quit, (dataArg is null ? "" : $"\"--data={data}\" ") + (demo ? "--demo " : ""), appId); }
        catch (Exception e) when (!headless)
        {
            MessageBox.Show(e.Message, "Multi-Agent Orchestrator", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] static extern int SetCurrentProcessExplicitAppUserModelID(string id);

    static void Run(string data, bool demo, bool headless, EventWaitHandle show, EventWaitHandle quit, string startArguments, string appId)
    {
        var store = new Store(data);
        var ui = new Hub();
        var feed = new ActivityFeed();
        var scratch = Path.Combine(data, "scratch");
        Directory.CreateDirectory(scratch);
        IProvider[] providers = demo
            ? [new DemoProvider("claude", "Claude", TimeSpan.FromSeconds(1.2)), new DemoProvider("codex", "ChatGPT", TimeSpan.FromSeconds(1.5))]
            : [new ClaudeProvider(scratch), new CodexProvider(scratch), new AntigravityProvider(scratch)];
        var accounts = new AccountService(store, ui, providers) { WatchBrowser = Windows.WatchBrowser };
        var installer = new Installer(accounts, ui);
        var projects = store.Load<List<Project>>("projects");
        var connections = new Connections(store, ui, demo ? _ => Task.FromResult(new List<Connection>()) : ct => FindServersAsync(accounts, ct));
        var browser = new Core.Tools.WebBrowser(Path.Combine(data, "browser"), Windows.RaiseProcess);
        var terminals = new Terminals(ui);
        var tools = new TeamTools(connections, browser, new Desktop(), terminals);
        Action projectsChanged = () => { };
        AppWindow? window = null;
        string? openProject = null; // Shown by the window at its next load.
        Dictionary<string, string> oldLook = [];
        Schedules? schedules = null;
        store.Attachments.Clean();
        var engine = new Engine(store, accounts, feed, ui) { Tools = tools, ProjectChanged = _ => projectsChanged(), ScheduleAdded = s => schedules!.Put(s) };
        var conversations = store.LoadConversations().ToDictionary(c => c.Id);
        foreach (var c in conversations.Values.Where(c => c.Busy))
        {
            c.Settle(); // The app closed in the middle of this run.
            store.Save(c);
        }
        var gate = new object();
        var session = Token();
        var nonces = new HashSet<string>();
        var viewKeys = new System.Collections.Concurrent.ConcurrentDictionary<string, Project>();

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory, WebRootPath = Path.Combine(AppContext.BaseDirectory, "wwwroot") });
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Logging.ClearProviders();
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Encoder = Json.Options.Encoder);
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = TimeSpan.FromSeconds(1));
        var app = builder.Build();
        var origin = "";

        // This server can start agents that edit files, so only the app's own window may talk to it.
        app.Use(async (ctx, next) =>
        {
            var host = ctx.Request.Host.Value ?? "";
            var cookie = "mao" + ctx.Connection.LocalPort;
            if ("http://" + host != origin) { ctx.Response.StatusCode = 403; return; }
            // The agents' tools. They need the key of a running agent instead of the window's cookie.
            if (ctx.Request.Path == "/mcp" || ctx.Request.Path == "/mcp/before") { await ToolsAsync(ctx, tools, origin); return; }
            if (ctx.Request.Path.StartsWithSegments("/view", out var rest)) { await ViewAsync(ctx, rest, viewKeys, origin); return; }
            if (ctx.Request.Path == "/open" && ctx.Request.Query["k"].ToString() is { Length: > 0 } k)
            {
                bool ok;
                lock (nonces) ok = nonces.Remove(k);
                if (!ok) { ctx.Response.StatusCode = 403; return; }
                ctx.Response.Cookies.Append(cookie, session, new CookieOptions { HttpOnly = true, SameSite = SameSiteMode.Strict });
                if (ctx.Request.Query.ContainsKey("look")) { oldLook = ctx.Request.Cookies.Where(c => !c.Key.StartsWith("mao")).ToDictionary(c => c.Key, c => c.Value); return; }
                foreach (var (name, value) in oldLook) ctx.Response.Cookies.Append(name, value, new CookieOptions { MaxAge = TimeSpan.FromDays(365), SameSite = SameSiteMode.Strict });
                oldLook = [];
                ctx.Response.Redirect("/");
                return;
            }
            var given = Encoding.UTF8.GetBytes(ctx.Request.Cookies[cookie] ?? "");
            if (!CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(session)) ||
                (ctx.Request.Method != "GET" && ctx.Request.Headers.Origin.ToString() != origin)) { ctx.Response.StatusCode = 403; return; }
            ctx.Response.Headers.ContentSecurityPolicy =
                "default-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; font-src 'self' data:; frame-ancestors 'self'; form-action 'none'; base-uri 'none'";
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers.XContentTypeOptions = "nosniff";
            try { await next(); }
            catch (SyncQuestion e) when (!ctx.Response.HasStarted) { ctx.Response.StatusCode = 409; await ctx.Response.WriteAsJsonAsync(new { error = e.Message, need = e.Kind }, Json.Options); }
            catch (UserError e) when (!ctx.Response.HasStarted) { await Fail(ctx, 400, e.Message); }
            catch (Exception e) when (!ctx.Response.HasStarted && e is not OperationCanceledException) { await Fail(ctx, 500, e.Message); }
        });
        static Task Fail(HttpContext ctx, int code, string message) { ctx.Response.StatusCode = code; return ctx.Response.WriteAsJsonAsync(new { error = message }, Json.Options); }

        app.MapGet("/language.js", () => Results.Text(I18n.ClientScript(), "text/javascript"));
        app.UseDefaultFiles();
        app.UseStaticFiles();
        var office = Path.Combine(AppContext.BaseDirectory, "office-sim");
        var hasOffice = File.Exists(Path.Combine(office, "index.html"));
        if (hasOffice)
        {
            var files = new PhysicalFileProvider(office);
            app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files, RequestPath = "/office" });
            app.UseStaticFiles(new StaticFileOptions { FileProvider = files, RequestPath = "/office" });
        }

        // ---- API ----

        Conversation Conv(string id) { lock (gate) return conversations.GetValueOrDefault(id) ?? throw new UserError(I18n.T("Sohbet bulunamadı.")); }
        Project Proj(string id) { lock (gate) return projects.Find(p => p.Id == id) ?? throw new UserError(I18n.T("Proje bulunamadı.")); }
        void ProjectsChanged() { lock (gate) { store.Save("projects", projects); ui.Publish(new { type = "projects", projects }); } }
        projectsChanged = ProjectsChanged;
        Conversation NewChat(string projectId, string? title = null)
        {
            var c = new Conversation { ProjectId = Proj(projectId).Id };
            if (title != null) c.Title = title;
            lock (gate) conversations[c.Id] = c;
            store.Save(c);
            ui.Publish(new { type = "conversation", conversation = Summary(c) });
            return c;
        }
        schedules = new Schedules(store, ui, s =>
        {
            lock (gate) if (projects.All(p => p.Id != s.ProjectId) || conversations.Values.Any(c => c.ProjectId == s.ProjectId && c.Busy)) return null;
            if (accounts.ActiveReady().Count == 0) return null;
            var c = NewChat(s.ProjectId, s.Title);
            try { engine.Send(c, Proj(s.ProjectId), s.Request, "team", s.Auto); return c.Id; }
            catch (UserError)
            {
                lock (gate) conversations.Remove(c.Id);
                store.DeleteConversation(c);
                ui.Publish(new { type = "conversation.removed", id = c.Id });
                return null;
            }
        });
        Project AddFolder(string path)
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (!Directory.Exists(path)) throw new UserError(I18n.T("Klasör bulunamadı:") + " " + path);
            if (Path.GetPathRoot(path) == path || path.Equals(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), StringComparison.OrdinalIgnoreCase))
                throw new UserError(I18n.T("Bir sürücünün kökü ya da kullanıcı klasörünün tamamı proje olamaz. Bir alt klasör seçin."));
            Project p;
            lock (gate)
            {
                if (projects.Find(x => x.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) is { } old) return old;
                projects.Add(p = new Project { Name = Path.GetFileName(path), Path = path, UsedAt = DateTimeOffset.UtcNow });
            }
            ProjectsChanged();
            return p;
        }
        // How far the plan of a chat is. A chat without one is only a conversation.
        static object? Work(Conversation c) => c.Messages.FindLast(m => m.Plan is { Approved: true })?.Plan is not { } p ? null
            : new { p.Title, total = p.Tasks.Count(t => t.Status != "skipped"), done = p.Tasks.Count(t => t.Status == "done") };
        object Summary(Conversation c)
        {
            lock (c.Gate)
            {
                var last = c.Messages.FindLast(m => m.Kind is not ("notice" or "changes") && m.Author != "user" && m.Text != "");
                return new { c.Id, c.ProjectId, c.Title, c.Status, c.UpdatedAt, run = c.Runs.LastOrDefault(), work = Work(c), last = ActivityFeed.Trim(last?.Text.Replace("**", ""), 160) };
            }
        }

        var sync = new Sync(store, ui, new SyncHost(
            () => { lock (gate) return [.. projects]; },
            id => { lock (gate) return [.. conversations.Values.Where(c => c.ProjectId == id)]; },
            id => { lock (gate) return conversations.Values.Any(c => c.ProjectId == id && (c.Busy || engine.Asking(c.Id))); },
            async id =>
            {
                List<Conversation> all; lock (gate) all = [.. conversations.Values.Where(c => c.ProjectId == id)];
                foreach (var c in all) engine.Stop(c.Id);
                for (var i = 0; i < 400 && all.Any(c => c.Busy || engine.Asking(c.Id)); i++) await Task.Delay(100);
                if (all.Any(c => c.Busy || engine.Asking(c.Id))) throw new UserError(I18n.T("Bu projede çalışma sürüyor."));
            },
            c =>
            {
                lock (gate) conversations[c.Id] = c;
                store.Save(c);
                ui.Publish(new { type = "conversation.replaced", conversation = Summary(c) });
            },
            c =>
            {
                lock (gate) conversations.Remove(c.Id);
                store.DeleteConversation(c);
                ui.Publish(new { type = "conversation.removed", id = c.Id });
            },
            p =>
            {
                lock (gate)
                    if (projects.All(x => x.Id != p.Id))
                    {
                        // The same folder may have been added here before. Its chats join the project.
                        if (projects.Find(x => x.Path.Equals(p.Path, StringComparison.OrdinalIgnoreCase)) is { } twin)
                        {
                            foreach (var c in conversations.Values.Where(c => c.ProjectId == twin.Id)) { c.ProjectId = p.Id; store.Save(c); }
                            projects.Remove(twin);
                        }
                        projects.Add(p);
                    }
                ProjectsChanged();
            })) { AnyPlace = demo };
        engine.Blocked = sync.Blocked;

        app.MapGet("/api/state", () =>
        {
            lock (gate)
                return Results.Text(Json.Write(new
                {
                    demo, hasOffice, open = Interlocked.Exchange(ref openProject, null), accounts = accounts.All, projects, settings = accounts.Settings, models = accounts.CatalogsCopy(),
                    providers = accounts.Providers.Values.Select(p => new { p.Id, p.Name, p.MultipleAccounts, install = installer.State(p.Id), console = p.LoginNeedsConsole, installed = p.FindExecutable(accounts.Settings) != null }),
                    conversations = conversations.Values.Select(Summary).ToList(), connections = connections.View(), schedules = schedules.All, sync = sync.View(),
                }), "application/json");
        });
        app.MapGet("/api/stream", ctx => Stream(ctx, (ui.Subscribe(() => [new { type = "hello" }]), ui, ""), (feed.SubscribeWithSnapshot(), feed, "event: activity\n")));
        app.MapGet("/events", ctx => Stream(ctx, (feed.SubscribeWithSnapshot(), feed, "")));

        app.MapPost("/api/accounts", async (AddAccount b) =>
        {
            var (a, known) = b.Existing ? await accounts.AddExistingAsync(b.Provider, b.Label) : (accounts.Add(b.Provider, b.Label, false), false);
            if (!known) _ = b.Existing || demo ? accounts.RefreshAsync(a.Id) : accounts.LoginAsync(a.Id);
            return Results.Text(Json.Write(new { id = a.Id, known }), "application/json");
        });
        app.MapPost("/api/accounts/{id}/login", (string id) => { accounts.Get(id); _ = accounts.LoginAsync(id); });
        app.MapPost("/api/accounts/{id}/restart-login", (string id) => accounts.RestartLogin(id));
        app.MapPost("/api/accounts/{id}/cancel-login", (string id) => accounts.CancelLogin(id));
        app.MapPost("/api/accounts/{id}/refresh", (string id) => accounts.RefreshAsync(id));
        app.MapPost("/api/accounts/{id}/merge", (string id) => engine.AnyRunning ? throw new UserError(I18n.T("Çalışma sürerken hesap kaldırılamaz.")) : accounts.MergeAsync(id));
        app.MapPatch("/api/accounts/{id}", (string id, PatchAccount b) =>
        {
            if (b.Label != null) accounts.Rename(id, b.Label);
            if (b.Active is { } on) accounts.SetActive(id, on);
        });
        app.MapDelete("/api/accounts/{id}", (string id) => engine.AnyRunning ? throw new UserError(I18n.T("Çalışma sürerken hesap kaldırılamaz.")) : accounts.RemoveAsync(id));

        app.MapPost("/api/projects/pick", async () => await PickAsync(w => w.PickFolderAsync()) is { } path ? Results.Text(Json.Write(AddFolder(path)), "application/json") : Results.NoContent());
        app.MapPost("/api/projects", (AddProject b) => Results.Text(Json.Write(AddFolder(b.Path)), "application/json"));
        app.MapPost("/api/projects/{id}/open", (string id) => { var opened = Windows.WatchExplorer(); Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { Proj(id).Path } })?.Dispose(); opened(); });
        app.MapDelete("/api/projects/{id}", (string id) =>
        {
            var p = Proj(id);
            lock (gate)
            {
                if (conversations.Values.Any(c => c.ProjectId == id && (c.Busy || engine.Asking(c.Id)))) throw new UserError(I18n.T("Bu projede çalışma sürüyor."));
                foreach (var c in conversations.Values.Where(c => c.ProjectId == id).ToList()) { conversations.Remove(c.Id); store.DeleteConversation(c); }
                projects.Remove(p);
            }
            schedules.Remove(s => s.ProjectId == id);
            terminals.CloseAll(id);
            ProjectsChanged();
            engine.Snapshots.Delete(p);
        });

        app.MapPost("/api/conversations", (NewConversation b) =>
        {
            if (sync.Blocked(b.ProjectId) is { } why) throw new UserError(why);
            return NewChat(b.ProjectId).Id;
        });
        app.MapGet("/api/conversations/{id}", (string id) => { var c = Conv(id); store.RestoreModels(c); lock (c.Gate) return Results.Text(Json.Write(c), "application/json"); });
        app.MapGet("/api/search", (string q) =>
        {
            List<Project> ps; List<Conversation> cs;
            lock (gate) (ps, cs) = ([.. projects], [.. conversations.Values]);
            return Results.Text(Json.Write(Search.Find(q, ps, cs)), "application/json");
        });
        app.MapPatch("/api/conversations/{id}", (string id, NewTitle b) =>
        {
            var c = Conv(id);
            if (sync.Blocked(c.ProjectId) is { } why) throw new UserError(why);
            if (b.Title.Trim() is not { Length: > 0 and <= 200 } title) throw new UserError(I18n.T("Sohbete bir ad verin."));
            lock (c.Gate) c.Title = title;
            store.Save(c);
            ui.Publish(new { type = "status", conversationId = id, status = c.Status, title, updatedAt = c.UpdatedAt, run = c.Runs.LastOrDefault() });
        });
        app.MapDelete("/api/conversations/{id}", (string id) =>
        {
            var c = Conv(id);
            if (sync.Blocked(c.ProjectId) is { } why) throw new UserError(why);
            if (c.Busy || engine.Asking(id)) throw new UserError(I18n.T("Çalışan bir sohbet silinemez. Önce durdurun."));
            lock (gate) conversations.Remove(id);
            store.DeleteConversation(c);
            ui.Publish(new { type = "conversation.removed", id });
        });
        app.MapPost("/api/conversations/{id}/messages", (string id, NewMessage b) => 
        {
            var c = Conv(id);
            if (b.To is { Length: > 0 } to) return engine.Ask(c, Proj(c.ProjectId), b.Text, to, b.AgentId, b.Files);
            engine.Send(c, Proj(c.ProjectId), b.Text, b.Mode ?? "team", files: b.Files);
            return "";
        });
        app.MapPost("/api/speed", (Speed b) =>
        {
            accounts.Settings.Fast = b.Fast;
            accounts.SaveSettings(accounts.Settings);
            return Results.Text(Json.Write(new { told = b.Fast ? engine.Hurry() : 0 }), "application/json");
        });
        app.MapPost("/api/attachments", async (HttpContext ctx, string name) =>
        {
            ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = Attachments.MaxSize;
            if (ctx.Request.ContentLength > Attachments.MaxSize) throw new UserError(I18n.T("Bir dosya en çok {0} MB olabilir.", Attachments.MaxSize >> 20));
            return Results.Text(Json.Write(await store.Attachments.AddAsync(name, ctx.Request.Body, ctx.RequestAborted)), "application/json");
        });
        app.MapDelete("/api/attachments/{id}", (string id) => store.Attachments.Discard(id));
        app.MapGet("/api/attachments/{conversation}/{id}", (string conversation, string id) =>
            store.Attachments.Find(conversation, id) is { } full && Attachments.IsImage(full) ? Results.File(full, ProjectFiles.Types[Path.GetExtension(full)]) : Results.NotFound());
        app.MapPost("/api/attachments/{conversation}/{id}/reveal", (string conversation, string id) =>
        {
            if (store.Attachments.Find(conversation, id) is not { } full) throw new UserError(I18n.T("Dosya bulunamadı."));
            Reveal(full);
        });
        app.MapPost("/api/conversations/{id}/resume", (string id) => { var c = Conv(id); engine.Resume(c, Proj(c.ProjectId)); });
        app.MapPost("/api/conversations/{id}/stop", (string id) => engine.Stop(id));
        app.MapPost("/api/conversations/{id}/decide", (string id, Decision b) => engine.Decide(id, b.Ok, b.Feedback ?? ""));
        app.MapPost("/api/conversations/{id}/answer", (string id, NewAnswer b) => { var c = Conv(id); engine.Answer(c, Proj(c.ProjectId), b.MessageId, b.Text ?? ""); });
        app.MapPatch("/api/conversations/{id}/tasks/{taskId}", (string id, string taskId, EditTask b) => engine.EditTask(id, taskId, b.Provider, b.Tier, b.Model, b.Effort));
        app.MapGet("/api/conversations/{id}/diff", async (string id, string message, string path) => { var c = Conv(id); return Results.Text(Json.Write(new { diff = await engine.DiffAsync(c, Proj(c.ProjectId), message, path) }), "application/json"); });
        app.MapPost("/api/conversations/{id}/apply", async (string id, Apply b) => { var c = Conv(id); return Results.Text(Json.Write(new { skipped = await engine.ApplyChangesAsync(c, Proj(c.ProjectId), b.MessageId, b.Paths, b.Undo) }), "application/json"); });
        app.MapGet("/api/logs/{agentId}", (string agentId) => Results.Text(Json.Write(store.ReadLog(agentId)), "application/json"));
        app.MapGet("/api/providers/{id}/session", async (string id) => { var who = await accounts.OfferSessionAsync(id); return Results.Text(Json.Write(new { found = who != null, email = who?.Email }), "application/json"); });
        app.MapPost("/api/providers/{id}/install", (string id) => { _ = installer.RunAsync(id); });
        app.MapPost("/api/providers/{id}/cancel-install", (string id) => installer.Cancel(id));
        app.MapPost("/api/providers/{id}/pick", async (string id) =>
        {
            if (!accounts.Providers.TryGetValue(id, out var p)) throw new UserError(I18n.T("Bilinmeyen sağlayıcı."));
            if (await PickAsync(w => w.PickProgramAsync(p.Name)) is not { } path) return;
            accounts.Settings.CliPath[id] = path;
            accounts.SaveSettings(accounts.Settings);
        });
        // ---- other PCs ----
        app.MapPut("/api/sync", (Connect b) => sync.ConnectAsync(b.Url, b.Name));
        app.MapPut("/api/sync/projects/{id}/hidden", (string id, Hide b) => sync.Hide(id, b.Hidden));
        app.MapPatch("/api/sync", (PcName b) => sync.Rename(b.Name));
        app.MapDelete("/api/sync", () => sync.DisconnectAsync());
        app.MapPost("/api/sync/now", () => sync.NowAsync());
        app.MapPost("/api/projects/{id}/hand-over", async (string id, HandOver b) => Results.Text(Json.Write(new { left = await sync.HandOverAsync(id, b.Repo, b.AllowPublic) }), "application/json"));
        app.MapPost("/api/projects/{id}/take", async (string id, Take b) => Results.Text(Json.Write(new { kept = await sync.TakeAsync(id, b.Force) }), "application/json"));
        app.MapPost("/api/sync/pick", async () => await PickAsync(w => w.PickFolderAsync()) is { } path ? Results.Text(Json.Write(new { path }), "application/json") : Results.NoContent());
        app.MapPost("/api/sync/projects/{id}", async (string id, Fetch b) =>
        {
            var (p, kept) = await sync.GetAsync(id, b.Path);
            return Results.Text(Json.Write(new { p.Id, kept }), "application/json");
        });
        // ---- the project's own repository ----
        var repo = new Repo { AnyPlace = demo };
        app.MapGet("/api/projects/{id}/git", async (string id, bool? look) => Results.Text(Json.Write(await repo.StateAsync(Proj(id).Path, look == true)), "application/json"));
        app.MapGet("/api/projects/{id}/git/diff", async (string id, string path, string? commit) => Results.Text(Json.Write(new { diff = commit is null ? await repo.DiffAsync(Proj(id).Path, path) : await repo.DiffAsync(Proj(id).Path, path, commit) }), "application/json"));
        app.MapGet("/api/projects/{id}/git/log", async (string id, int? count) => Results.Text(Json.Write(await repo.LogAsync(Proj(id).Path, count ?? 30)), "application/json"));
        app.MapGet("/api/projects/{id}/git/commit", async (string id, string hash) => Results.Text(Json.Write(await repo.FilesAsync(Proj(id).Path, hash)), "application/json"));
        app.MapGet("/api/projects/{id}/git/branch", async (string id, string name, string? path) => Results.Text(path is null ? Json.Write(await repo.BranchFilesAsync(Proj(id).Path, name)) : Json.Write(new { diff = await repo.BranchDiffAsync(Proj(id).Path, name, path) }), "application/json"));
        app.MapPost("/api/projects/{id}/git/message", async (string id, Git b, CancellationToken ct) =>
        {
            var p = Proj(id);
            var (changes, recent) = await repo.DescribeAsync(p.Path, b.Files ?? []);
            return Results.Text(Json.Write(new { message = await engine.CommitMessageAsync(p, changes, recent, ct) }), "application/json");
        });
        app.MapPost("/api/projects/{id}/git/{what}", async (string id, string what, Git b) =>
        {
            var path = Proj(id).Path;
            if (sync.Blocked(id) is { } why) throw new UserError(why);
            // These change files under the hands of the agents.
            if (what is "connect" or "pull" or "sync" or "switch" or "merge")
                lock (gate) if (conversations.Values.Any(c => c.ProjectId == id && c.Status is "running" or "question")) throw new UserError(I18n.T("Ajanlar bu klasörde çalışıyor. Bitince ya da durdurunca yeniden deneyin."));
            await (what switch
            {
                "connect" => repo.ConnectAsync(path, b.Url ?? ""),
                "disconnect" => repo.DisconnectAsync(path),
                "commit" => repo.CommitAsync(path, b.Message ?? "", b.Files ?? [], b.Name, b.Email, b.Secrets, b.Except),
                "push" => repo.PushAsync(path),
                "pull" => repo.PullAsync(path, b.Name, b.Email),
                "sync" => repo.SyncAsync(path, b.Name, b.Email),
                "switch" => repo.SwitchAsync(path, b.Branch ?? "", b.Create),
                "merge" => repo.MergeAsync(path, b.Branch ?? "", b.Keep, b.Name, b.Email),
                _ => throw new UserError("?"),
            });
            return Results.Text(Json.Write(await repo.StateAsync(path, false)), "application/json");
        });
        // ---- the project's panel ----
        app.MapPatch("/api/projects/{id}", (string id, PatchProject b) =>
        {
            var p = Proj(id);
            if (sync.Blocked(id) is { } why) throw new UserError(why);
            if (b.Instructions is { } i) p.Instructions = i.Trim() is { Length: <= 20000 } t ? t : throw new UserError(I18n.T("Talimatlar en çok 20.000 karakter olabilir."));
            if (b.Pinned is { } pins) p.Pinned = [.. pins.Where(x => ProjectFiles.Resolve(p.Path, x) != null).Distinct().Take(50)];
            ProjectsChanged();
        });
        // One note at a time, because agents may add some meanwhile. An empty text removes the note.
        app.MapPut("/api/projects/{id}/memory", (string id, PutNote b) =>
        {
            var p = Proj(id);
            if (sync.Blocked(id) is { } why) throw new UserError(why);
            var text = b.Text.Trim();
            if (text.Length > TeamTools.MaxNote) throw new UserError(I18n.T("Bir not en çok {0} karakter olabilir.", TeamTools.MaxNote));
            lock (p.Views)
            {
                var at = p.Memory.FindIndex(n => n.Id == b.Id);
                if (text == "") p.Memory = [.. p.Memory.Where(n => n.Id != b.Id)];
                else if (at >= 0) p.Memory = [.. p.Memory.Select(n => n.Id == b.Id ? new MemoryNote { Id = n.Id, Text = text } : n)];
                else if (p.Memory.Count >= TeamTools.MaxNotes) throw new UserError(I18n.T("Hafıza dolu. Önce gerekmeyen notları silin."));
                else p.Memory = [.. p.Memory, new MemoryNote { Text = text }];
            }
            ProjectsChanged();
            return Results.Text(Json.Write(p.Memory), "application/json");
        });
        app.MapGet("/api/projects/{id}/usage", (string id, string? chat) =>
        {
            List<Conversation> chats;
            lock (gate) chats = [.. conversations.Values.Where(c => c.ProjectId == id && (chat is null || c.Id == chat))];
            return Results.Text(Json.Write(UsageReport.Of(store, Proj(id), chats, chat != null)), "application/json");
        });
        app.MapGet("/api/projects/{id}/files", (string id, string? path, string? q) => { var p = Proj(id); return Results.Text(Json.Write(string.IsNullOrWhiteSpace(q) ? ProjectFiles.List(p.Path, path ?? "") : ProjectFiles.Search(p.Path, q.Trim())), "application/json"); });
        // Pictures and films that the chat shows: from the project or from the chat's own files.
        app.MapGet("/api/projects/{id}/media", (string id, string path, string? conv) =>
        {
            var full = ProjectFiles.Resolve(Proj(id).Path, path);
            if ((full is null || !File.Exists(full)) && !string.IsNullOrEmpty(conv)) full = ProjectFiles.Resolve(store.Attachments.Folder(conv), path);
            var type = Path.GetExtension(path).ToLowerInvariant() switch { ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif", ".webp" => "image/webp", ".mp4" => "video/mp4", ".webm" => "video/webm", _ => null };
            return full is null || type is null || !File.Exists(full) ? Results.NotFound() : Results.File(full, type, enableRangeProcessing: true);
        });
        app.MapPost("/api/projects/{id}/reveal", (string id, Show b) =>
        {
            if (ProjectFiles.Resolve(Proj(id).Path, b.Path) is not { } full || !Path.Exists(full)) throw new UserError(I18n.T("Dosya bulunamadı."));
            // Only films and pictures are opened; anything that could run is shown in its folder.
            if (b.Open && File.Exists(full) && Path.GetExtension(full).ToLowerInvariant() is ".webm" or ".mp4" or ".gif" or ".png" or ".jpg" or ".jpeg" or ".webp" or ".pdf")
                Process.Start(new ProcessStartInfo(full) { UseShellExecute = true })?.Dispose();
            else Reveal(full);
        });
        app.MapGet("/api/projects/{id}/text", (string id, string path) =>
        {
            if (ProjectFiles.Resolve(Proj(id).Path, path) is not { } full || !File.Exists(full)) throw new UserError(I18n.T("Dosya bulunamadı."));
            var bytes = new byte[Math.Min(400_000, new FileInfo(full).Length)];
            using (var f = File.OpenRead(full)) f.ReadExactly(bytes);
            return Results.Text(Json.Write(new { text = bytes.Contains((byte)0) ? null : Encoding.UTF8.GetString(bytes) }), "application/json");
        });
        app.MapPost("/api/projects/{id}/view-key", (string id) =>
        {
            var p = Proj(id);
            var key = viewKeys.FirstOrDefault(k => k.Value == p).Key ?? Token();
            viewKeys[key] = p;
            return key;
        });
        app.MapPost("/api/projects/{id}/views", (string id, AddView b) =>
        {
            var p = Proj(id);
            if (ProjectFiles.Resolve(p.Path, b.Path) is not { } full || !File.Exists(full) || !ProjectFiles.Viewable(full)) throw new UserError(I18n.T("Bu dosya gösterilemiyor."));
            var v = new ProjectView { Path = Path.GetRelativePath(p.Path, full).Replace('\\', '/'), Title = ActivityFeed.Trim(b.Title is { Length: > 0 } t ? t : Path.GetFileNameWithoutExtension(full), 60) };
            lock (p.Views) { p.Views.RemoveAll(x => x.Path.Equals(v.Path, StringComparison.OrdinalIgnoreCase)); p.Views.Insert(0, v); }
            ProjectsChanged();
        });
        app.MapDelete("/api/projects/{id}/views/{viewId}", (string id, string viewId) => { var p = Proj(id); lock (p.Views) p.Views.RemoveAll(v => v.Id == viewId); ProjectsChanged(); });

        app.MapPut("/api/schedules", (Schedule s) => { Proj(s.ProjectId); schedules.Put(s); });
        app.MapDelete("/api/schedules/{id}", (string id) => schedules.Remove(s => s.Id == id));
        app.MapPost("/api/schedules/{id}/run", (string id) =>
        {
            var s = schedules.All.Find(s => s.Id == id) ?? throw new UserError(I18n.T("Zamanlama bulunamadı."));
            if (!schedules.Run(s, DateTimeOffset.UtcNow)) throw new UserError(I18n.T("Şimdi başlatılamadı. Projede başka bir çalışma sürüyor olabilir."));
            return s.LastConversationId;
        });

        app.MapPost("/api/connections", (AddConnection b) => connections.AddAsync(b.Name ?? "", b.Target, b.Key));
        app.MapPost("/api/connections/refresh", () => connections.RefreshAsync());
        app.MapPatch("/api/connections/{id}", (string id, PatchConnection b) => connections.SetAsync(id, b.Enabled, b.Trusted));
        app.MapDelete("/api/connections/{id}", (string id) => connections.DeleteAsync(id));
        app.MapPost("/api/browser/show", () => browser.Show());

        app.MapGet("/api/terminals", () => Results.Text(Json.Write(terminals.All), "application/json"));
        app.MapPost("/api/projects/{id}/terminals", (string id) => { var p = Proj(id); return new { terminals.Open(p.Id, p.Path).Id }; });
        app.MapGet("/api/terminals/{id}", (string id) => { var (text, at) = Term(id).Shown; return Results.Text(Json.Write(new { text, at }), "application/json"); });
        app.MapPost("/api/terminals/{id}/keys", (string id, Keys b) => Term(id).Type(b.Text ?? "", true));
        app.MapPost("/api/terminals/{id}/size", (string id, Size b) => Term(id).Resize(b.Columns, b.Rows));
        app.MapDelete("/api/terminals/{id}", (string id) => terminals.Close(id));
        Terminal Term(string id) => terminals.Find(id) ?? throw new UserError(I18n.T("Bu terminal kapanmış."));

        app.MapPut("/api/settings", (Settings s) => accounts.SaveSettings(s));

        app.Start();
        origin = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        string OpenUrl() { var n = Token(); lock (nonces) nonces.Add(n); return $"{origin}/open?k={n}"; }

        if (demo)
        {
            foreach (var p in providers.Where(p => accounts.All.All(a => a.Provider != p.Id))) accounts.Add(p.Id, null, false);
        }
        tools.Url = origin + "/mcp";
        // The demo can show how a permission looks: it is asked for when the request mentions one. The same goes for a password in the terminal.
        if (demo) foreach (var p in providers.OfType<DemoProvider>()) p.OnWork = async r =>
        {
            if (!r.Prompt.Contains("(t2)") || r.Tools is not { } t || tools.Find(t.Token) is not { } s) return;
            async Task<string> Call(string name, object args) => (await tools.HandleAsync(s, System.Text.Json.JsonSerializer.SerializeToElement(new { id = 1, method = "tools/call", @params = new { name, arguments = args } }), default))!["result"]!["content"]![0]!["text"]!.GetValue<string>();
            if (DemoProvider.Secret)
            {
                var shown = await Call("terminal_run", new { command = "$p = Read-Host 'deploy@example.com password' -AsSecureString; 'OK'", title = "ssh", wait = 20, keep = false });
                await Call("terminal_ask_user", new { terminal = shown.Split(' ')[1].TrimEnd('.'), what = "deploy@example.com" });
            }
            if (DemoProvider.Permission)
                await s.Ask(I18n.T("{0} sayfasında {1} seçilecek ({2}).", "example.com", "**Buy now**", I18n.T("ödeme ya da satın alma")), [new("yes", I18n.T("İzin ver")), new("no", I18n.T("Reddet"))]);
        };
        _ = accounts.RefreshAllAsync();
        _ = Task.Run(async () => { try { await connections.RefreshAsync(); } catch (Exception e) { ui.Publish(new { type = "toast", text = I18n.T("Bağlantılar okunamadı:") + " " + e.Message }); } });
        using var clock = new System.Threading.Timer(_ => { try { schedules.Tick(DateTimeOffset.UtcNow); } catch (Exception e) { ui.Publish(new { type = "toast", text = I18n.T("Zamanlanmış iş başlatılamadı:") + " " + e.Message }); } }, null, TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(20));
        // While somebody looks or something runs, other PCs hear of it within a minute.
        var ticks = 0;
        using var syncing = new System.Threading.Timer(_ => { if (ui.Count > 0 || engine.AnyRunning || ticks++ % 10 == 0) _ = sync.TickAsync(); }, null, TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(1));
        // Quotas also change through use outside this app. Reading them costs nothing.
        using var refresh = new System.Threading.Timer(_ => { if (ui.Count > 0) _ = accounts.RefreshAllAsync(); }, null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));

        // Once a day, while no agent works, the CLIs look for a newer version of themselves.
        var looked = store.Load<Dictionary<string, DateTimeOffset>>("updates");
        using var updates = new System.Threading.Timer(_ =>
        {
            if (demo || engine.AnyRunning || installer.AnyRunning || looked.GetValueOrDefault("tools") > DateTimeOffset.UtcNow.AddDays(-1)) return;
            looked["tools"] = DateTimeOffset.UtcNow;
            store.Save("updates", looked);
            _ = Task.Run(async () => { await installer.UpdateAsync(); await accounts.RefreshAllAsync(); });
        }, null, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10));

        browser.Panel = message => window?.ToBrowser(message) == true;

        Task<string?> PickAsync(Func<AppWindow, Task<string?>> show) => window is { } w ? show(w) : Task.FromResult<string?>(null);

        if (headless)
        {
            File.WriteAllText(Path.Combine(data, "url.txt"), OpenUrl());
            app.WaitForShutdown();
            browser.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
            return;
        }

        using var tray = new NotifyIcon { Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "app.ico")), Text = "Multi-Agent Orchestrator", Visible = true };
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        var again = false;
        void OpenWindow()
        {
            var request = Path.Combine(data, "open-project.txt");
            if (File.Exists(request))
            {
                var id = File.ReadAllText(request).Trim();
                File.Delete(request);
                lock (gate)
                    if (projects.Find(p => p.Id == id) is { } p) { p.UsedAt = DateTimeOffset.UtcNow; store.Save("projects", projects); openProject = id; }
                if (window != null && openProject != null) ui.Publish(new { type = "open" });
            }
            if (window is null)
            {
                window = new AppWindow(data, OpenUrl, origin, appId, startArguments, url => { var opened = Windows.WatchBrowser(); Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); opened(); });
                window.Browser = browser.FromPanel;
                window.Closed += lost => { window = null; browser.PanelGone(); if (lost || again) OpenWindow(); };
                again = false;
            }
            // Its program is still putting its files away. The next window opens right after that.
            if (window.Closing) again = true; else window.Front();
        }
        var asking = false;
        var opened = DateTimeOffset.UtcNow;
        // Only what was worked on since the app was opened, and never a long wait: this must not keep anyone from leaving.
        List<string> Unsent()
        {
            List<string> ids;
            lock (gate) ids = [.. conversations.Values.Where(c => c.UpdatedAt > opened).Select(c => c.ProjectId).Distinct()];
            if (ids.Count == 0) return [];
            try { var check = Task.Run(() => sync.UnsentAsync(ids)); return check.Wait(TimeSpan.FromSeconds(4)) ? check.Result : []; }
            catch (AggregateException) { return []; }
        }
        void Quit()
        {
            if (asking) return;
            if (engine.AnyRunning || installer.AnyRunning)
            {
                asking = true;
                try { if (!ConfirmQuit(engine.AnyRunning)) return; }
                finally { asking = false; }
            }
            else if (Unsent() is { Count: > 0 } unsent)
            {
                asking = true;
                try { if (!ConfirmUnsent(unsent)) return; }
                finally { asking = false; }
            }
            Application.Exit();
        }
        tray.ContextMenuStrip = new ContextMenuStrip();
        tray.ContextMenuStrip.Items.Add(I18n.T("Aç"), null, (_, _) => OpenWindow());
        tray.ContextMenuStrip.Items.Add(I18n.T("Çık"), null, (_, _) => Quit());
        tray.ContextMenuStrip.Opening += (_, _) =>
        {
            tray.ContextMenuStrip.Items[0].Text = I18n.T("Aç");
            tray.ContextMenuStrip.Items[1].Text = I18n.T("Çık");
        };
        tray.DoubleClick += (_, _) => OpenWindow();
        AppWindow.ImportLook(data, () => OpenUrl() + "&look");
        var recent = new RecentProjects(startArguments);
        OpenWindow();

        var told = false;
        using var timer = new System.Windows.Forms.Timer { Interval = 1000 };
        timer.Tick += (_, _) =>
        {
            if (quit.WaitOne(0)) { Quit(); return; }
            if (show.WaitOne(0)) OpenWindow();
            // A training or another long command can go on in a terminal after the agent that started it has finished.
            Windows.KeepAwake(engine.Working || installer.AnyRunning || terminals.All.Any(t => t.Running));
            lock (gate) recent.Show(projects.OrderByDescending(p => conversations.Values.Where(c => c.ProjectId == p.Id).Select(c => (DateTimeOffset?)c.UpdatedAt).Append(p.UsedAt).Max() ?? DateTimeOffset.MinValue));
            if (window != null) { told = false; return; }
            // Closing the window never ends the app; only the exit of the tray icon does. Work that goes on is announced.
            if (!engine.AnyRunning && !installer.AnyRunning && !schedules.Any) return;
            if (!told) { told = true; tray.ShowBalloonTip(5000, engine.AnyRunning ? I18n.T("Ajanlar çalışmaya devam ediyor") : installer.AnyRunning ? I18n.T("Kurulum sürüyor") : I18n.T("Zamanlanmış işler için açık kalıyor"), I18n.T("Pencereyi açmak için simgeye çift tıklayın. Kapatmak için sağ tıklayıp Çık'ı seçin."), ToolTipIcon.Info); }
        };
        timer.Start();
        Application.Run();
        tray.Visible = false;
        window?.Close();
        engine.StopAllAsync().Wait(TimeSpan.FromSeconds(6));
        sync.TickAsync(wait: true).Wait(TimeSpan.FromSeconds(15));
        browser.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
        app.StopAsync().Wait(TimeSpan.FromSeconds(3));
    }

    sealed class SyncHost(Func<List<Project>> projects, Func<string, List<Conversation>> chats, Func<string, bool> busy, Func<string, Task> stop, Action<Conversation> put, Action<Conversation> remove, Action<Project> add) : ISyncHost
    {
        public List<Project> Projects() => projects();
        public List<Conversation> Chats(string projectId) => chats(projectId);
        public bool Busy(string projectId) => busy(projectId);
        public Task StopAsync(string projectId) => stop(projectId);
        public void Put(Conversation chat) => put(chat);
        public void Remove(Conversation chat) => remove(chat);
        public void Put(Project project) => add(project);
    }

    /// <summary>Collects the MCP servers that the tools on this PC already have.</summary>
    static async Task<List<Connection>> FindServersAsync(AccountService accounts, CancellationToken ct)
    {
        var list = Connections.FromClaude(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json"), "claude")
            .Concat(Connections.FromClaude(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Claude", "claude_desktop_config.json"), "desktop")).ToList();
        if (accounts.Providers.GetValueOrDefault("codex") is CodexProvider codex && codex.FindExecutable(accounts.Settings) != null)
            try { list.AddRange(Connections.FromCodex(await codex.ListServersAsync(new Account { Provider = "codex" }, accounts.Settings, ct))); }
            catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException) { }
        return list;
    }

    static async Task ToolsAsync(HttpContext ctx, TeamTools tools, string origin)
    {
        // A web page could reach this address too, but it always sends its origin.
        if (ctx.Request.Headers.Origin.ToString() is { Length: > 0 } from && from != origin) { ctx.Response.StatusCode = 403; return; }
        var given = ctx.Request.Headers.Authorization.ToString();
        if (tools.Find(given.StartsWith("Bearer ") ? given[7..] : null) is not { } session) { ctx.Response.StatusCode = 401; return; }
        if (ctx.Request.Method != "POST") { ctx.Response.StatusCode = 405; return; }
        System.Text.Json.JsonElement m;
        try { using var d = await System.Text.Json.JsonDocument.ParseAsync(ctx.Request.Body, default, ctx.RequestAborted); m = d.RootElement.Clone(); }
        catch (System.Text.Json.JsonException) { ctx.Response.StatusCode = 400; return; }
        try
        {
            if (ctx.Request.Path == "/mcp/before")
            {
                // The answer may take the user hours. Blanks before the JSON keep the connection open.
                ctx.Response.ContentType = "application/json";
                var decision = TeamTools.BeforeToolAsync(session, m);
                while (await Task.WhenAny(decision, Task.Delay(TimeSpan.FromSeconds(10), ctx.RequestAborted)) != decision)
                {
                    ctx.RequestAborted.ThrowIfCancellationRequested();
                    await ctx.Response.WriteAsync(" ", ctx.RequestAborted);
                    await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
                }
                await ctx.Response.WriteAsync((await decision).ToJsonString(), ctx.RequestAborted);
                return;
            }
            if (m.Str("method") != "tools/call")
            {
                if (await tools.HandleAsync(session, m, ctx.RequestAborted) is not { } answer) { ctx.Response.StatusCode = 202; return; }
                ctx.Response.ContentType = "application/json";
                await ctx.Response.WriteAsync(answer.ToJsonString(), ctx.RequestAborted);
                return;
            }
            // A call can wait hours for the user. Regular signs of life keep the connection open.
            ctx.Response.ContentType = "text/event-stream";
            var work = tools.HandleAsync(session, m, ctx.RequestAborted);
            while (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(10), ctx.RequestAborted)) != work)
            {
                ctx.RequestAborted.ThrowIfCancellationRequested();
                await ctx.Response.WriteAsync(": waiting\n\n", ctx.RequestAborted);
                await ctx.Response.Body.FlushAsync(ctx.RequestAborted);
            }
            await ctx.Response.WriteAsync($"event: message\ndata: {(await work)!.ToJsonString()}\n\n", ctx.RequestAborted);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Serves a project file for the panel. It is shown in a sandbox: no access to the app, to other sites or to the network.</summary>
    static async Task ViewAsync(HttpContext ctx, PathString rest, System.Collections.Concurrent.ConcurrentDictionary<string, Project> keys, string origin)
    {
        var parts = rest.Value!.TrimStart('/').Split('/', 2);
        if (ctx.Request.Method != "GET" || parts.Length < 2 || !keys.TryGetValue(parts[0], out var p) || ProjectFiles.Resolve(p.Path, parts[1]) is not { } full || !File.Exists(full)
            || !ProjectFiles.Types.TryGetValue(Path.GetExtension(full), out var type)) { ctx.Response.StatusCode = 404; return; }
        var own = $"{origin}/view/{parts[0]}/";
        ctx.Response.Headers.ContentSecurityPolicy = $"sandbox allow-scripts; default-src 'none'; script-src 'unsafe-inline' {own}; style-src 'unsafe-inline' {own}; img-src data: blob: {own}; font-src data: {own}; form-action 'none'; base-uri 'none'; frame-ancestors {origin}";
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers.XContentTypeOptions = "nosniff";
        ctx.Response.ContentType = type;
        await ctx.Response.SendFileAsync(full, ctx.RequestAborted);
    }

    static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(24));

    /// <summary>Sends one or more hubs over a single connection: a browser allows only six per address, across all windows.</summary>
    static async Task Stream(HttpContext ctx, params ((Guid Id, System.Threading.Channels.ChannelReader<string> Reader) Sub, Hub Hub, string Prefix)[] sources)
    {
        ctx.Response.ContentType = "text/event-stream";
        using var turn = new SemaphoreSlim(1);
        var ct = ctx.RequestAborted;
        async Task Pump(System.Threading.Channels.ChannelReader<string> reader, string prefix)
        {
            await foreach (var json in reader.ReadAllAsync(ct))
            {
                await turn.WaitAsync(ct);
                try
                {
                    await ctx.Response.WriteAsync($"{prefix}data: {json}\n\n", ct);
                    await ctx.Response.Body.FlushAsync(ct);
                }
                finally { turn.Release(); }
            }
        }
        try { await Task.WhenAll(sources.Select(s => Pump(s.Sub.Reader, s.Prefix))); }
        catch (OperationCanceledException) { }
        finally { foreach (var s in sources) s.Hub.Unsubscribe(s.Sub.Id); }
    }

    static void Reveal(string file)
    {
        var opened = Windows.WatchExplorer();
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\""))?.Dispose();
        opened();
    }

    static bool ConfirmQuit(bool agents) => ConfirmQuit(agents ? I18n.T("Ajanlar hâlâ çalışıyor. Yine de çıkılsın mı?") : I18n.T("Kurulum sürüyor. Yine de çıkılsın mı?"), agents ? I18n.T("Çıkarsanız süren işler durur.") : I18n.T("Çıkarsanız kurulum iptal edilir."));
    static bool ConfirmUnsent(List<string> projects) => ConfirmQuit(I18n.T("Son dosyalar gönderilmedi. Yine de çıkılsın mı?"),
        I18n.T("{0}: Sohbetler eşitlenir, dosyalar kendiliğinden gitmez. Öbür bilgisayarda sürdürecekseniz önce projede \"Öbür bilgisayara gönder\" düğmesine basın.", string.Join(", ", projects)));
    static bool ConfirmQuit(string heading, string text)
    {
        var exit = new TaskDialogButton(I18n.T("Çık"));
        var stay = new TaskDialogButton(I18n.T("Vazgeç"));
        var page = new TaskDialogPage
        {
            Caption = "Multi-Agent Orchestrator", Icon = TaskDialogIcon.Warning, AllowCancel = true,
            Heading = heading,
            Text = text,
            Buttons = { exit, stay }, DefaultButton = stay,
        };
        Windows.RaiseDialog();
        return TaskDialog.ShowDialog(page) == exit;
    }
}
