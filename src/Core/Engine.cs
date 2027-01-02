using System.Collections.Concurrent;
using System.Text.Json;
using Orchestrator.Core.Providers;
using Orchestrator.Core.Tools;

namespace Orchestrator.Core;

/// <summary>Turns a user message into: proposals, debate, plan, approval, parallel work, cross-review.</summary>
public class Engine(Store store, AccountService accounts, ActivityFeed feed, Hub ui)
{
    readonly ConcurrentDictionary<string, Run> _runs = new();
    readonly ConcurrentDictionary<string, byte> _busyProjects = new();
    readonly ConcurrentDictionary<Guid, (string AccountId, string Size)> _load = new();
    // Pulsed when a task ends or a quota changes, so that waiting schedulers look again.
    volatile TaskCompletionSource _pulse = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Snapshots Snapshots { get; } = new(Path.Combine(store.Root, "snapshots"));
    /// <summary>Longest single sleep while waiting for a quota; bounds the effect of clock changes and PC sleep.</summary>
    public TimeSpan MaxWait { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>The browser, the connections and the project tools. Null in tests that need none.</summary>
    public TeamTools? Tools { get; set; }
    public Action<Project>? ProjectChanged { get; init; }
    /// <summary>Plans recurring work that the user asked for in the chat.</summary>
    public Action<Schedule>? ScheduleAdded { get; init; }

    readonly ConcurrentDictionary<string, (string ConversationId, CancellationTokenSource Cts)> _asks = new();
    public bool AnyRunning => !_runs.IsEmpty || !_asks.IsEmpty;
    /// <summary>False while everything waits for the user, so that the PC may sleep then.</summary>
    public bool Working => !_asks.IsEmpty || _runs.Values.Any(r => r.Conv.Status == "running" || r.PlanMessage?.Plan?.Tasks.Any(t => t.Status == "running") == true);
    public bool Asking(string conversationId) => _asks.Values.Any(a => a.ConversationId == conversationId);
    Settings S => accounts.Settings;

    sealed class Lead(string agentId, string name, Account account)
    {
        public string AgentId => agentId;
        public string Name => name;
        /// <summary>The account in use when it was last asked.</summary>
        public Account Account = account;
        public string? Session;
        public string Position = "";
        /// <summary>How many of the run's notes this lead has been told.</summary>
        public int Seen;
        public bool Out;
        /// <summary>Its session already holds the chat up to this run. A session from an earlier run is told what is new first.</summary>
        public bool Told;
        /// <summary>The session of an earlier run that it goes on with.</summary>
        public LeadSession? Earlier;
    }

    sealed class Run(Conversation conv, Project project)
    {
        public string Id { get; } = NewId.Short();
        public Conversation Conv => conv;
        public ConcurrentDictionary<string, (string? Model, string? Effort, string Account, bool Fast)> Invocations { get; } = new();
        public Project Project => project;
        public CancellationTokenSource Cts { get; } = new();
        public CancellationToken Ct => Cts.Token;
        public TaskCompletionSource<(bool Ok, string Feedback)>? Approval;
        public List<Lead> Leads = [];
        public string Request = "";
        /// <summary>How many messages the chat had when the request came, and when that was.</summary>
        public int Before;
        public DateTimeOffset AskedAt = DateTimeOffset.UtcNow;
        /// <summary>A small job that a lead described completely, so that it needs no debate.</summary>
        public (Lead By, Plan Plan)? Small;
        public int Helpers;

        // The fields below are guarded by locking the run. Lock order: run, then conversation.
        /// <summary>talk: messages become notes for the leads. build: a lead sorts them into the running plan.</summary>
        public string Phase = "talk";
        public bool Closed;
        /// <summary>User messages and answers since the request, and how many of them the outcome covers.</summary>
        public readonly List<string> Notes = [];
        public int Handled;
        /// <summary>What happened in the team during the build, for agents that could not be told at that moment.</summary>
        public readonly ConcurrentQueue<string> News = new();
        /// <summary>How many messages each agent has sent to others.</summary>
        public readonly ConcurrentDictionary<string, int> Told = new();
        /// <summary>The other chats of the project. Read once.</summary>
        public string? Others;
        /// <summary>User messages sent during the build.</summary>
        public readonly List<string> Later = [];
        public int Triaging;
        public Task Triage = Task.CompletedTask;
        public readonly Dictionary<string, TokenUsage> Usage = [];

        public ChatMessage? PlanMessage;
        public readonly ConcurrentDictionary<string, TaskCompletionSource<string>> Asked = new();
        public readonly ConcurrentDictionary<string, Steering> Steer = new();
        public readonly ConcurrentDictionary<string, CancellationTokenSource> TaskCts = new();
        /// <summary>Tasks that an idle agent has looked at, and whether one is looking now.</summary>
        public readonly HashSet<string> Split = [];
        public volatile bool Helping;
        /// <summary>Attempts ("task/attempt") that were told to hand over or to hurry.</summary>
        public readonly ConcurrentDictionary<string, byte> HandedOver = new(), Hurried = new();
        /// <summary>What the user allowed for the whole run.</summary>
        public readonly ConcurrentDictionary<string, byte> Allowed = new();
        /// <summary>The places outside the project that the agents may use.</summary>
        public required Folders Folders { get; init; }
        /// <summary>Nobody answered the last question about a step. Until the user is back, further such steps are left out at once.</summary>
        public volatile bool Away;
        /// <summary>Steps that were left out because nobody answered. Shown with the result.</summary>
        public readonly ConcurrentQueue<string> Skipped = new();
        /// <summary>Scheduled work that the user lets start without approving the plan.</summary>
        public bool Auto;

        /// <summary>What the agents of a plan are told of the user's words: the request, and what was written since.</summary>
        public string Words(Plan plan) { lock (this) return string.Join("\n", [plan.Request ?? Request, .. Later.TakeLast(30).Select(n => "Later, from the user: " + ActivityFeed.Trim(n, 1500))]); }
        public string FullRequest { get { lock (this) return string.Join("\n", [Request, .. Notes.Concat(Later).Select(n => "Later, from the user: " + n)]); } }
    }

    /// <summary>How long a question about a single step stays open before the step is left out.</summary>
    /// <summary>How long to wait before a provider that could not be reached is tried again, and when to give up.</summary>
    public TimeSpan OfflineWait { get; init; } = TimeSpan.FromMinutes(1);
    public TimeSpan OfflineLimit { get; init; } = TimeSpan.FromHours(6);
    public TimeSpan StepWait { get; set; } = TimeSpan.FromMinutes(10);

    Run NewRun(Conversation conv, Project project)
    {
        Run? run = null;
        return run = new Run(conv, project)
        {
            Folders = new(project.Path, () =>
            {
                lock (conv.Gate)
                    return string.Join('\n', [project.Instructions, run!.Request, .. conv.Messages.Where(m => m.Author == "user").Select(m => m.Text), .. conv.Messages.Where(m => m.Question is { Choices: null, Answer: not null }).Select(m => m.Question!.Answer!)]);
            },
            () => { lock (conv.Gate) return [.. conv.Folders]; },
            folder => { lock (conv.Gate) conv.Folders.Add(folder); store.Save(conv); }),
        };
    }

    sealed class RunFailed(string m) : Exception(m);

    // ---- entry points ----

    public void Send(Conversation conv, Project project, string text, string mode, bool auto = false, IReadOnlyCollection<string>? files = null)
    {
        text = text.Trim();
        if (text.Length == 0 && files is not { Count: > 0 }) throw new UserError(I18n.T("Mesaj boş."));
        if (!_runs.ContainsKey(conv.Id)) CheckStart(project); // Before the files leave the message box.
        text = store.Attachments.Attach(conv.Id, text, files ?? []);
        if (_runs.TryGetValue(conv.Id, out var live) && Interject(live, text)) return;
        var run = Begin(conv, project);
        run.Request = text;
        run.Auto = auto;
        lock (conv.Gate) if (conv.Messages.Count == 0 && conv.Title == Conversation.NewTitle) conv.Title = Title(conv, text);
        lock (conv.Gate) run.Before = conv.Messages.Count;
        Post(conv, FromUser(conv, text));
        run.AskedAt = DateTimeOffset.UtcNow;
        Launch(run, () => mode == "quick" ? QuickAsync(run) : TeamAsync(run));
    }

    /// <summary>What the user sees of a text that was put together for the agents.</summary>
    ChatMessage FromUser(Conversation c, string text)
    {
        var (own, files) = store.Attachments.Split(c.Id, text);
        return new() { Author = "user", Text = own, Files = files.Count > 0 ? files : null };
    }
    string Title(Conversation c, string text) => FromUser(c, text) is var m && m.Text != "" ? ActivityFeed.Trim(m.Text, 60) : ActivityFeed.Trim(m.Files![0].Name, 60);

    /// <summary>Puts a question to one member, on its own quota. It runs beside the work and does not touch it. Returns the question's id.</summary>
    public string Ask(Conversation conv, Project project, string text, string provider, string? agentId, IReadOnlyCollection<string>? files = null)
    {
        CheckOwner(project);
        text = text.Trim();
        if (text.Length == 0 && files is not { Count: > 0 }) throw new UserError(I18n.T("Mesaj boş."));
        if (!Directory.Exists(project.Path)) throw new UserError(I18n.T("Proje klasörü bulunamadı:") + " " + project.Path);
        var account = accounts.ActiveReady().Find(a => a.Provider == provider) ?? throw new UserError(I18n.T("{0} için kullanılabilir hesap yok.", Name(provider)));
        if (account.Quota?.Exhausted(DateTimeOffset.UtcNow) == true) throw new UserError(I18n.T("{0} kotası dolu. Sıfırlanınca yeniden sorun.", Name(provider)));
        store.CountUsage(conv);
        int before;
        lock (conv.Gate) before = conv.Messages.Count;
        text = store.Attachments.Attach(conv.Id, text, files ?? []);
        PlanTask? task;
        lock (conv.Gate)
        {
            if (conv.Messages.Count == 0 && conv.Title == Conversation.NewTitle) conv.Title = Title(conv, text);
            task = conv.Messages.Where(m => m.Plan != null).SelectMany(m => m.Plan!.Tasks).LastOrDefault(t => agentId != null && t.AgentId == agentId);
            if (agentId != null && !conv.Runs.Any(id => agentId.StartsWith(id + "-"))) agentId = null;
        }
        var about = "";
        if (task != null) about = $"You speak for the agent that has this task of the team's plan: {(conv.Messages.Select(m => m.Plan).FirstOrDefault(p => p?.Tasks.Contains(task) == true) is { } its ? $"\"{Prompts.Number(its, task)}\", " : "")}{task.Title} (state: {task.Status})\n{ActivityFeed.Trim(task.Instructions, 1500)}\n{(task.Result is null ? "" : "Result: " + ActivityFeed.Trim(task.Result, 800) + "\n")}";
        if (agentId != null && store.ReadLog(agentId).Where(e => e.Kind is "text" or "tool" or "edit").TakeLast(15).Select(e => "- " + ActivityFeed.Trim(e.Text, 300)).ToList() is { Count: > 0 } steps)
            about += $"Its latest steps:\n{string.Join('\n', steps)}\n";
        if (_runs.TryGetValue(conv.Id, out var working) && working.PlanMessage?.Plan is { } current)
            about += $"The team is working right now. How far the tasks are:\n{Board.Lines(current)}\n{StepsNow(current)}\n";
        about += $"{Roster()}\nYou yourself run on the account \"{account.Label}\".\n\n";

        var target = agentId ?? provider;
        var question = FromUser(conv, text);
        (question.Provider, question.Name, question.Target) = (provider, Name(provider), target);
        var id = NewId.Short() + "-ask";
        var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        _asks[id] = (conv.Id, cts);
        Post(conv, question);
        _ = Task.Run(async () =>
        {
            var r = NewRun(conv, project);
            var answer = new ChatMessage { Author = "agent", Provider = provider, Name = Name(provider), AgentId = id, Target = target, ReplyTo = question.Id };
            var forTeam = "";
            try
            {
                var model = task?.Provider == provider ? task.UsedModel : S.LeadModel.GetValueOrDefault(provider) ?? accounts.ModelFor(provider, new PlanTask());
                var effort = accounts.Speed(provider, accounts.EffortFor(provider, model, "medium", chosen: false));
                var res = await CallAsync(r, id, account, Prompts.Direct(Prompts.History(store.History(conv, before)), text, Name(provider), about), Prompts.DirectSchema, Access.ReadOnly, model, effort, null, _ => { }, cts.Token);
                (answer.Model, answer.Effort, answer.Account, answer.Fast) = r.Invocations[id];
                if (res.Ok) (answer.Text, forTeam) = (res.Data?.Str("answer") ?? "", res.Data?.Str("forTeam")?.Trim() ?? "");
                else (answer.Kind, answer.Text) = ("error", I18n.T("{0} yanıt veremedi: {1}", Name(provider), ActivityFeed.Trim(res.Text, 300)));
                answer.Usage = r.Usage.Count > 0 ? r.Usage : null;
            }
            catch (Exception e) { (answer.Kind, answer.Text) = ("error", I18n.T("{0} yanıt veremedi: {1}", Name(provider), e is OperationCanceledException ? I18n.T("Süre doldu.") : e.Message)); }
            // Kept as running until the answer is saved, so that the chat is not deleted in between.
            try
            {
                Post(conv, answer);
                if (forTeam != "") PassOn(conv, project, answer, forTeam);
            }
            finally { _asks.TryRemove(id, out _); cts.Dispose(); }
        });
        return question.Id;
    }

    /// <summary>Has a small model write a commit message, on the account with the most quota left.</summary>
    public async Task<string> CommitMessageAsync(Project project, string changes, string recent, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var pool = accounts.ActiveReady().Where(a => a.Quota?.Exhausted(now) != true).OrderByDescending(a => a.Quota?.Remaining(now) ?? 50).ToList();
        if (pool.Count == 0) throw new UserError(I18n.T("Kullanılabilir hesap yok. Önce Hesap Ekle ile giriş yapın."));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        var problem = "";
        foreach (var a in pool)
        {
            var model = accounts.ModelFor(a.Provider, new PlanTask { Tier = "light" });
            try
            {
                var res = await accounts.Providers[a.Provider].RunAsync(new(a, project.Path, Prompts.Commit(changes, recent), Prompts.CommitSchema, Access.ReadOnly, S)
                {
                    Model = model, Effort = accounts.EffortFor(a.Provider, model, "low", chosen: false), OnQuota = q => accounts.UpdateQuota(a, q),
                }, limit.Token);
                if (res.Ok && res.Data?.Str("message")?.Trim() is { Length: > 0 } message) return message;
                problem = res.Text;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { problem = I18n.T("Süre doldu."); break; }
            catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { problem = e.Message; }
        }
        throw new UserError(I18n.T("Commit mesajı üretilemedi:") + " " + ActivityFeed.Trim(problem, 300));
    }

    /// <summary>Asks the agents that work now to take the shortest route. Returns how many were told.</summary>
    public int Hurry()
    {
        var n = 0;
        foreach (var r in _runs.Values)
            foreach (var t in r.PlanMessage?.Plan?.Tasks.Where(t => t.Status == "running").ToList() ?? [])
                if (r.Steer.TryGetValue(t.Id, out var steering) && r.Hurried.TryAdd($"{t.Id}/{t.Attempts}", 0))
                {
                    n++;
                    Background(r, () => TellAsync(steering, t, Prompts.Hurry));
                }
        return n;
    }

    /// <summary>Gives a working agent a message from the app. False when it cannot take one any more.</summary>
    async Task<bool> TellAsync(Steering steering, PlanTask t, string text)
    {
        if (!await steering.SendAsync(text)) return false;
        if (t.AgentId is { } id) Log(id, "prompt", text);
        return true;
    }

    /// <summary>Continues an unfinished plan with the tasks that are not done.</summary>
    public void Resume(Conversation conv, Project project)
    {
        if (Unfinished(conv) is not { } msg) throw new UserError(I18n.T("Devam edilecek bir plan yok."));
        var run = Begin(conv, project);
        Reopen(run, msg);
        Post(conv, new ChatMessage { Kind = "notice", Text = I18n.T("Kalan görevlere devam ediliyor.") });
        Launch(run, async () => { run.Leads = MakeLeads(run); await BuildAsync(run, msg); });
    }

    /// <summary>The last approved plan of a chat if some of its tasks are not done.</summary>
    static ChatMessage? Unfinished(Conversation conv) => Current(conv) is { } m && m.Plan!.Tasks.Any(t => !t.Finished) ? m : null;
    static ChatMessage? Current(Conversation conv) { lock (conv.Gate) return conv.Messages.FindLast(m => m.Plan is { Approved: true }); }

    /// <summary>Puts the unfinished tasks of a plan back in the queue and gives the run what the user has said about them.</summary>
    void Reopen(Run run, ChatMessage msg)
    {
        var conv = run.Conv;
        string request;
        List<string> later;
        lock (conv.Gate)
        {
            var at = conv.Messages.IndexOf(msg);
            List<string> Said(IEnumerable<ChatMessage> part) => [.. part.Where(m => m.Author == "user" && m.Target is null).Select(m => m.Text + store.Attachments.Note(conv.Id, m.Files))];
            // Plans of earlier versions do not hold the request; then it is what the user wrote since the plan before.
            var before = conv.Messages.FindLastIndex(at, m => m != msg && m.Plan is { Approved: true });
            request = msg.Plan!.Request ?? string.Join("\n\n", Said(conv.Messages.Skip(before + 1).Take(at - before - 1)));
            later = Said(conv.Messages.Skip(at + 1));
            foreach (var t in msg.Plan.Tasks.Where(t => !t.Finished))
            {
                foreach (var m in conv.Messages.Where(m => m.Question is { State: "closed", Choices: null } && m.AgentId != null && m.AgentId == t.AgentId)) t.Notes.Add(Prompts.Late(m.Text, m.Question!.Options, null));
                (t.Status, t.Result, t.Questions) = ("pending", null, 0);
            }
        }
        lock (run)
        {
            run.Request = request;
            run.Later.AddRange([.. later, .. run.Notes.Where(n => !later.Contains(n))]);
            (run.Handled, run.PlanMessage, run.Phase) = (run.Notes.Count, msg, "build");
        }
    }

    /// <summary>Gives the team what the user asked one agent, in private, to pass on. It goes to the running work, or starts it.</summary>
    void PassOn(Conversation conv, Project project, ChatMessage from, string text)
    {
        var post = new ChatMessage { Author = "agent", Kind = "text", Provider = from.Provider, Name = from.Name, Account = from.Account, Model = from.Model, Effort = from.Effort, Text = text, Tags = [I18n.T("Ekibe iletti")] };
        var said = $"{from.Account ?? from.Name} passes this on to the team, as the user asked it to:\n{text}";
        try
        {
            if (_runs.TryGetValue(conv.Id, out var live) && Interject(live, said, post)) return;
            var run = Begin(conv, project);
            run.Request = said;
            lock (conv.Gate) run.Before = conv.Messages.Count;
            Post(conv, post);
            run.AskedAt = DateTimeOffset.UtcNow;
            Launch(run, () => TeamAsync(run));
        }
        catch (UserError e) { Post(conv, new ChatMessage { Kind = "error", Text = e.Message }); }
    }

    /// <summary>Takes a message sent while the run is going on. False when the run is already ending.
    /// With <paramref name="passed"/> an agent passes it on: it is shown as that agent's, and never counts as the user's answer or objection.</summary>
    bool Interject(Run r, string text, ChatMessage? passed = null)
    {
        lock (r)
        {
            if (r.Closed) return false;
            if (passed is null)
            {
                r.Away = false;
                if (r.Phase == "talk" && r.Asked.Count == 1) { r.Asked.Values.First().TrySetResult(text); return true; }
                if (r.Approval is { } a && a.TrySetResult((false, text))) return true; // The planning step shows it in the chat.
            }
            Post(r.Conv, passed ?? FromUser(r.Conv, text));
            if (r.Phase == "build")
            {
                r.Later.Add(text);
                Background(r, () => TriageAsync(r, text), inOrder: true);
            }
            else r.Notes.Add(text);
            return true;
        }
    }

    /// <summary>Runs work that belongs to the build but is not a task. The build does not end before it does.</summary>
    void Background(Run r, Func<Task> work, bool inOrder = false)
    {
        lock (r)
        {
            r.Triaging++;
            var before = inOrder ? r.Triage : Task.CompletedTask;
            var task = Task.Run(async () =>
            {
                await before;
                try { await work(); }
                catch (OperationCanceledException) { }
                catch (Exception e) { Post(r.Conv, new ChatMessage { Kind = "error", Text = I18n.T("Mesajınız işlenemedi:") + " " + e.Message }); }
                finally { lock (r) r.Triaging--; Pulse(); }
            });
            if (inOrder) r.Triage = task;
        }
    }

    /// <summary>Answers an agent's question. An empty answer leaves the decision to the agent.</summary>
    public void Answer(Conversation conv, Project project, string messageId, string text)
    {
        text = text.Trim();
        var resume = false;
        if (!_runs.ContainsKey(conv.Id))
        {
            ChatMessage? m;
            lock (conv.Gate) m = conv.Messages.Find(m => m.Id == messageId && conv.Waits(m));
            if (m != null)
            {
                CheckStart(project);
                lock (conv.Gate)
                {
                    if (!conv.Waits(m)) throw new UserError(I18n.T("Bu soru artık yanıt beklemiyor."));
                    foreach (var t in conv.Messages.FindLast(x => x.Plan is { Approved: true })!.Plan!.Tasks.Where(t => t.AgentId == m.AgentId)) t.Notes.Add(Prompts.Late(m.Text, m.Question!.Options, text));
                    (m.Question!.State, m.Question.Answer) = ("answered", text);
                    resume = !conv.Messages.Any(conv.Waits);
                }
                Post(conv, m);
                if (resume) Resume(conv, project);
                return;
            }
        }
        Answer(conv.Id, messageId, text);
    }

    public void Answer(string conversationId, string messageId, string text)
    {
        text = text.Trim();
        if (!_runs.TryGetValue(conversationId, out var r) || !r.Asked.TryGetValue(messageId, out var q)) throw new UserError(I18n.T("Bu soru artık yanıt beklemiyor."));
        lock (r.Conv.Gate)
            if (r.Conv.Messages.Find(m => m.Id == messageId)?.Question?.Choices is { } choices && choices.All(c => c.Id != text)) throw new UserError(I18n.T("Bu soru düğmelerden biriyle yanıtlanır."));
        if (!q.TrySetResult(text))
            throw new UserError(I18n.T("Bu soru artık yanıt beklemiyor."));
        r.Away = false;
    }

    /// <summary>Changes who does a task that has not started, and with which model and effort.</summary>
    public void EditTask(string conversationId, string taskId, string provider, string tier, string? model, string effort)
    {
        if (!_runs.TryGetValue(conversationId, out var r) || r.PlanMessage is not { Plan: { } plan } msg) throw new UserError(I18n.T("Değiştirilebilecek bir plan yok."));
        if (provider != "any" && !accounts.Providers.ContainsKey(provider) || tier is not ("light" or "standard" or "strong") || effort is not ("low" or "medium" or "high" or "xhigh" or "max"))
            throw new UserError(I18n.T("Geçersiz seçim."));
        lock (r.Conv.Gate)
        {
            var t = plan.Tasks.Find(t => t.Id == taskId) ?? throw new UserError(I18n.T("Görev bulunamadı."));
            if (t.Status is not ("pending" or "waiting")) throw new UserError(I18n.T("Bu görev çoktan başladı."));
            if (t.PreferredProvider != provider) (t.PreferredProvider, t.Pinned) = (provider, provider != "any");
            (t.UsedEffort, t.Tier, t.Effort, t.Model, t.ChosenByUser, t.ModelFallback) = (null, tier, effort, provider == "any" || string.IsNullOrWhiteSpace(model) ? null : model.Trim(), true, false);
            Preview(plan);
        }
        Post(r.Conv, msg);
        Pulse();
    }

    void Preview(Plan plan) => Allocator.Preview(plan, accounts.ActiveReady(), S.MaxPerProvider, accounts.ModelFor, Name, DateTimeOffset.UtcNow);
    string Name(string provider) => accounts.Providers.TryGetValue(provider, out var p) ? p.Name : provider;

    /// <summary>Undoes or redoes the file changes of a run. Returns the files that were edited since and therefore left alone.</summary>
    public async Task<List<string>> ApplyChangesAsync(Conversation conv, Project project, string messageId, List<string>? paths, bool undo)
    {
        CheckOwner(project);
        var msg = Changes(conv, messageId);
        if (!_busyProjects.TryAdd(project.Id, 0)) throw new UserError(I18n.T("Bu projede bir çalışma sürüyor. Bitince yeniden deneyin."));
        try
        {
            var skipped = await Snapshots.ApplyAsync(project, msg.Changes!, paths ?? msg.Changes!.Files.Select(f => f.Path).ToList(), undo);
            Post(conv, msg);
            return skipped;
        }
        finally { _busyProjects.TryRemove(project.Id, out _); }
    }
    public Task<string> DiffAsync(Conversation conv, Project project, string messageId, string path) => Snapshots.DiffAsync(project, Changes(conv, messageId).Changes!, path);
    static ChatMessage Changes(Conversation conv, string messageId)
    {
        lock (conv.Gate) return conv.Messages.Find(m => m.Id == messageId && m.Changes != null) ?? throw new UserError(I18n.T("Değişiklik kaydı bulunamadı."));
    }

    public void Stop(string conversationId) { if (_runs.TryGetValue(conversationId, out var r)) r.Cts.Cancel(); }

    public void Decide(string conversationId, bool ok, string feedback)
    {
        if (!_runs.TryGetValue(conversationId, out var r) || r.Approval is not { } a || !a.TrySetResult((ok, feedback.Trim())))
            throw new UserError(I18n.T("Onay bekleyen bir plan yok."));
    }

    public async Task StopAllAsync()
    {
        foreach (var r in _runs.Values) r.Cts.Cancel();
        foreach (var a in _asks.Values) try { a.Cts.Cancel(); } catch (ObjectDisposedException) { }
        for (var i = 0; i < 50 && AnyRunning; i++) await Task.Delay(100);
    }

    /// <summary>Why a project may not be worked on now, or null.</summary>
    public Func<string, string?> Blocked { get; set; } = _ => null;
    void CheckOwner(Project project) { if (Blocked(project.Id) is { } why) throw new UserError(why); }

    void CheckStart(Project project)
    {
        CheckOwner(project);
        if (!Directory.Exists(project.Path)) throw new UserError(I18n.T("Proje klasörü bulunamadı:") + " " + project.Path);
        if (accounts.ActiveReady().Count == 0) throw new UserError(I18n.T("Kullanılabilir hesap yok. Önce Hesap Ekle ile giriş yapın."));
        if (_busyProjects.ContainsKey(project.Id)) throw new UserError(I18n.T("Bu projede zaten bir çalışma sürüyor."));
    }

    Run Begin(Conversation conv, Project project)
    {
        CheckStart(project);
        if (!_busyProjects.TryAdd(project.Id, 0)) throw new UserError(I18n.T("Bu projede zaten bir çalışma sürüyor."));
        var run = NewRun(conv, project);
        _runs[conv.Id] = run;
        store.CountUsage(conv);
        lock (conv.Gate) { run.Before = conv.Messages.Count; conv.Runs.Add(run.Id); }
        return run;
    }

    void Launch(Run run, Func<Task> body) => _ = Task.Run(async () =>
    {
        var phase = "done";
        try
        {
            SetStatus(run.Conv, "running");
            while (true)
            {
                await body();
                lock (run)
                {
                    // A message that came too late for the last answer starts the next one.
                    var rest = run.Notes.Skip(run.Handled).ToList();
                    if (rest.Count == 0) { run.Closed = true; break; }
                    (run.Request, run.Handled, run.Phase, run.Small, run.AskedAt) = (string.Join('\n', rest), 0, "talk", null, DateTimeOffset.UtcNow);
                    lock (run.Conv.Gate) run.Before = run.Conv.Messages.Count;
                    run.Notes.Clear();
                }
            }
        }
        catch (OperationCanceledException) when (run.Ct.IsCancellationRequested)
        {
            phase = "cancelled";
            Post(run.Conv, new ChatMessage { Kind = "notice", Text = I18n.T("Çalışma durduruldu.") });
        }
        catch (Exception e)
        {
            phase = "failed";
            Post(run.Conv, new ChatMessage { Kind = "error", Text = e.Message });
        }
        finally
        {
            lock (run) run.Closed = true;
            var unfinished = false;
            lock (run.Conv.Gate)
                foreach (var t in run.Conv.Messages.Where(m => m.Plan is { Approved: true }).SelectMany(m => m.Plan!.Tasks).Where(t => t.Status is "running" or "waiting" or "asking"))
                    t.Status = "pending";
            lock (run.Conv.Gate) unfinished = run.Conv.Messages.FindLast(m => m.Plan != null)?.Plan is { Approved: true } p && p.Tasks.Any(t => !t.Finished);
            feed.Run(run.Id, phase, phase switch { "done" => I18n.T("Tamamlandı"), "cancelled" => I18n.T("Durduruldu"), _ => I18n.T("Hata ile bitti") });
            foreach (var a in feed.Agents(run.Id).Where(a => a.State is not ("done" or "error"))) feed.Agent(a with { State = "idle", Text = "", TaskId = null });
            _busyProjects.TryRemove(run.Project.Id, out _);
            _runs.TryRemove(run.Conv.Id, out _);
            SetStatus(run.Conv, unfinished ? "interrupted" : "idle");
            _ = Task.Delay(TimeSpan.FromSeconds(45)).ContinueWith(_ => feed.Clear(run.Id), TaskScheduler.Default);
        }
    });

    // ---- conversation ----

    void Post(Conversation c, ChatMessage m)
    {
        lock (c.Gate)
        {
            if (!c.Messages.Contains(m))
            {
                if (m.AgentId is { } id && _runs.TryGetValue(c.Id, out var run) &&
                    run.Invocations.TryGetValue(id, out var invocation))
                    (m.Model, m.Effort, m.Account, m.Fast) = invocation;
                c.Messages.Add(m);
            }
            c.UpdatedAt = DateTimeOffset.UtcNow;
            ui.Publish(new { type = "message", conversationId = c.Id, title = c.Title, message = m });
        }
        store.Save(c);
    }

    void SetStatus(Conversation c, string status)
    {
        lock (c.Gate) { c.Status = status; ui.Publish(new { type = "status", conversationId = c.Id, status, title = c.Title, updatedAt = c.UpdatedAt, run = c.Runs.LastOrDefault() }); }
        store.Save(c);
    }

    void Say(Run r, Lead l, string kind, string text, params string[] tags) =>
        Post(r.Conv, new ChatMessage { Author = "agent", Kind = kind, AgentId = l.AgentId, Provider = l.Account.Provider, Name = l.Name, Text = text, Tags = [.. tags.Where(t => t != "")] });

    /// <summary>Shows a question in the chat and waits for the answer. Empty means that the agent should decide.</summary>
    async Task<string> AskUserAsync(Run r, string provider, string name, string agentId, string text, string? taskTitle, CancellationToken ct, IReadOnlyList<Choice>? choices = null, Asked? asked = null, TimeSpan? wait = null, Task<string>? other = null)
    {
        var m = new ChatMessage { Author = "agent", Kind = "question", Provider = provider, Name = name, AgentId = agentId, Text = text, Question = new Question { TaskTitle = taskTitle, Choices = choices?.ToList(), Options = asked?.Options, Multiple = asked?.Multiple ?? false } };
        var answer = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (r) r.Asked[m.Id] = answer;
        _ = other?.ContinueWith(t => answer.TrySetResult(t.Result), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);
        Post(r.Conv, m);
        SetStatus(r.Conv, "question");
        try
        {
            if (wait is { } limit)
                try { await answer.Task.WaitAsync(limit, ct); }
                catch (TimeoutException)
                {
                    // An answer that comes at the same moment still counts.
                    if (answer.TrySetResult("")) { lock (r.Conv.Gate) m.Question.State = "skipped"; r.Away = true; return ""; }
                }
            var a = await answer.Task.WaitAsync(ct);
            lock (r.Conv.Gate) (m.Question.State, m.Question.Answer) = ("answered", FromUser(r.Conv, a) is { Files: { } files } u ? $"{u.Text} ({string.Join(", ", files.Select(f => f.Name))})".Trim() : a);
            return a;
        }
        catch (OperationCanceledException) { lock (r.Conv.Gate) m.Question.State = "closed"; throw; }
        finally
        {
            lock (r) r.Asked.TryRemove(m.Id, out _);
            Post(r.Conv, m);
            if (r.Asked.IsEmpty && !r.Ct.IsCancellationRequested) SetStatus(r.Conv, "running");
        }
    }

    // ---- calling agents ----

    void Log(string agentId, string kind, string text)
    {
        // Keep both ends of long output: errors are usually at the end.
        if (text.Length > 6000) text = text[..3000] + "\n…\n" + text[^3000..];
        var e = new LogEntry(DateTimeOffset.UtcNow, kind, text);
        store.Log(agentId, e);
        ui.Publish(new { type = "log", agentId, entry = e });
    }

    List<Lead> MakeLeads(Run r)
    {
        var now = DateTimeOffset.UtcNow;
        var ready = accounts.ActiveReady().OrderByDescending(a => a.Quota?.Remaining(now) ?? 50).ToList();
        if (ready.Count == 0) throw new RunFailed(I18n.T("Kullanılabilir hesap kalmadı. Hesaplardan birine yeniden giriş yapın."));
        var leads = ready.Select(a => new Lead($"{r.Id}-lead-{a.Provider}", accounts.Providers[a.Provider].Name, a)).ToList();
        // A lead goes on with what it already knows of this chat, like in its own app. The CLI shortens a long session by itself.
        var sessions = store.Sessions(r.Conv.Id);
        foreach (var l in leads)
        {
            if (sessions.TryGetValue(l.Account.Provider, out var s) && s.Account == l.Account.Id && s.Folder == r.Project.Path && s.Upto > now.AddDays(-20)) (l.Earlier, l.Session) = (s, s.Session);
            Show(r, l, "idle", "");
        }
        return leads;
    }

    void Show(Run r, Lead l, string state, string text, Activity? now = null) =>
        feed.Agent(Now(new(r.Id, l.AgentId, l.Name, l.Account.Provider, "lead", state, text, null) { Seat = People.Lead(l.Account.Provider) }, now));

    /// <summary>Adds what the agent does at this moment. Between its steps it is the model that works.</summary>
    static AgentState Now(AgentState a, Activity? now) => now is null ? a with { Act = "think" } : a with { Act = Doing.Act(now), On = now.On != "" || now.Act != "" ? now.On : now.Text, Text = now.Text };

    async Task<AgentResult> CallAsync(Run r, string agentId, Account a, string prompt, string schema, Access access, string? model, string? effort, string? resume,
        Action<Activity> onActivity, CancellationToken ct, Steering? steering = null, string? taskTitle = null, Func<Func<Task<string>>, Task<string>>? pause = null, bool? fast = null, Action<List<TaskStep>>? steps = null)
    {
        if (resume is null) prompt = Prompts.Project(r.Project, a.Provider) + (taskTitle is null ? People.Note(accounts.ActiveReady().Select(x => x.Provider)) : "") + prompt;
        prompt += Prompts.Clock(DateTimeOffset.Now);
        // Shown beside the agent's name: account, model, effort and speed.
        var (used, level, quick) = (model, effort ?? "default", fast ?? S.Fast);
        void Shown() { r.Invocations[agentId] = (used, level, a.Label, quick); feed.SetModel(agentId, used, level, a.Label, quick); }
        Shown();
        Log(agentId, "prompt", prompt);
        AgentResult res;
        // A question of an agent that has ended must not stay open.
        using var asking = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var life = asking.Token;
        async Task<string> AskAsync(string text, IReadOnlyList<Choice> choices, TimeSpan? wait, Task<string>? other = null)
        {
            // A question to one member runs beside the work and must not change the state of the chat.
            if (!_runs.TryGetValue(r.Conv.Id, out var live) || live != r) return "no";
            void Skip() { r.Skipped.Enqueue(ActivityFeed.Trim(text.Split("\n\n")[0].Replace('\n', ' '), 200)); Log(agentId, "user", I18n.T("Yanıt gelmedi, adım atlandı.")); }
            if (wait != null && r.Away) { Skip(); return ""; }
            onActivity(new("text", I18n.T("Yanıtınızı bekliyor")));
            Task<string> Put() => AskUserAsync(r, a.Provider, Name(a.Provider), agentId, text, taskTitle, life, choices, wait: wait, other: other);
            var answer = await (pause is null ? Put() : pause(Put));
            if (answer == "") Skip(); else Log(agentId, "user", choices.FirstOrDefault(c => c.Id == answer)?.Label ?? answer);
            return answer;
        }
        // Agents that only look get only the tools that read.
        var session = new ToolSession
        {
            Project = r.Project, Allowed = r.Allowed, Folders = r.Folders, Ct = life, CanAdd = taskTitle != null, Desktop = S.Desktop,
            ReadOnly = access != Access.Write, By = a.Provider, Unattended = r.Auto, Files = store.Attachments.Folder(r.Conv.Id),
            Ask = (text, choices) => AskAsync(text, choices, StepWait), AskLong = (text, choices) => AskAsync(text, choices, null), AskUntil = (text, choices, other) => AskAsync(text, choices, StepWait, other), Skipped = r.Skipped.Enqueue,
            Log = (kind, text) => { Log(agentId, kind, text); if (kind != "output") onActivity(new(kind, text)); },
            Steps = steps,
            Team = Current(r.Conv) is null ? null : task => About(r.Conv, Current(r.Conv)!.Plan!, task),
            Tell = taskTitle != null && r.PlanMessage is { } common ? (task, text) => MessageAsync(r, common, agentId, task, text) : null,
            Remember = change =>
            {
                lock (r.Project.Views) r.Project.Memory = change(r.Project.Memory);
                ProjectChanged?.Invoke(r.Project);
            },
            Pin = v =>
            {
                lock (r.Project.Views) { r.Project.Views.RemoveAll(x => x.Path.Equals(v.Path, StringComparison.OrdinalIgnoreCase)); r.Project.Views.Insert(0, v); }
                ProjectChanged?.Invoke(r.Project);
            },
        };
        var tools = Tools?.Open(session);
        // What the agent's own helpers do is shown and logged under names of their own.
        var helpers = new Dictionary<string, AgentState>();
        void Helper(string key, Activity x)
        {
            lock (helpers)
            {
                if (x.Kind == "helper-end") { if (helpers.Remove(key, out var gone)) feed.Remove(gone.AgentId); return; }
                if (!helpers.TryGetValue(key, out var h))
                {
                    var n = Interlocked.Increment(ref r.Helpers);
                    h = new(r.Id, $"{agentId}-h{n}", "", a.Provider, "helper", "coding", "", null) { Seat = People.Helper(n - 1), Parent = agentId, Account = a.Label, Fast = quick };
                }
                switch (x.Kind)
                {
                    case "helper":
                        h = h with { Name = x.Text };
                        Log(agentId, "tool", I18n.T("Yardımcı çağırdı:") + " " + x.Text);
                        if (x.On != "") Log(h.AgentId, "prompt", x.On);
                        break;
                    case "model": h = h with { Model = x.Text }; Log(h.AgentId, x.Kind, x.Text); break;
                    default: if (x.Kind != "now") Log(h.AgentId, x.Kind, x.Text); break;
                }
                if (x.Kind is not ("helper" or "model" or "output")) h = Now(h, Spoken(x)); else if (h.Act == "") h = h with { Act = "think" };
                helpers[key] = h;
                feed.Agent(h);
            }
            if (x.Path != null) onActivity(x);
        }
        // The agent goes on with other work meanwhile, so the answer reaches it as a message.
        async Task QuestionAsync(Asked q)
        {
            var reply = await AskUserAsync(r, a.Provider, Name(a.Provider), agentId, q.Text, taskTitle, life, asked: q);
            Log(agentId, "user", reply);
            await steering!.SendAsync(Prompts.Reply(q.Text, reply));
        }
        static Activity Spoken(Activity x) => x with { Text = x.Act == "" ? x.Text : Doing.Phrase(x.Act, x.On) };
        Task<AgentResult> StartAsync(string prompt, string? resume) => accounts.Providers[a.Provider].RunAsync(new(a, r.Project.Path, prompt, schema, access, S)
            {
                Model = model, Effort = effort, ResumeId = resume, Helpers = taskTitle != null, Files = store.Attachments.Folder(r.Conv.Id), Steering = steering, Tools = tools, Permit = step => TeamTools.PermitAsync(session, step), OnActivity = x =>
                {
                    if (x is { Kind: "image", Path: { } made })
                    {
                        try
                        {
                            if (store.Attachments.Keep(r.Conv.Id, made) is { } picture)
                                Post(r.Conv, new ChatMessage { Author = "agent", Kind = "text", AgentId = agentId, Provider = a.Provider, Name = Name(a.Provider), Text = "", Files = [picture] });
                        }
                        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log(agentId, "text", e.Message); }
                        return;
                    }
                    // A helper's own list is about its part only.
                    if (x.Kind == "steps") { if (x.Helper is null && x.Steps is { } list) steps?.Invoke(list); return; }
                    if (x.Helper is { } key) { Helper(key, x); return; }
                    if (x.Kind == "model")
                    {
                        accounts.Resolved(a.Provider, model, x.Text);
                        used = x.Text;
                        Shown();
                    }
                    if (x.Kind == "effort") { level = x.Text; Shown(); return; }
                    if (x is { Kind: "ask", Questions: { } asks } && steering != null)
                    {
                        foreach (var q in asks) { Log(agentId, "text", q.Text); Background(r, () => QuestionAsync(q)); }
                        return;
                    }
                    if (x.Kind is "message" or "ask")
                    {
                        if (string.IsNullOrWhiteSpace(x.Text)) return;
                        Log(agentId, "text", x.Text);
                        Post(r.Conv, new ChatMessage { Author = "agent", Kind = "text", AgentId = agentId, Provider = a.Provider, Name = Name(a.Provider), Text = x.Text });
                        return;
                    }
                    if (x.Kind != "now") Log(agentId, x.Kind, x.Text);
                    if (x.Kind != "output") onActivity(Spoken(x));
                }, OnQuota = q => { accounts.UpdateQuota(a, q); if (a.Quota?.Remaining(DateTimeOffset.UtcNow) <= Allocator.Low) Pulse(); },
            }, ct);
        try
        {
            res = await StartAsync(prompt, resume);
            // A lost connection is no fault of the work: it goes on in the same session as soon as the provider can be reached.
            TokenUsage? before = null;
            var lost = DateTimeOffset.UtcNow;
            for (var tries = 0; res.Failure == Failure.Offline && DateTimeOffset.UtcNow - lost < OfflineLimit; tries++)
            {
                if (res.Usage is { } spent) before += spent;
                Log(agentId, "output", res.Text);
                if (tries == 0) Post(r.Conv, new ChatMessage { Kind = "notice", Provider = a.Provider, Text = I18n.T("{0} ile bağlantı koptu. Bağlantı gelince iş kaldığı yerden kendiliğinden sürecek.", Name(a.Provider)) });
                onActivity(Spoken(new("now", "", Act: "retry")));
                steering?.Hold();
                await Task.Delay(OfflineWait, ct);
                resume = res.SessionId ?? resume;
                res = await StartAsync(resume is null ? prompt : Prompts.Reconnected, resume);
            }
            if (before is not null) res = res with { Usage = res.Usage is { } last ? before + last : before };
        }
        catch (OperationCanceledException) { Log(agentId, "error", I18n.T("Durduruldu")); throw; }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { res = new(Failure.Other, e.Message); }
        finally
        {
            asking.Cancel();
            steering?.Close();
            Tools?.Close(tools);
            lock (helpers) { foreach (var h in helpers.Values) feed.Remove(h.AgentId); helpers.Clear(); }
        }
        if (res.Ok) Log(agentId, "result", Json.Write(res.Data!)); else Log(agentId, "error", res.Text);
        if (res.Usage is { } u)
        {
            Log(agentId, "usage", Json.Write(u));
            lock (r) r.Usage[a.Provider] = r.Usage.GetValueOrDefault(a.Provider) + u;
            lock (r.Conv.Gate) { r.Conv.Usage ??= []; r.Conv.Usage[a.Provider] = r.Conv.Usage.GetValueOrDefault(a.Provider) + u; }
        }
        if (res.Failure == Failure.Quota) accounts.MarkExhausted(a, res.ResetsAt);
        if (res.Failure == Failure.Auth) accounts.MarkSignedOut(a);
        return res;
    }

    /// <summary>What a lead has to be told about the chat before the request.</summary>
    string Before(Run r, Lead l) => l.Session is null ? Prompts.Others(r.Others ??= OtherChats(r)) + Prompts.History(store.History(r.Conv, r.Before))
        : l.Told || l.Earlier is null ? "" : Prompts.Project(r.Project, l.Account.Provider) + Prompts.Since(store.History(r.Conv, r.Before, l.Earlier.Upto, l.Earlier.AgentId));

    string OtherChats(Run r)
    {
        var chats = store.LoadConversations().Where(c => c.ProjectId == r.Project.Id && c.Id != r.Conv.Id && c.Messages.Count > 0).OrderByDescending(c => c.UpdatedAt).Take(8).ToList();
        return Board.Chats(chats.Select(c => (c, store.Transcript(c))));
    }

    /// <summary>The last steps of the agents that work now.</summary>
    string StepsNow(Plan plan, int steps = 12)
    {
        var now = plan.Tasks.Where(t => t is { Status: "running" or "asking", AgentId: not null }).Select(t => $"[{t.Id}] \"{Prompts.Number(plan, t)}\":\n{Board.Steps(store.ReadLog(t.AgentId!), steps)}").ToList();
        return now.Count == 0 ? "" : "What the running agents did last, newest at the end:\n" + string.Join('\n', now);
    }

    /// <summary>Answers an agent that looks at the team.</summary>
    string About(Conversation conv, Plan plan, string task)
    {
        if (task.Trim() == "") lock (conv.Gate) return $"{plan.Title}\n{Board.Lines(plan)}\n{StepsNow(plan, 6)}\n{Roster()}";
        if (Board.Find(plan, task) is not { } t) return "There is no such task. Leave \"task\" empty to see all of them.";
        var log = t.AgentId is { } id ? Board.Steps(store.ReadLog(id), 40) : "";
        lock (conv.Gate) return $"[{t.Id}] \"{Prompts.Number(plan, t)}\": {t.Title}\nState: {t.Status}{(t.Provider is null ? "" : $" ({t.Provider})")}\nFiles: {(t.Files.Count == 0 ? "unknown" : string.Join(", ", t.Files))}\nInstructions: {t.Instructions}"
            + (t.Notes.Count == 0 ? "" : "\nAdded since:\n" + string.Join('\n', t.Notes.Select(n => "- " + n))) + (t.Result is { Length: > 0 } r ? "\nResult: " + r : "") + (log == "" ? "" : "\nLatest steps, newest at the end:\n" + log);
    }

    /// <summary>Carries a message from one agent to another and shows it to the user.</summary>
    async Task<string> MessageAsync(Run r, ChatMessage msg, string from, string task, string text)
    {
        var plan = msg.Plan!;
        Steering? steering = null;
        string sender;
        PlanTask? to;
        lock (r.Conv.Gate)
        {
            var own = plan.Tasks.Find(t => t.AgentId == from);
            to = Board.Find(plan, task);
            if (to is null) return "There is no such task. team_status shows all of them.";
            if (to == own) return "This is your own task.";
            if (to.Status == "skipped") return "This task was cancelled, so nobody works on it.";
            if (to.Status == "done") return "This task is already done, so nobody reads the message. If its result has to change, say so in \"notes\". Its result: " + to.Result;
            if (r.Told.AddOrUpdate(from, 1, (_, n) => n + 1) > 15) return "You have sent too many messages. Put the rest into your report.";
            sender = own is null ? "another task" : $"\"{Prompts.Number(plan, own)}\" ({own.Title})";
            if (to.Status == "running") r.Steer.TryGetValue(to.Id, out steering);
            else to.Notes.Add($"From the agent of {sender}, not from the user: {text}");
        }
        var now = steering != null && await steering.SendAsync(Prompts.FromAgent(sender, text));
        if (now && to.AgentId is { } id) Log(id, "text", I18n.T("{0} yazdı: {1}", sender, text));
        else if (steering != null) lock (r.Conv.Gate)
        {
            if (to.Finished) return "The task ended at this moment, so the message was not read. Say it in \"notes\".";
            to.Notes.Add($"From the agent of {sender}, not from the user: {text}");
        }
        Post(r.Conv, new ChatMessage { Kind = "notice", Text = I18n.T("{0}, {1} için not bıraktı: {2}", plan.Tasks.Find(t => t.AgentId == from) is { } by ? Prompts.Number(plan, by) : "?", Prompts.Number(plan, to), ActivityFeed.Trim(text, 400)) });
        return now ? "Delivered. The agent reads it at its next step." : "Noted. The agent reads it when it starts or goes on.";
    }

    /// <summary>Tells the agents that work now what happened beside them. Those that wait or start later read it then.</summary>
    void Tell(Run r, Plan plan, PlanTask? about, string news)
    {
        r.News.Enqueue(news);
        foreach (var t in plan.Tasks.Where(t => t.Status == "running" && t != about))
            if (r.Steer.TryGetValue(t.Id, out var steering)) Background(r, () => TellAsync(steering, t, Prompts.News(news)));
    }

    Task<JsonElement?> AskLeadAsync(Run r, Lead l, string state, string prompt, string schema, CancellationToken ct) => AskLeadAsync(r, l, state, () => prompt, schema, ct);
    /// <param name="prompt">Made again when the lead has to start over with a new session.</param>
    async Task<JsonElement?> AskLeadAsync(Run r, Lead l, string state, Func<string> prompt, string schema, CancellationToken ct)
    {
        // The account the user has since chosen answers from now on. A session belongs to its account, so it starts a new one.
        if (accounts.ActiveReady().Find(a => a.Provider == l.Account.Provider) is { } chosen && chosen != l.Account && chosen.Quota?.Exhausted(DateTimeOffset.UtcNow) != true)
            (l.Account, l.Session, l.Seen, l.Told, l.Earlier) = (chosen, null, 0, false, null);
        if (l.Out) return null;
        Show(r, l, state, "");
        var model = accounts.LeadModel(l.Account.Provider);
        var effort = accounts.LeadEffort(l.Account.Provider, model);
        for (var attempt = 0; ; attempt++)
        {
            string notes;
            lock (r) { notes = Prompts.UserNotes(r.Notes.Skip(l.Seen).ToList()); l.Seen = r.Notes.Count; }
            var earlier = l.Session != null && !l.Told;
            var res = await CallAsync(r, l.AgentId, l.Account, notes + prompt(), schema, Access.ReadOnly, model, effort, l.Session, a => { if (a.Kind != "model") Show(r, l, state, a.Text, a); }, ct);
            l.Session = res.SessionId ?? l.Session;
            if (res.Ok)
            {
                l.Told = true;
                if (l.Session != null) store.SaveSession(r.Conv.Id, l.Account.Provider, new(l.Account.Id, l.Session, r.Project.Path, r.AskedAt, l.AgentId));
                return res.Data;
            }
            // A session of an earlier message may be gone. Then the lead is told about the chat instead.
            if (res.Failure == Failure.Other && earlier) { (l.Session, l.Seen, l.Earlier) = (null, 0, null); attempt--; continue; }
            if (res.Failure == Failure.Other && attempt == 0) { (l.Session, l.Seen, l.Told) = (null, 0, false); continue; }
            l.Out = true;
            Show(r, l, res.Failure == Failure.Quota ? "waiting_quota" : "error", res.Text);
            Post(r.Conv, new ChatMessage
            {
                Kind = "notice", Provider = l.Account.Provider,
                Text = res.Failure == Failure.Quota ? I18n.T("{0} kotası doldu, tartışmaya diğerleriyle devam ediliyor.", l.Name) : I18n.T("{0} yanıt veremedi: {1}", l.Name, ActivityFeed.Trim(res.Text, 300)),
            });
            return null;
        }
    }

    /// <summary>Asks the leads in order until one replies. When all quotas are used up, waits for the first reset.</summary>
    async Task<(Lead Lead, JsonElement Data)> AskAnyAsync(Run r, string state, Func<Lead, string> prompt, string schema, Lead? prefer = null)
    {
        while (true)
        {
            foreach (var l in r.Leads.OrderByDescending(l => l == prefer).ThenByDescending(l => l.Account.Quota?.Remaining(DateTimeOffset.UtcNow) ?? 50))
                if (await AskLeadAsync(r, l, state, () => prompt(l), schema, r.Ct) is { } d) return (l, d);
            await WaitForQuotaAsync(r);
        }
    }

    async Task WaitForQuotaAsync(Run r)
    {
        var limited = r.Leads.Where(l => l.Account.Status == "ready" && l.Account.Quota?.Exhausted(DateTimeOffset.UtcNow) == true).ToList();
        if (limited.Count == 0) throw new RunFailed(I18n.T("Hiçbir ajan yanıt veremedi. Hesapların durumunu denetleyip yeniden deneyin."));
        var at = Allocator.NextReset(limited.Select(l => l.Account), DateTimeOffset.UtcNow) ?? DateTimeOffset.UtcNow.AddMinutes(30);
        Post(r.Conv, new ChatMessage { Kind = "notice", Text = I18n.T("Tüm kotalar dolu. {0} itibarıyla kendiliğinden devam edilecek.", at.ToLocalTime().ToString("g", I18n.Culture)) });
        while (DateTimeOffset.UtcNow < at) await Task.Delay(Min(at - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(50), MaxWait), r.Ct);
        foreach (var l in limited) l.Out = false;
    }

    static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? (a > TimeSpan.Zero ? a : TimeSpan.Zero) : b;

    // ---- phases ----

    async Task QuickAsync(Run r)
    {
        r.Leads = MakeLeads(r);
        feed.Run(r.Id, "propose", I18n.T("Hızlı yanıt"));
        var (l, d) = await AskAnyAsync(r, "thinking", l => Prompts.Answer(Before(r, l), r.Request), Prompts.AnswerSchema);
        lock (r) r.Handled = l.Seen;
        Say(r, l, "text", d.Str("answer") ?? "");
        Show(r, l, "done", "");
    }

    async Task TeamAsync(Run r)
    {
        r.Leads = MakeLeads(r);
        if (await ProposeAsync(r)) return;
        if (r.PlanMessage is { } resumed && r.Phase == "build") { await BuildAsync(r, resumed); return; }
        if (r.Small is null) await DebateAsync(r);
        var plan = await PlanAsync(r);
        if (plan != null) await BuildAsync(r, plan);
    }

    /// <summary>Returns true when the message was answered without any work to plan.</summary>
    async Task<bool> ProposeAsync(Run r)
    {
        feed.Run(r.Id, "propose", I18n.T("Öneriler hazırlanıyor"));
        while (true)
        {
            using var others = CancellationTokenSource.CreateLinkedTokenSource(r.Ct);
            var open = Unfinished(r.Conv);
            string Prompt(Lead l)
            {
                var names = r.Leads.Where(x => x != l).Select(x => x.Name).ToList();
                return Prompts.Proposal(Before(r, l), r.Request, l.Name, names.Count == 0 ? "You work alone on this one." : $"You will debate with {string.Join(" and ", names)} afterwards.", open is null ? "" : Board.Lines(open.Plan!));
            }
            var calls = r.Leads.Where(l => !l.Out).Select(l => (Lead: l, Task: new Box(AskLeadAsync(r, l, "thinking", () => Prompt(l), Prompts.ProposalSchema, others.Token)))).ToList();
            // The lead with the most quota decides whether this is a question or work; for a question the others need not finish.
            foreach (var (l, task) in calls)
            {
                if (await SettleAsync(r, l, task, others.Token) is not { } d) continue;
                async Task Alone()
                {
                    others.Cancel();
                    foreach (var c in calls) try { await c.Task.Reply; } catch (OperationCanceledException) { }
                    r.Ct.ThrowIfCancellationRequested();
                    foreach (var o in r.Leads.Where(o => o != l && !o.Out)) Show(r, o, "idle", "");
                }
                if (d.Str("kind") == "work" && d.Bool("small") && d.Str("summary") is { Length: > 0 } title && d.Str("approach") is { Length: > 0 } instructions)
                {
                    await Alone();
                    l.Position = $"{title}\n{instructions}";
                    r.Small = (l, new Plan
                    {
                        Title = ActivityFeed.Trim(title, 80), Summary = ActivityFeed.Trim(instructions, 400), Decision = I18n.T("Küçük iş: tartışma yapılmadı, tek ajan yapıyor."),
                        Tasks = [new() { Id = "t1", Title = ActivityFeed.Trim(title, 80), Instructions = instructions, Size = "S", Tier = "strong", Effort = "medium", Why = I18n.T("Tek ajanın bitirebileceği net bir iş.") }],
                    });
                    return false;
                }
                if (d.Str("kind") == "resume" && open != null)
                {
                    await Alone();
                    if (d.Str("answer") is { Length: > 0 } word) Say(r, l, "text", word);
                    Show(r, l, "idle", "");
                    Reopen(r, open);
                    return false;
                }
                if (d.Str("kind") is "answer" or "schedule" && !string.IsNullOrWhiteSpace(d.Str("answer")))
                {
                    await Alone();
                    lock (r) r.Handled = l.Seen;
                    if (d.Str("kind") == "schedule") Plan(r, d);
                    Say(r, l, "text", d.Str("answer")!);
                    Show(r, l, "done", "");
                    return true;
                }
                break;
            }
            foreach (var (l, task) in calls)
                if (await SettleAsync(r, l, task, r.Ct) is { } d)
                {
                    l.Position = $"{d.Str("summary")}\n{d.Str("approach")}\nRisks: {string.Join("; ", d.Strings("risks"))}";
                    Say(r, l, "proposal", $"**{d.Str("summary")}**\n\n{d.Str("approach")}" +
                        (d.Strings("risks") is { Count: > 0 } k ? "\n\n**Riskler**\n" + string.Join('\n', k.Select(x => "- " + x)) : ""));
                }
            if (r.Leads.Any(l => !l.Out && l.Position != "")) return false;
            await WaitForQuotaAsync(r);
        }
    }

    void Plan(Run r, JsonElement d)
    {
        var x = d.Obj("schedule") ?? throw new RunFailed(I18n.T("Zamanlama bilgisi eksik geldi. Zamanlanmış sekmesinden kendiniz ekleyebilirsiniz."));
        var s = new Schedule
        {
            ProjectId = r.Project.Id, Title = ActivityFeed.Trim(x.Str("title"), 60), Request = x.Str("request") ?? "", Time = x.Str("time") ?? "",
            Days = x.Obj("days") is { ValueKind: JsonValueKind.Array } days ? [.. days.EnumerateArray().Where(n => n.ValueKind == JsonValueKind.Number).Select(n => n.GetInt32()).Where(n => n is >= 0 and <= 6).Distinct().Order()] : [],
        };
        s.NextAt = s.Next(DateTimeOffset.UtcNow);
        if (s.Title == "" || s.Request == "" || s.NextAt is null || ScheduleAdded is null) throw new RunFailed(I18n.T("Zamanlama kurulamadı. Zamanlanmış sekmesinden kendiniz ekleyebilirsiniz."));
        ScheduleAdded(s);
    }

    sealed class Box(Task<JsonElement?> reply) { public Task<JsonElement?> Reply = reply; }

    /// <summary>Gets a lead's proposal. While the reply is a question, passes it to the user and asks the lead again.</summary>
    async Task<JsonElement?> SettleAsync(Run r, Lead l, Box box, CancellationToken ct)
    {
        for (var asked = 0; await box.Reply is { } d && d.Str("kind") == "question" && Asked.From(d, d.Str("answer")) is { Count: > 0 } questions; )
        {
            bool news;
            lock (r) news = r.Notes.Count > l.Seen; // What the user said meanwhile may already answer it.
            if (!news)
            {
                if (asked++ == 3) return d;
                Show(r, l, "idle", I18n.T("Yanıtınızı bekliyor"));
                var answers = await Task.WhenAll(questions.Select(q => AskUserAsync(r, l.Account.Provider, l.Name, l.AgentId, q.Text, null, ct, asked: q)));
                lock (r) r.Notes.AddRange(questions.Zip(answers, (q, a) => Prompts.Note(q.Text, a)));
            }
            box.Reply = AskLeadAsync(r, l, "thinking", Prompts.GoOn, Prompts.ProposalSchema, ct);
        }
        return await box.Reply;
    }

    async Task DebateAsync(Run r)
    {
        for (var round = 1; round <= S.DebateRounds; round++)
        {
            var on = r.Leads.Where(l => !l.Out && l.Position != "").ToList();
            if (on.Count < 2) return;
            feed.Run(r.Id, "debate", I18n.T("Tartışma, {0}. tur", round));
            var before = on.ToDictionary(l => l, l => l.Position);
            var replies = await Task.WhenAll(on.Select(async l => (Lead: l, Data: await AskLeadAsync(r, l, "debating",
                Prompts.Critique(before[l], string.Join("\n\n", on.Where(o => o != l).Select(o => $"## {o.Name}\n{before[o]}"))), Prompts.CritiqueSchema, r.Ct))));
            foreach (var (l, data) in replies)
                if (data is { } d)
                {
                    if (d.Str("revisedApproach") is { Length: > 0 } rev) l.Position = rev;
                    Say(r, l, "critique", d.Str("critique") ?? "", I18n.T("{0}. tur", round), d.Bool("agree") ? I18n.T("Uzlaştı") : I18n.T("İtirazı var"));
                }
            var questions = replies.SelectMany(x => Asked.From(x.Data, x.Data?.Str("question")).Select(q => (x.Lead, Asked: q))).ToList();
            var answers = await Task.WhenAll(questions.Select(q => AskUserAsync(r, q.Lead.Account.Provider, q.Lead.Name, q.Lead.AgentId, q.Asked.Text, null, r.Ct, asked: q.Asked)));
            lock (r) r.Notes.AddRange(questions.Zip(answers, (q, a) => Prompts.Note(q.Asked.Text, a)));
            if (replies.All(x => x.Data is null || x.Data.Value.Bool("agree"))) return;
        }
    }

    string Team()
    {
        var now = DateTimeOffset.UtcNow;
        var inUse = accounts.ActiveReady();
        return string.Join('\n', inUse.Select(a => $"- {a.Provider}: {QuotaLeft(a, now)}")) + "\n" + Roster();
    }
    static string QuotaLeft(Account a, DateTimeOffset now) => a.Quota?.Remaining(now) is { } q ? $"{q:0}% left in its tightest window" + (a.Quota.Tightest(now)?.ResetsAt is { } at && at > now ? $", resets in {(at - now).TotalHours:0.#} h" : "") : "remaining quota unknown";

    /// <summary>Every signed-in account, so that agents know of each other's accounts and can name one.</summary>
    string Roster()
    {
        var now = DateTimeOffset.UtcNow;
        var inUse = accounts.ActiveReady();
        return "The user's signed-in accounts:\n" + string.Join('\n', accounts.All.Where(a => a.Status == "ready" && accounts.Providers.ContainsKey(a.Provider))
            .Select(a => $"- \"{a.Label}\" ({a.Provider}): {(inUse.Contains(a) ? "in use for new work" : "signed in, not in use")}, {QuotaLeft(a, now)}"));
    }

    /// <summary>The Claude account the user named for a task, while it has quota.</summary>
    Account? Named(PlanTask t) => t.Account is not { Length: > 0 } name ? null : accounts.All.Find(a => a.Provider == "claude" && a.Status == "ready"
        && a.Label.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase) && a.Quota?.Exhausted(DateTimeOffset.UtcNow) != true);

    string Models() => string.Join("; ", accounts.ActiveReady().Select(a =>
        $"{a.Provider}: " + string.Join(", ", new[] { "light", "standard", "strong" }.Select(tier => $"{tier} = {accounts.ModelFor(a.Provider, new PlanTask { Tier = tier }) ?? "default model"}"))));

    async Task<ChatMessage?> PlanAsync(Run r)
    {
        string? problem = null;
        Lead? author = null;
        while (true)
        {
            feed.Run(r.Id, "plan", I18n.T("Plan hazırlanıyor"));
            var positions = string.Join("\n\n", r.Leads.Where(l => l.Position != "").Select(l => $"## {l.Name}\n{l.Position}"));
            Plan? plan = null;
            var covered = 0;
            if (r.Small is { } small) (author, plan, covered, r.Small) = (small.By, small.Plan, small.By.Seen, null);
            for (var attempt = 0; plan is null && attempt < 3; attempt++)
            {
                lock (r) covered = r.Notes.Count;
                var (lead, data) = await AskAnyAsync(r, "thinking", l => Prompts.Plan(Before(r, l), r.Request, positions, Team(), Models(), S.MaxParallel, problem),
                    Prompts.PlanSchema(accounts.ActiveReady().Select(a => a.Provider)), author);
                author = lead;
                var candidate = data.Deserialize<Plan>(Json.Options)!;
                foreach (var t in candidate.Tasks) t.Files = [.. t.Files.Select(f => Relative(r.Project.Path, f))];
                if (Allocator.Validate(candidate) is { } bad) { problem = bad; continue; }
                plan = candidate;
                var critic = r.Leads.FirstOrDefault(l => l != lead && !l.Out);
                if (critic is null || attempt == 2) break;
                if (await AskLeadAsync(r, critic, "reviewing", Prompts.PlanReview(Prompts.Render(plan)), Prompts.PlanReviewSchema, r.Ct) is not { } v || v.Bool("approve"))
                {
                    if (!critic.Out) Say(r, critic, "critique", I18n.T("Planı onaylıyorum."), I18n.T("Plan denetimi"), I18n.T("Uzlaştı"));
                    break;
                }
                Say(r, critic, "critique", v.Str("objections") ?? "", I18n.T("Plan denetimi"), I18n.T("İtirazı var"));
                if (attempt == 1) break; // One revision is enough; what is left is shown to the user with the plan.
                problem = $"{v.Str("objections")}\n\nThe rejected plan:\n{Prompts.Render(plan)}";
            }
            if (plan is null) throw new RunFailed(I18n.T("Geçerli bir plan çıkarılamadı:") + " " + problem);

            lock (r) plan.Request = r.FullRequest;
            Preview(plan);
            foreach (var l in r.Leads.Where(l => !l.Out)) Show(r, l, "idle", "");
            var msg = new ChatMessage { Author = "agent", Kind = "plan", AgentId = author!.AgentId, Provider = author!.Account.Provider, Name = author.Name, Text = plan.Summary, Plan = plan };
            var ask = S.ApprovePlan && !r.Auto;
            List<string> late;
            lock (r)
            {
                late = r.Notes.Skip(covered).ToList();
                r.Handled = r.Notes.Count;
                if (late.Count == 0) { r.PlanMessage = msg; if (ask) r.Approval = new(TaskCreationOptions.RunContinuationsAsynchronously); else r.Phase = "build"; }
            }
            if (late.Count > 0)
            {
                problem = $"The user has since written: {string.Join('\n', late)}\n\nThe previous plan:\n{Prompts.Render(plan)}";
                continue;
            }
            if (!ask) { plan.Approved = true; Post(r.Conv, msg); return msg; }
            Post(r.Conv, msg);
            feed.Run(r.Id, "approval", I18n.T("Plan onayınızı bekliyor"));
            SetStatus(r.Conv, "approval");
            var (ok, feedback) = await r.Approval!.Task.WaitAsync(r.Ct);
            lock (r) { r.Approval = null; if (ok) r.Phase = "build"; }
            SetStatus(r.Conv, "running");
            if (ok) { lock (r.Conv.Gate) plan.Approved = true; Post(r.Conv, msg); return msg; }
            if (feedback == "") { Post(r.Conv, new ChatMessage { Kind = "notice", Text = I18n.T("Plan reddedildi.") }); return null; }
            Post(r.Conv, FromUser(r.Conv, feedback));
            r.Request += "\n\nAdditional instruction from the user on the plan: " + feedback;
            problem = $"The user asked for this change: {feedback}\n\nThe previous plan:\n{Prompts.Render(plan)}";
        }
    }

    static string Relative(string root, string file)
    {
        if (!Path.IsPathRooted(file) || file.IndexOfAny(['*', '?']) >= 0) return file.Replace('\\', '/');
        var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
        return rel == "." ? "**" : rel;
    }

    async Task BuildAsync(Run r, ChatMessage msg)
    {
        var plan = msg.Plan!;
        var root = r.Project.Path;
        lock (r) (r.PlanMessage, r.Phase) = (msg, "build");
        var scan = ProjectFiles.Scan(root);
        string? before = null;
        feed.Run(r.Id, "build", plan.Title);
        try { before = await Snapshots.TakeAsync(r.Project); }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            Post(r.Conv, new ChatMessage { Kind = "notice", Text = I18n.T("Bu çalışmanın değişiklikleri geri alınamayacak, çünkü dosyaların önceki hali kaydedilemedi:") + " " + e.Message });
        }
        async Task<ChangeSet?> ChangesAsync()
        {
            if (before is null) return null;
            try { return await Snapshots.CompareAsync(r.Project, before, await Snapshots.TakeAsync(r.Project)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }
        List<string> Lines(ChangeSet? c) => c?.Files.Select(f => $"{(f.Status == "A" ? "+" : f.Status == "D" ? "-" : "~")} {f.Path}").ToList() ?? ProjectFiles.Diff(scan, ProjectFiles.Scan(root));

        var finished = false;
        void Finish(Account? by, string text, ChangeSet? changes, params string[] tags)
        {
            var lines = changes is null ? Lines(null) : [];
            var files = lines.Count == 0 ? "" : "\n\n" + I18n.T("**Değişen dosyalar ({0})**", lines.Count) + "\n" + string.Join('\n', lines.Take(40).Select(c => $"- `{c}`")) + (lines.Count > 40 ? ("\n" + I18n.T("- … ve {0} dosya daha", lines.Count - 40)) : "");
            var left = r.Skipped.Distinct().ToList();
            r.Skipped.Clear();
            if (left.Count > 0) files = "\n\n" + I18n.T("**İzin gelmediği için atlanan adımlar**") + "\n" + string.Join('\n', left.Select(x => "- " + x)) + files;
            finished = true;
            Dictionary<string, TokenUsage> usage;
            lock (r) usage = new(r.Usage);
            Post(r.Conv, new ChatMessage
            {
                Author = "agent", Kind = "final", Provider = by?.Provider, Name = by is null ? I18n.T("Orkestratör") : Name(by.Provider), AgentId = by is null ? null : r.Id + "-review",
                Text = text + files, Tags = [.. tags], Changes = changes is { Files.Count: > 0 } ? changes : null, Usage = usage,
            });
        }
        // Ends the build, unless a message from the user has brought more work.
        bool Leave()
        {
            lock (r)
            {
                if (r.Triaging > 0 || Allocator.Ready(plan).Count > 0) return false;
                r.Phase = "talk";
                return true;
            }
        }

        try
        {
            for (var round = 0; ; )
            {
                feed.Run(r.Id, "build", plan.Title);
                await ExecuteAsync(r, msg);
                var failed = plan.Tasks.Where(t => !t.Finished).ToList();
                if (failed.Count > 0)
                {
                    if (!Leave()) continue;
                    Post(r.Conv, new ChatMessage { Kind = "error", Text = I18n.T("Bazı görevler tamamlanamadı:") + "\n" + string.Join('\n', failed.Select(t => $"- {t.Title}: {t.Result ?? I18n.T("bağlı olduğu görev bitmedi")}")) });
                    return;
                }
                if (S.ReviewRounds == 0) { if (!Leave()) continue; Finish(null, I18n.T("Tüm görevler tamamlandı."), await ChangesAsync()); return; }

                feed.Run(r.Id, "review", I18n.T("Sonuç denetleniyor"));
                var changes = await ChangesAsync();
                var review = await ReviewAsync(r, plan, Lines(changes));
                var issues = review?.Data.Obj("issues")?.EnumerateArray().ToList() ?? [];
                var good = review is { } ok && (ok.Data.Bool("ok") || issues.Count == 0);
                if (review is not { } v || good || round >= S.ReviewRounds)
                {
                    if (!Leave()) continue; // The new work is reviewed together with the rest.
                    changes = await ChangesAsync(); // The reviewer's checks can leave files behind.
                    if (review is not { } w) Finish(null, I18n.T("Tüm görevler tamamlandı, ancak denetim yapılamadı."), changes);
                    else if (good) Finish(w.Account, w.Data.Str("summary") ?? "", changes);
                    else Finish(w.Account, Text(w.Data), changes, I18n.T("Açık sorunlar var"));
                    return;
                }
                string Text(JsonElement d) => $"{d.Str("summary")}\n\n{string.Join('\n', issues.Select(i => $"- **{i.Str("title")}**: {i.Str("detail")}"))}";
                Post(r.Conv, new ChatMessage { Author = "agent", Kind = "review", AgentId = r.Id + "-review", Provider = v.Account.Provider, Name = Name(v.Account.Provider), Text = Text(v.Data), Tags = [I18n.T("Düzeltme gerekiyor")] });
                round++;
                AddTasks(r, plan, issues.Select((i, n) => new PlanTask
                {
                    Id = $"fix{round}-{n + 1}", Title = I18n.T("Düzelt:") + " " + i.Str("title"), Size = "S", Why = I18n.T("Denetimde bulunan sorun."),
                    Instructions = "A reviewer found this problem in the finished work. Fix it.\n" + i.Str("detail"),
                    Files = [.. i.Strings("files").Select(f => Relative(root, f)).Where(f => !f.Contains(".."))],
                }));
                Post(r.Conv, msg);
            }
        }
        finally
        {
            // Stopped or failed: what was done so far can still be looked at and undone.
            if (!finished && await ChangesAsync() is { Files.Count: > 0 } partial)
                Post(r.Conv, new ChatMessage { Kind = "changes", Name = I18n.T("Orkestratör"), Text = I18n.T("Çalışma bitmeden yapılan değişiklikler"), Changes = partial, Usage = new(r.Usage) });
        }
    }

    // The scheduler reads the list without a lock, so it is replaced, never changed in place.
    void AddTasks(Run r, Plan plan, IEnumerable<PlanTask> tasks)
    {
        lock (r.Conv.Gate)
        {
            foreach (var t in tasks)
            {
                var id = t.Id;
                for (var n = 2; plan.Tasks.Any(x => x.Id == t.Id); n++) t.Id = $"{id}-{n}";
                plan.Tasks = [.. plan.Tasks, t];
            }
            Preview(plan);
        }
    }

    // ---- messages during the build ----

    /// <summary>Lets a lead decide what a user message changes in the running plan, and applies it.</summary>
    async Task TriageAsync(Run r, string text)
    {
        var msg = r.PlanMessage!;
        var plan = msg.Plan!;
        foreach (var l in r.Leads) if (l.Account.Status == "ready" && l.Account.Quota?.Exhausted(DateTimeOffset.UtcNow) != true) l.Out = false;
        string OpenQuestions()
        {
            lock (r.Conv.Gate) return string.Join('\n', r.Conv.Messages.Where(m => m.Question is { State: "open", Choices: null } && r.Asked.ContainsKey(m.Id)).Select(m => $"- task [{plan.Tasks.Find(t => t.AgentId == m.AgentId)?.Id}]: {m.Text}{(m.Question!.Options is { } o ? $" (offered: {string.Join(" | ", o.Select(x => x.Label))})" : "")}"));
        }
        // The leads take turns, so each is told what the others have said to the user since.
        string Recent() { lock (r.Conv.Gate) return Board.Said([.. r.Conv.Messages.SkipWhile(m => m != msg)], 14); }
        string? problem = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var (lead, d) = await AskAnyAsync(r, "thinking",
                l => People.Note(accounts.ActiveReady().Select(x => x.Provider), plan) + $"{Roster()}\nYou yourself run on the account \"{l.Account.Label}\".\n\n" + Prompts.Interject(r.Request, plan, Models(), text, OpenQuestions(), StepsNow(plan), Recent()) + (problem is null ? "" : "\nYour previous reply was rejected for this reason: " + problem),
                Prompts.InterjectSchema(accounts.ActiveReady().Select(a => a.Provider)));
            var added = d.Obj("newTasks")?.Deserialize<List<PlanTask>>(Json.Options) ?? [];
            foreach (var t in added) t.Files = [.. t.Files.Select(f => Relative(r.Project.Path, f))];
            if (added.Count > 0 && Allocator.Validate(new Plan { Tasks = [.. plan.Tasks, .. added] }) is { } bad) { problem = bad; continue; }

            var cancel = d.Strings("cancel");
            List<PlanTask> gone;
            lock (r.Conv.Gate)
            {
                gone = [.. plan.Tasks.Where(t => cancel.Contains(t.Id) && !t.Finished)];
                foreach (var t in gone)
                {
                    (t.Status, t.Result) = ("skipped", I18n.T("İsteğiniz üzerine iptal edildi."));
                    if (r.TaskCts.TryGetValue(t.Id, out var cts)) cts.Cancel();
                }
            }
            AddTasks(r, plan, added);
            if (gone.Count + added.Count > 0)
                Tell(r, plan, null, "The user changed the plan." + string.Concat(gone.Select(t => $" Cancelled: \"{Prompts.Number(plan, t)}\" ({t.Title}).")) + string.Concat(added.Select(t => $" New: \"{Prompts.Number(plan, t)}\" ({t.Title}).")));
            foreach (var a in d.Obj("answers")?.EnumerateArray().ToList() ?? [])
            {
                string? open;
                lock (r.Conv.Gate) open = r.Conv.Messages.Find(m => m.Question is { State: "open", Choices: null } && m.AgentId == plan.Tasks.Find(t => t.Id == a.Str("taskId"))?.AgentId)?.Id;
                if (open != null && a.Str("answer") is { Length: > 0 } words && r.Asked.TryGetValue(open, out var q)) q.TrySetResult(words);
            }
            foreach (var f in d.Obj("forward")?.EnumerateArray().ToList() ?? [])
                if (plan.Tasks.Find(t => t.Id == f.Str("taskId")) is { } t && f.Str("message") is { Length: > 0 } m)
                    Background(r, () => ForwardAsync(r, msg, t, m));
            if (d.Str("reply") is { Length: > 0 } reply) Say(r, lead, "text", reply);
            Show(r, lead, "idle", "");
            Post(r.Conv, msg);
            return;
        }
        throw new RunFailed(I18n.T("Plan bu mesaja göre güncellenemedi.") + " " + problem);
    }

    async Task ForwardAsync(Run r, ChatMessage msg, PlanTask t, string text)
    {
        Steering? steering = null;
        lock (r.Conv.Gate)
        {
            // A task that has not started, or is asked again after a question or failure, reads its notes then.
            if (!t.Finished && t.Status != "failed") t.Notes.Add(text);
            if (t.Status is "pending" or "waiting") return;
            if (t.Status is "running" or "asking") r.Steer.TryGetValue(t.Id, out steering);
        }
        if (steering != null && await steering.SendAsync(Prompts.Steer(text)))
        {
            if (t.AgentId is { } id) Log(id, "user", text);
            return;
        }
        lock (r.Conv.Gate) if (t.Status is "pending" or "waiting" or "asking" or "running") return;
        AddTasks(r, msg.Plan!, [new PlanTask
        {
            Id = "ek-" + (t.Id.Length > 16 ? t.Id[..16] : t.Id), Title = "Ek: " + t.Title, Size = "S", Tier = t.Tier, Effort = t.Effort, Files = t.Files, DependsOn = [t.Id], Why = I18n.T("Mesajınız geldiğinde görev bitmişti."),
            Instructions = "This task was already finished when the user asked for a change to it. Make the change.\nThe finished task: " + t.Title + "\nThe user's message: " + text,
        }]);
        Post(r.Conv, msg);
    }

    // ---- scheduler ----

    void Pulse() => Interlocked.Exchange(ref _pulse!, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    async Task ExecuteAsync(Run r, ChatMessage msg)
    {
        var plan = msg.Plan!;
        var active = new List<Task>();
        try
        {
            while (true)
            {
                r.Ct.ThrowIfCancellationRequested();
                var pulse = _pulse.Task;
                active.RemoveAll(t => t.IsCompleted);
                var now = DateTimeOffset.UtcNow;
                var changed = false;
                DateTimeOffset? wake = null;
                while (plan.Tasks.Count(t => t.Status == "running") < S.MaxParallel && Allocator.Ready(plan) is { Count: > 0 } ready)
                {
                    var pool = accounts.ActiveReady();
                    if (pool.Count == 0) throw new RunFailed(I18n.T("Kullanılabilir hesap kalmadı. Yeniden giriş yaptıktan sonra Devam et'e basın."));
                    // The most important task may not fit any account now while a smaller one does.
                    var (task, account) = ready.Select(t => (t, Allocator.Pick(t, Named(t) is { } named ? [named] : pool, _load.Values.ToList(), S.MaxPerProvider, now))).FirstOrDefault(x => x.Item2 != null);
                    if (account is null)
                    {
                        if (active.Count > 0) break;
                        wake = Allocator.NextReset(pool, now);
                        // Another project may be using the accounts; its end pulses this loop.
                        if (wake is null || wake <= now) wake = now.AddSeconds(30);
                        else foreach (var t in ready.Where(t => t.Status != "waiting"))
                        {
                            lock (r.Conv.Gate) (t.Status, t.Result) = ("waiting", I18n.T("Kota bekleniyor, {0}", wake.Value.ToLocalTime().ToString("g", I18n.Culture)));
                            feed.Agent(new(r.Id, $"{r.Id}-{t.Id}", t.Title, pool[0].Provider, "worker", "waiting_quota", t.Result!, t.Id) { Seat = People.Worker(plan, t), Tier = t.Tier });
                            changed = true;
                        }
                        break;
                    }
                    lock (r.Conv.Gate)
                    {
                        (task.Status, task.Provider, task.AssignedTo, task.StartedAt, task.Result) = ("running", account.Provider, account.Label, DateTimeOffset.UtcNow, null);
                        task.Attempts++;
                        task.AssignReason = Allocator.Explain(task, account, pool, Name, now);
                        (task.Before, task.AgentId) = (task.Attempts > 1 ? task.AgentId : null, $"{r.Id}-{task.Id}");
                        r.Steer[task.Id] = new();
                        r.TaskCts[task.Id] = CancellationTokenSource.CreateLinkedTokenSource(r.Ct);
                    }
                    var ticket = Guid.NewGuid();
                    _load[ticket] = (account.Id, task.Size);
                    active.Add(Task.Run(async () =>
                    {
                        try { await WorkAsync(r, msg, task, account, ticket); }
                        finally { _load.TryRemove(ticket, out _); Pulse(); }
                    }));
                    changed = true;
                }
                if (changed) Post(r.Conv, msg);
                HandOver(r, plan, now);
                if (S.Help) Help(r, msg, now);
                if (active.Count == 0 && wake is null) lock (r) if (r.Triaging == 0) return; // Nothing runs and nothing can start.
                var waits = new List<Task>(active) { pulse };
                if (wake is { } w) waits.Add(Task.Delay(Min(w - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(50), MaxWait), r.Ct));
                await await Task.WhenAny(waits);
            }
        }
        finally
        {
            if (active.Count > 0) { r.Cts.Cancel(); try { await Task.WhenAll(active); } catch (Exception) { } }
        }
    }

    /// <summary>Moves running tasks to another provider before the quota ends, so that nothing is cut off in the middle.</summary>
    void HandOver(Run r, Plan plan, DateTimeOffset now)
    {
        var pool = accounts.ActiveReady();
        foreach (var t in plan.Tasks.Where(t => t.Status == "running"))
            if ((accounts.All.Find(a => a.Provider == t.Provider && a.Label == t.AssignedTo) ?? pool.Find(a => a.Provider == t.Provider)) is { } from && Allocator.Heir(from, pool, _load.Values.ToList(), S.MaxPerProvider, now) != null
                && r.Steer.TryGetValue(t.Id, out var steering) && r.HandedOver.TryAdd($"{t.Id}/{t.Attempts}", 0))
                Background(r, () => TellAsync(steering, t, Prompts.HandOver));
    }

    /// <summary>Lets an idle provider look for a part of a running task that it can do at the same time.</summary>
    void Help(Run r, ChatMessage msg, DateTimeOffset now)
    {
        var plan = msg.Plan!;
        var running = plan.Tasks.Where(t => t.Status == "running").ToList();
        if (r.Helping || running.Count == 0 || running.Count >= S.MaxParallel) return;
        var load = _load.Values.ToList();
        if (Allocator.Idle(accounts.ActiveReady().Where(a => load.All(x => x.AccountId != a.Id)), now) is not { } helper) return;
        if (running.Where(t => t.Size != "S" && t.PartOf is null && !t.ChosenByUser && t.Provider != helper.Provider && !r.Split.Contains(t.Id)).MaxBy(t => Allocator.Cost(t.Size)) is not { } task) return;
        r.Split.Add(task.Id);
        r.Helping = true;
        var ticket = Guid.NewGuid();
        _load[ticket] = (helper.Id, "S");
        var cts = CancellationTokenSource.CreateLinkedTokenSource(r.Ct);
        Background(r, async () =>
        {
            var search = SplitAsync(r, msg, task, helper, cts.Token);
            // The build must not wait for a search that has become pointless.
            while (!search.IsCompleted) { if (task.Status != "running") cts.Cancel(); await Task.WhenAny(search, Task.Delay(200)); }
            try { await search; }
            catch (Exception) when (!r.Ct.IsCancellationRequested) { } // Help is a bonus: the task goes on as planned.
            finally { cts.Dispose(); _load.TryRemove(ticket, out _); r.Helping = false; }
        });
    }

    async Task SplitAsync(Run r, ChatMessage msg, PlanTask t, Account helper, CancellationToken ct)
    {
        var plan = msg.Plan!;
        var name = Name(helper.Provider);
        var agentId = $"{r.Id}-help-{t.Id}";
        var seat = r.Leads.Find(l => l.Account.Provider == helper.Provider)?.AgentId ?? agentId;
        void Agent(string state, string text, Activity? now = null) => feed.Agent(Now(new(r.Id, seat, name, helper.Provider, "lead", state, text, null) { Seat = People.Lead(helper.Provider) }, now));
        Agent("thinking", I18n.T("\"{0}\" için yardım edebileceği bir parça arıyor", t.Title));
        PlanTask part;
        try
        {
            var model = accounts.ModelFor(helper.Provider, new PlanTask());
            var states = Board.Lines(plan) + "\n" + StepsNow(plan);
            var res = await CallAsync(r, agentId, helper, Prompts.Split(plan, t, states, Models()), Prompts.SplitSchema, Access.ReadOnly, model,
                accounts.Speed(helper.Provider, accounts.EffortFor(helper.Provider, model, "medium", chosen: false)), null, a => { if (a.Kind != "model") Agent("thinking", a.Text, a); }, ct);
            if (!res.Ok || res.Data is not { } d || !d.Bool("possible") || d.Str("title") is not { Length: > 0 } title || d.Str("instructions") is not { Length: > 0 } instructions) return;
            part = new PlanTask
            {
                Id = "yrd-" + (t.Id.Length > 16 ? t.Id[..16] : t.Id), Title = title, Instructions = instructions, Files = [.. d.Strings("files").Select(f => Relative(r.Project.Path, f))],
                Tier = d.Str("tier") ?? "standard", Effort = d.Str("effort") ?? "medium", PreferredProvider = helper.Provider, DependsOn = [.. t.DependsOn], PartOf = t.Id,
                Why = I18n.T("Boştaki ajan, süren görevin bir parçasını aldı."),
            };
        }
        finally { Agent("idle", ""); }
        if (part.Files.Count == 0 || part.Files.Any(f => Allocator.Root(f) == "") || Allocator.Validate(new Plan { Tasks = [.. plan.Tasks, part] }) != null) return;

        var split = Prompts.SplitOff(name, part);
        Steering? steering;
        lock (r.Conv.Gate)
        {
            if (t.Status != "running" || !r.Steer.TryGetValue(t.Id, out steering) || r.HandedOver.ContainsKey($"{t.Id}/{t.Attempts}")
                || plan.Tasks.Any(x => x != t && x.Status is ("running" or "asking") && Allocator.Conflicts(x, part))) return;
            AddTasks(r, plan, [part]);
            // What builds on the task needs both halves.
            foreach (var x in plan.Tasks.Where(x => x != part && x.DependsOn.Contains(t.Id))) x.DependsOn = [.. x.DependsOn, part.Id];
        }
        if (!await TellAsync(steering, t, split))
        {
            // The task ended meanwhile, so nothing was left to split.
            lock (r.Conv.Gate)
            {
                (part.Status, part.Result) = ("skipped", I18n.T("Asıl görev bu sırada bitti."));
                if (r.TaskCts.TryGetValue(part.Id, out var cts)) cts.Cancel();
            }
            Post(r.Conv, msg);
            return;
        }
        lock (r.Conv.Gate) t.Notes.Add(split); // For an agent that takes the task over later.
        Post(r.Conv, new ChatMessage { Kind = "notice", Provider = helper.Provider, Text = I18n.T("{0} boştaydı, \"{1}\" görevinin bir parçasını aldı: {2}", name, t.Title, part.Title) });
        Post(r.Conv, msg);
    }

    async Task WorkAsync(Run r, ChatMessage msg, PlanTask t, Account account, Guid ticket)
    {
        var plan = msg.Plan!;
        var agentId = t.AgentId!;
        var ct = r.TaskCts[t.Id].Token;
        var model = accounts.ModelFor(account.Provider, t);
        var effort = accounts.EffortFor(account.Provider, model, t.Effort, t.ChosenByUser);
        if (!t.ChosenByUser) effort = accounts.Speed(account.Provider, effort)!;
        (t.UsedModel, t.UsedEffort, t.UsedFast) = (model, effort, S.Fast && (account.Provider != "claude" || !t.ChosenByUser));
        Post(r.Conv, msg);
        void Agent(string state, string text, Activity? now = null) => feed.Agent(Now(new(r.Id, agentId, t.Title, account.Provider, "worker", state, text, t.Id, t.UsedModel, effort) { Seat = People.Worker(plan, t), Tier = t.Tier, Account = account.Label, Fast = t.UsedFast }, now));
        Agent("coding", t.Title);
        var outside = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void OnActivity(Activity a)
        {
            if (a.Kind == "model") { if (t.UsedModel != a.Text) { t.UsedModel = a.Text; Post(r.Conv, msg); } return; }
            if (a.Helper is null) Agent("coding", a.Text, a);
            if (a.Path is null) return;
            var rel = Path.GetRelativePath(r.Project.Path, Path.GetFullPath(a.Path, r.Project.Path)).Replace('\\', '/');
            if (!Allocator.InScope(t, rel)) lock (outside) outside.Add(rel);
        }

        // A question about a step can wait for hours too. The agent keeps its place in the work, and its slot goes to other tasks.
        var open = 0;
        async Task<string> Pause(Func<Task<string>> ask)
        {
            void Change(int by, string from, string to)
            {
                lock (r.Conv.Gate)
                {
                    open += by;
                    if (open != (by > 0 ? 1 : 0) || t.Status != from) return;
                    t.Status = to;
                    if (by > 0) _load.TryRemove(ticket, out _); else _load[ticket] = (account.Id, t.Size);
                }
                Agent(by > 0 ? "idle" : "coding", by > 0 ? I18n.T("Yanıtınızı bekliyor") : t.Title);
                Post(r.Conv, msg);
                Pulse();
            }
            Change(1, "running", "asking");
            try { return await ask(); }
            finally { Change(-1, "asking", "running"); }
        }

        AgentResult res;
        string? session = null;
        var told = 0;
        var earlier = t.Before is { } b ? Past.Steps(store.ReadLog(b)) is { Length: > 0 } here ? here : t.Trail ?? "" : "";
        var heard = r.News.Count;
        var transcript = store.Transcript(r.Conv);
        try
        {
            while (true)
            {
                string prompt;
                var words = r.Words(plan);
                lock (r.Conv.Gate)
                {
                    prompt = session is null
                        ? Prompts.Work(plan, t, string.Join('\n', plan.Tasks.Where(x => t.DependsOn.Contains(x.Id)).Select(x => $"- [{x.Id}] {x.Title}: {x.Result}")), store.Attachments.Note(r.Conv.Id, r.Conv.Messages.SelectMany(m => m.Files ?? [])), words, transcript, earlier, Board.Decisions(r.Conv.Messages, plan))
                        : Prompts.Answered(t.Notes.Skip(told), r.News.Skip(heard));
                    told = t.Notes.Count;
                }
                res = await CallAsync(r, agentId, account, prompt, Prompts.WorkSchema, Access.Write, model, effort, session, OnActivity, ct, r.Steer[t.Id], t.Title, Pause, t.UsedFast,
                    list => { lock (r.Conv.Gate) t.Steps = list; Post(r.Conv, msg); });
                lock (r.Conv.Gate) if (res.Usage is { } u) t.Usage += u;
                if (!res.Ok || res.Data?.Str("status") != "needs_input" || Asked.From(res.Data, res.Data?.Str("question")) is not { Count: > 0 } questions || res.SessionId is null || t.Questions >= 3) break;

                // Waiting for a person can take hours, so the slot goes to other tasks meanwhile.
                session = res.SessionId;
                heard = r.News.Count;
                lock (r.Conv.Gate) { ct.ThrowIfCancellationRequested(); t.Status = "asking"; t.Questions++; }
                _load.TryRemove(ticket, out _);
                Agent("idle", I18n.T("Yanıtınızı bekliyor"));
                Post(r.Conv, msg);
                // A question alone leaves out what was done and where it is.
                if (new[] { res.Data?.Str("report"), res.Data?.Str("summary") }.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) is { } sofar)
                    Post(r.Conv, new ChatMessage { Author = "agent", Kind = "report", AgentId = agentId, Provider = account.Provider, Name = Name(account.Provider), Text = sofar, Tags = [I18n.T("Yanıtınızı bekliyor")] });
                Pulse();
                var answers = await Task.WhenAll(questions.Select(q => AskUserAsync(r, account.Provider, Name(account.Provider), agentId, q.Text, t.Title, ct, asked: q)));
                lock (r.Conv.Gate)
                {
                    ct.ThrowIfCancellationRequested();
                    t.Notes.AddRange(questions.Zip(answers, (q, a) => Prompts.Note(q.Text, a)));
                    t.Status = "running";
                    // The limit is for an agent that keeps asking while nobody decides; a user who answers may be asked again.
                    if (answers.Any(a => a != "")) t.Questions = 0;
                    r.Steer[t.Id] = new();
                }
                if (questions.Zip(answers).Where(x => x.Second != "").Select(x => $"The user decided something that an agent asked. Question: {ActivityFeed.Trim(x.First.Text, 500)} Answer: {ActivityFeed.Trim(x.Second, 700)}").ToList() is { Count: > 0 } decided) Tell(r, plan, t, string.Join('\n', decided));
                _load[ticket] = (account.Id, t.Size);
                Agent("coding", t.Title);
                Post(r.Conv, msg);
            }
        }
        catch (OperationCanceledException) when (!r.Ct.IsCancellationRequested) // The user no longer wants this task.
        {
            Agent("idle", I18n.T("İptal edildi"));
            Post(r.Conv, msg);
            return;
        }

        var passed = false;
        lock (r.Conv.Gate)
        {
            t.FinishedAt = DateTimeOffset.UtcNow;
            if (outside.Count > 0) t.Warning = I18n.T("Kapsam dışı dosya değişti:") + " " + string.Join(", ", outside);
            if (t.Status == "skipped") { }
            else if (res.Ok && res.Data?.Str("status") == "done")
            {
                t.Status = "done";
                t.Trail = null;
                t.Result = res.Data?.Str("summary") + (res.Data?.Str("notes") is { Length: > 0 } n ? "\nNot: " + n : "");
            }
            else if (res.Ok && res.Data?.Str("status") == "handover" && r.HandedOver.ContainsKey($"{t.Id}/{t.Attempts}"))
            {
                t.Notes.Add($"The agent before you stopped because its usage limit ran low. Done so far: {res.Data?.Str("summary")} Left to do: {res.Data?.Str("notes")}");
                (t.Status, t.Result, t.Avoid) = ("pending", null, account.Provider);
                passed = true;
            }
            // A small model sometimes gives up on work that a larger one can do.
            else if (res.Ok && t.Attempts < 2 && t.Model is null && t.Tier != "strong")
            {
                t.Notes.Add("An earlier attempt gave up and said: " + (res.Data?.Str("notes") is { Length: > 0 } n ? n : res.Data?.Str("summary")));
                t.Status = "pending";
                t.Tier = t.Tier == "light" ? "standard" : "strong";
                if (t.Effort == "low") t.Effort = "medium";
                t.Warning = I18n.T("İlk deneme tamamlanamadı, bir üst model seviyesiyle yeniden denendi.");
            }
            else if (res.Ok) { t.Status = "failed"; t.Result = new[] { res.Data?.Str("status") == "needs_input" ? string.Join('\n', Asked.From(res.Data, res.Data?.Str("question")).Select(q => q.Text)) : null, res.Data?.Str("notes"), res.Data?.Str("question"), res.Data?.Str("summary") }.FirstOrDefault(x => !string.IsNullOrEmpty(x)); }
            // Quota and sign-in problems belong to the account, so the task goes back to the queue for another provider.
            else if (res.Failure is Failure.Quota or Failure.Auth) { t.Status = "pending"; t.Result = null; }
            else
            {
                t.Status = t.Attempts < 2 ? "pending" : "failed";
                t.Result = ActivityFeed.Trim(res.Text, 600);
                // The account may not have access to the chosen model, so the second attempt leaves the choice to the CLI.
                if (t.Status == "pending" && model != null) { t.ModelFallback = true; t.Warning = I18n.T("{0} ile ilk deneme başarısız oldu, aracın varsayılan modeliyle yeniden denendi.", model); }
            }
        }
        if (t.Status is "done" or "failed") Tell(r, plan, t, $"\"{Prompts.Number(plan, t)}\" ({t.Title}) {(t.Status == "done" ? "is done" : "could not be completed")}. {ActivityFeed.Trim(t.Result, 500)}{(t.Warning is null ? "" : " " + t.Warning)}");
        if (res.Failure is Failure.Auth && accounts.ActiveReady().Count > 0)
            Post(r.Conv, new ChatMessage { Kind = "notice", Provider = account.Provider, Text = I18n.T("{0} oturumu kapandı. \"{1}\" başka bir hesapla sürecek. Bu hesabı yeniden kullanmak için Hesaplar'dan giriş yapın.", account.Label, t.Title) });
        if (res.Failure is Failure.Quota)
        {
            var next = accounts.ActiveReady().Find(a => a.Provider == account.Provider && a.Id != account.Id);
            Post(r.Conv, new ChatMessage { Kind = "notice", Provider = account.Provider, Text = next != null ? I18n.T("{0} kotası doldu. \"{1}\" {2} ile kaldığı yerden sürecek.", account.Label, t.Title, next.Label)
                : I18n.T("{0} kotası doldu. \"{1}\" uygun bir sağlayıcıya aktarılacak ya da kota sıfırlanınca sürecek.", Name(account.Provider), t.Title) });
        }
        if (passed) Post(r.Conv, new ChatMessage { Kind = "notice", Provider = account.Provider, Text = I18n.T("{0} kotası bitmek üzere. \"{1}\" kaldığı yerden başka bir sağlayıcıyla sürüyor.", Name(account.Provider), t.Title) });
        // The end of the work has a message of its own, so a plan with one task needs no second one unless nobody reviews it.
        if (t.Status is "done" or "failed" && (plan.Tasks.Count > 1 || S.ReviewRounds == 0) && (res.Data?.Str("report") is { Length: > 0 } own ? own : t.Result) is { Length: > 0 } report)
            Post(r.Conv, new ChatMessage { Author = "agent", Kind = "report", AgentId = agentId, Provider = account.Provider, Name = Name(account.Provider), Text = report, Tags = [t.Status == "done" ? I18n.T("Tamamlandı") : I18n.T("Tamamlanamadı")] });
        Agent(t.Status switch { "done" => "done", "failed" => "error", _ => res.Failure == Failure.Quota ? "waiting_quota" : "idle" }, t.Result ?? "");
        Post(r.Conv, msg);
    }

    static string Decided(Run r, Plan plan) { lock (r.Conv.Gate) return Board.Decisions(r.Conv.Messages, plan); }

    async Task<(Account Account, JsonElement Data)?> ReviewAsync(Run r, Plan plan, List<string> changed)
    {
        var results = string.Join('\n', plan.Tasks.Select(t => $"- [{t.Id}] \"{Prompts.Number(plan, t)}\": {t.Title} ({t.Status}, {t.Provider}): {t.Result}{(t.Warning is null ? "" : " WARNING: " + t.Warning)}"));
        var prompt = Prompts.Review(r.FullRequest + (Decided(r, plan) is { Length: > 0 } decided ? "\nWhat the user decided when agents asked:\n" + decided : ""), plan, results, changed.Count == 0 ? "(none)" : string.Join('\n', changed.Take(200)));
        var now = DateTimeOffset.UtcNow;
        // Prefer whoever wrote the least of it: a different model catches more than the author does.
        var order = accounts.ActiveReady().Where(a => a.Quota?.Exhausted(now) != true)
            .OrderBy(a => plan.Tasks.Where(t => t.Provider == a.Provider).Sum(t => Allocator.Cost(t.Size))).ToList();
        foreach (var a in order)
        {
            var name = accounts.Providers[a.Provider].Name;
            void Agent(string state, string text, Activity? now = null) => feed.Agent(Now(new(r.Id, r.Id + "-review", name, a.Provider, "reviewer", state, text, null) { Seat = People.Reviewer(a.Provider) }, now));
            Agent("reviewing", I18n.T("Sonucu denetliyor"));
            var model = accounts.LeadModel(a.Provider);
            var effort = accounts.LeadEffort(a.Provider, model);
            var ticket = Guid.NewGuid();
            _load[ticket] = (a.Id, "M");
            try
            {
                // Checks such as builds and tests write files, so the reviewer needs write access to run them.
                var res = await CallAsync(r, r.Id + "-review", a, prompt, Prompts.ReviewSchema, Access.Write, model, effort, null, x => { if (x.Kind != "model") Agent("reviewing", x.Text, x); }, r.Ct);
                if (res is { Ok: true, Data: { } d }) { Agent("done", d.Bool("ok") ? I18n.T("Onaylandı") : I18n.T("Düzeltme gerekiyor")); return (a, d); }
                Agent(res.Failure == Failure.Quota ? "waiting_quota" : "error", res.Text);
            }
            finally { _load.TryRemove(ticket, out _); Pulse(); }
        }
        return null;
    }
}
