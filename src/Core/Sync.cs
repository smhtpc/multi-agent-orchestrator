using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Orchestrator.Core;

/// <summary>Which PC works on a project. Written by that PC; another one takes over only after a hand-over or when the user insists.</summary>
/// <param name="Joined">The project that this one became part of: the same folder was linked to it. Nobody has to get this one any more.</param>
/// <param name="Commit">The files as they were handed over, on top of <paramref name="Base"/>, the last commit of <paramref name="Branch"/>.</param>
public record Owner(string Device, string Name, DateTimeOffset At, bool Handed = false, string? Branch = null, string? Base = null, string? Commit = null, string? Joined = null);

/// <summary>What another PC needs to know about a project. The folder and the accounts are each PC's own.</summary>
public record SharedProject(string Id, string Name, string? Repo, string Instructions, List<string> Pinned, List<ProjectView> Views, List<MemoryNote>? Memory = null);

/// <summary>An answer is needed before the work can go on. Kind: repo, public.</summary>
public class SyncQuestion(string kind, string message) : UserError(message) { public string Kind => kind; }

public class SyncState
{
    public string Url { get; set; } = "";
    public string Device { get; set; } = NewId.Short();
    public string Name { get; set; } = Environment.MachineName;
    /// <summary>For each chat what it was here and in the repository when both were last the same.</summary>
    public Dictionary<string, string> Seen { get; set; } = [];
    /// <summary>The files of a project when they were last handed over or received.</summary>
    public Dictionary<string, string> Trees { get; set; } = [];
    public Dictionary<string, Owner> Owners { get; set; } = [];
    /// <summary>Projects of this PC whose folder now belongs to another project, with that project.</summary>
    public Dictionary<string, string> Joined { get; set; } = [];
    /// <summary>Projects of other PCs that the user took off the list here. Nothing is deleted for it.</summary>
    public HashSet<string> Hidden { get; set; } = [];
    public DateTimeOffset? Last { get; set; }
}

/// <summary>The app's side of the synchronisation.</summary>
public interface ISyncHost
{
    List<Project> Projects();
    List<Conversation> Chats(string projectId);
    bool Busy(string projectId);
    Task StopAsync(string projectId);
    void Put(Conversation chat);
    void Remove(Conversation chat);
    void Put(Project project);
}

/// <summary>
/// Keeps chats and plans the same on several PCs through a private GitHub repository. One PC at a time works on a project,
/// the others only read it, so nothing ever has to be merged. The project's files go through the project's own repository.
/// </summary>
public partial class Sync(Store store, Hub ui, ISyncHost host)
{
    public const string WorkBranch = "orchestrator/devam";
    const long MaxFile = 95_000_000;
    readonly SyncState _state = store.Load<SyncState>("sync");
    readonly SemaphoreSlim _gate = new(1);
    readonly HashSet<string> _moving = [];
    readonly Dictionary<string, SharedProject> _available = [];
    string? _error, _shown;
    DateTimeOffset _private;
    /// <summary>Tests use folders instead of GitHub.</summary>
    public bool AnyPlace { get; init; }

    string Folder => Path.Combine(store.Root, "sync");
    string Home(string projectId) => Path.Combine(Folder, "projects", projectId);
    public bool Enabled => _state.Url != "";
    bool Mine(Owner o) => o.Device == _state.Device && !o.Handed;

    /// <summary>Why this PC may not work on a project now, or null.</summary>
    public string? Blocked(string projectId)
    {
        lock (_state)
        {
            if (_moving.Contains(projectId)) return I18n.T("Bu proje şu anda aktarılıyor.");
            if (!Enabled || !_state.Owners.TryGetValue(projectId, out var o) || Mine(o)) return null;
            // The name of the PC that left it would be this very PC, or one that no longer works on it.
            if (o.Handed) return o.Device == _state.Device ? I18n.T("Bu projeyi öbür bilgisayara gönderdiniz, bu yüzden burada kilitli. Commit etmeniz gerekmez. Yine de burada çalışacaksanız Burada devam et düğmesine basın.") : I18n.T("Bu proje size bırakıldı. Dosyaları almak için önce Burada devam et düğmesine basın.");
            return I18n.T("Bu proje {0} bilgisayarında. Burada çalışmak için önce Burada devam et düğmesine basın.", o.Name);
        }
    }

    public object View()
    {
        lock (_state)
            return new
            {
                enabled = Enabled, url = _state.Url, name = _state.Name, last = _state.Last, error = _error,
                projects = _state.Owners.ToDictionary(x => x.Key, x => new { mine = Mine(x.Value), own = x.Value.Device == _state.Device, x.Value.Handed, x.Value.Name, x.Value.At, files = x.Value.Commit != null }),
                hidden = _available.Values.Where(p => _state.Hidden.Contains(p.Id)).Select(p => new { p.Id, p.Name }).ToList(),
                available = _available.Values.Where(p => !_state.Hidden.Contains(p.Id)).Select(p => new { p.Id, p.Name, p.Repo, owner = _state.Owners.GetValueOrDefault(p.Id)?.Name, own = _state.Owners.GetValueOrDefault(p.Id)?.Device == _state.Device, handed = _state.Owners.GetValueOrDefault(p.Id)?.Handed == true }).ToList(),
                moving = _moving.ToList(),
            };
    }
    void Show()
    {
        var view = Json.Write(new { type = "sync", sync = View() });
        lock (_state) { if (view == _shown) return; _shown = view; }
        ui.Publish(new { type = "sync", sync = View() });
    }
    void Save() { lock (_state) store.Save("sync", _state); }

    // ---- what the user does ----

    public async Task ConnectAsync(string url, string? name)
    {
        url = url.Trim().TrimEnd('/');
        if (url.EndsWith(".git", StringComparison.OrdinalIgnoreCase) && !AnyPlace) url = url[..^4];
        if (!AnyPlace && !GitHub().IsMatch(url)) throw new UserError(I18n.T("GitHub deposunun adresini yazın, örneğin https://github.com/ad/depo"));
        await _gate.WaitAsync();
        try
        {
            await FindGitAsync();
            await RequirePrivateAsync(url, ask: true);
            var before = _state.Url;
            if (url != before) { DeleteFolder(Folder); lock (_state) { _state.Seen = []; _state.Owners = []; _state.Url = url; } _available.Clear(); }
            if (!string.IsNullOrWhiteSpace(name)) _state.Name = ActivityFeed.Trim(name.Trim(), 40);
            try { await CycleAsync(true); }
            catch when (before != url) { lock (_state) { _state.Url = ""; _state.Owners = []; } throw; }
            finally { Save(); Show(); }
        }
        finally { _gate.Release(); }
    }

    /// <summary>Takes a project of another PC off the list of this one, or puts it back.</summary>
    public void Hide(string projectId, bool hidden)
    {
        lock (_state) { if (hidden) _state.Hidden.Add(projectId); else _state.Hidden.Remove(projectId); }
        Save();
        Show();
    }

    /// <summary>Other PCs see the new name after the next run. The PC is known by its id, so nothing else changes.</summary>
    public void Rename(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        lock (_state) _state.Name = ActivityFeed.Trim(name.Trim(), 40);
        Save();
        Show();
        _ = TickAsync(wait: true);
    }

    /// <summary>Nothing is deleted, here or in the repository.</summary>
    public async Task DisconnectAsync()
    {
        await _gate.WaitAsync();
        try { lock (_state) { _state.Url = ""; _state.Owners = []; _state.Seen = []; _error = null; } _available.Clear(); DeleteFolder(Folder); Save(); Show(); }
        finally { _gate.Release(); }
    }

    /// <summary>The regular run. It never shows a sign-in window and never throws.</summary>
    public async Task TickAsync(bool wait = false)
    {
        if (!Enabled || !await _gate.WaitAsync(wait ? Timeout.Infinite : 0)) return;
        try { if (Enabled) await CycleAsync(false); }
        catch (Exception e) { lock (_state) _error = e is UserError ? e.Message : I18n.T("Eşitlenemedi:") + " " + e.Message; }
        finally { Save(); Show(); _gate.Release(); }
    }
    public async Task NowAsync() { await _gate.WaitAsync(); try { await CycleAsync(true); } finally { Save(); Show(); _gate.Release(); } }

    /// <summary>Stops the work, sends files and chats and leaves the project to another PC. The result names files that were left out.</summary>
    public async Task<List<string>> HandOverAsync(string projectId, string? newRepo, bool allowPublic)
    {
        if (!Enabled) throw new UserError(I18n.T("Önce Ayarlar > Eşitleme'den sohbet deponuzu bağlayın."));
        if (Blocked(projectId) is { } no) throw new UserError(no);
        var p = host.Projects().Find(x => x.Id == projectId) ?? throw new UserError(I18n.T("Proje bulunamadı."));
        lock (_state) _moving.Add(projectId);
        Show();
        try
        {
            await _gate.WaitAsync();
            try
            {
                await FindGitAsync();
                await CheckRepoAsync(p, newRepo, allowPublic); // Before the work is stopped for it.
                await host.StopAsync(projectId);
                var (sent, tree, left) = await PackAsync(p);
                await CycleAsync(true, projectId, o => o is null || Mine(o) ? sent : throw new UserError(I18n.T("Bu projeyi bu arada {0} bilgisayarı aldı.", o.Name)));
                lock (_state) _state.Trees[projectId] = tree;
                return left;
            }
            finally { Save(); _gate.Release(); }
        }
        finally { lock (_state) _moving.Remove(projectId); Show(); }
    }

    /// <summary>Which of these projects of this PC have files that another PC cannot get yet. Chats go by themselves, files do not.</summary>
    public async Task<List<string>> UnsentAsync(IEnumerable<string> projectIds)
    {
        if (!Enabled) return [];
        var names = await Task.WhenAll(host.Projects().Where(p => projectIds.Contains(p.Id) && Blocked(p.Id) is null && Directory.Exists(p.Path)).Select(async p =>
            await OriginAsync(p.Path) is null || await TryAsync(p.Path, "--no-optional-locks", "status", "--porcelain") is not "" || await TryAsync(p.Path, "rev-list", "-n1", "HEAD", "--not", "--remotes=origin") is not "" ? p.Name : null));
        return [.. names.OfType<string>()];
    }

    /// <summary>Takes a project over that is already on this PC. The result names the branch that keeps files which were different here.</summary>
    public async Task<string?> TakeAsync(string projectId, bool force)
    {
        var p = host.Projects().Find(x => x.Id == projectId) ?? throw new UserError(I18n.T("Proje bulunamadı."));
        lock (_state) _moving.Add(projectId);
        Show();
        try
        {
            await _gate.WaitAsync();
            try { return await TakeAsync(p, force); }
            finally { Save(); _gate.Release(); }
        }
        finally { lock (_state) _moving.Remove(projectId); Show(); }
    }

    /// <summary>Brings a project of another PC into a folder, cloning it when it is not there yet, and takes it over when it was handed over.</summary>
    public async Task<(Project Project, string? Kept)> GetAsync(string projectId, string folder)
    {
        await _gate.WaitAsync();
        try
        {
            await FindGitAsync();
            await CycleAsync(true);
            if (!_available.TryGetValue(projectId, out var s)) throw new UserError(I18n.T("Proje bulunamadı."));
            folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            if (s.Repo != null && !Same(await OriginAsync(folder), s.Repo))
            {
                var inside = Path.Combine(folder, string.Concat(s.Name.Split(Path.GetInvalidFileNameChars())).Trim(' ', '.') is { Length: > 0 } n ? n : "proje");
                if (!Directory.Exists(inside) || !Directory.EnumerateFileSystemEntries(inside).Any())
                    await GitAsync(folder, ["clone", "-q", "-c", "core.longpaths=true", "-c", "core.autocrlf=false", "--", s.Repo, inside], ask: true, minutes: 60);
                else if (!Same(await OriginAsync(inside), s.Repo)) throw new UserError(I18n.T("Bu klasörde aynı adlı başka bir klasör var:") + " " + inside);
                folder = inside;
            }
            var p = new Project { Id = s.Id, Name = s.Name, Path = folder, UsedAt = DateTimeOffset.UtcNow };
            // The folder may be a project here already. Its chats join this one, and none of them may count as sent with it.
            if (host.Projects().Find(x => x.Id != p.Id && x.Path.Equals(folder, StringComparison.OrdinalIgnoreCase)) is { } twin)
                lock (_state)
                {
                    _state.Joined[twin.Id] = p.Id;
                    foreach (var c in host.Chats(twin.Id)) _state.Seen.Remove(c.Id);
                }
            host.Put(p);
            _available.Remove(projectId);
            string? kept = null;
            if (_state.Owners.GetValueOrDefault(projectId) is { Handed: true }) kept = await TakeAsync(p, false);
            else await CycleAsync(true);
            return (p, kept);
        }
        finally { Save(); Show(); _gate.Release(); }
    }

    async Task<string?> TakeAsync(Project p, bool force)
    {
        await CycleAsync(true);
        var owner = _state.Owners.GetValueOrDefault(p.Id) ?? throw new UserError(I18n.T("Proje bulunamadı."));
        if (Mine(owner)) return null;
        if (!owner.Handed && !force) throw new UserError(Blocked(p.Id) ?? "");
        var kept = owner is { Handed: true, Commit: not null } ? await UnpackAsync(p, owner) : null;
        await CycleAsync(true, p.Id, o => o != null && o with { Name = owner.Name } == owner ? new Owner(_state.Device, _state.Name, DateTimeOffset.UtcNow) : throw new UserError(I18n.T("Bu projeyi bu arada {0} bilgisayarı aldı.", o?.Name ?? "?")));
        return kept;
    }

    // ---- chats ----

    /// <summary>Takes over what other PCs wrote and sends what this one did. The folder is rebuilt from the repository each time, so a push that came second is simply done again.</summary>
    async Task CycleAsync(bool ask, string? projectId = null, Func<Owner?, Owner>? change = null)
    {
        if (DateTimeOffset.UtcNow - _private > TimeSpan.FromMinutes(10)) await RequirePrivateAsync(_state.Url, ask);
        for (var attempt = 0; ; attempt++)
        {
            await PullAsync(ask);
            var sent = new Dictionary<string, string>();
            var owners = new Dictionary<string, Owner>();
            var available = new Dictionary<string, SharedProject>();
            var local = host.Projects();
            var remote = Directory.Exists(Path.Combine(Folder, "projects")) ? Directory.GetDirectories(Path.Combine(Folder, "projects")).Select(d => Path.GetFileName(d)!).Where(x => Id().IsMatch(x)).ToList() : [];
            foreach (var id in remote.Union(local.Select(p => p.Id)))
            {
                var p = local.Find(x => x.Id == id);
                var owner = Read<Owner>(Path.Combine(Home(id), "owner.json"));
                if (p is null)
                {
                    if (owner is null || Read<SharedProject>(Path.Combine(Home(id), "project.json")) is not { } shared) continue;
                    var found = owner;
                    if (owner.Device == _state.Device)
                    {
                        if (Mine(owner)) owner = owner with { Handed = true, At = DateTimeOffset.UtcNow }; // It was removed from this PC.
                        owner = owner with { Name = _state.Name, Joined = owner.Joined ?? await JoinedAsync(id, owner, shared, local) };
                    }
                    if (owner != found) Write(Path.Combine(Home(id), "owner.json"), owner);
                    if (owner.Joined is null) available[id] = shared;
                }
                else
                {
                    var before = owner;
                    if (owner?.Device == _state.Device) owner = owner with { Name = _state.Name };
                    if (id == projectId && change != null) owner = change(owner);
                    owner ??= new Owner(_state.Device, _state.Name, DateTimeOffset.UtcNow);
                    var had = before is null || Mine(before);
                    if (!had)
                    {
                        // Another PC took it while this one was working or offline.
                        bool lost; lock (_state) lost = _state.Owners.TryGetValue(id, out var known) && Mine(known);
                        if (lost && host.Busy(id)) await host.StopAsync(id);
                        Import(p);
                    }
                    if (owner != before) Write(Path.Combine(Home(id), "owner.json"), owner);
                    if (had || Mine(owner)) await ExportAsync(p, sent);
                }
                owners[id] = owner;
            }
            Write(Path.Combine(Folder, "orchestrator.json"), new { version = 1 });
            await GitAsync(Folder, ["add", "-A"]);
            if ((await GitAsync(Folder, ["status", "--porcelain"])).Trim() != "")
            {
                await GitAsync(Folder, ["commit", "-q", "--no-verify", "-m", _state.Name]);
                try { await GitAsync(Folder, ["push", "-q", "--no-verify", "origin", "HEAD:refs/heads/main"], ask, 5); }
                catch (IOException e) when (attempt < 5 && Second().IsMatch(e.Message)) { await Task.Delay(Random.Shared.Next(200, 900)); continue; }
            }
            lock (_state)
            {
                foreach (var (chat, mark) in sent) _state.Seen[chat] = mark;
                _state.Owners = owners;
                (_state.Last, _error) = (DateTimeOffset.UtcNow, null);
                _available.Clear();
                foreach (var (id, s) in available) _available[id] = s;
            }
            return;
        }
    }

    /// <summary>The project that took over the folder of one that is no longer here. One without chats also counts when its repository is that of a project here.</summary>
    async Task<string?> JoinedAsync(string id, Owner owner, SharedProject shared, List<Project> local)
    {
        string? into; lock (_state) into = _state.Joined.GetValueOrDefault(id);
        if (into != null) return into;
        var chats = Path.Combine(Home(id), "chats");
        if (owner.Commit != null || shared.Repo is null || Directory.Exists(chats) && Directory.EnumerateFiles(chats).Any()) return null;
        foreach (var p in local) if (Same(await OriginAsync(p.Path), shared.Repo)) return p.Id;
        return null;
    }

    async Task PullAsync(bool ask)
    {
        var there = (await GitAsync(null, ["ls-remote", "--heads", _state.Url], ask, 5)).Trim();
        if (there == "" || !Directory.Exists(Path.Combine(Folder, ".git")))
        {
            DeleteFolder(Folder);
            Directory.CreateDirectory(Folder);
            await GitAsync(Folder, ["init", "-q", "-b", "main"]);
            foreach (var (k, v) in new[] { ("core.autocrlf", "false"), ("core.longpaths", "true"), ("core.symlinks", "false") }) await GitAsync(Folder, ["config", k, v]);
            await GitAsync(Folder, ["remote", "add", "origin", _state.Url]);
        }
        if (there == "") return;
        if (!there.Split('\n').Any(l => l.TrimEnd().EndsWith("\trefs/heads/main"))) throw new UserError(I18n.T("Bu depo başka bir şey için kullanılıyor. Boş bir depo açıp onu bağlayın."));
        await GitAsync(Folder, ["fetch", "-q", "--depth=1", "origin", "main"], ask, 10);
        await GitAsync(Folder, ["reset", "-q", "--hard", "FETCH_HEAD"]);
        await GitAsync(Folder, ["clean", "-fdxq"]);
        if (!File.Exists(Path.Combine(Folder, "orchestrator.json"))) throw new UserError(I18n.T("Bu depo başka bir şey için kullanılıyor. Boş bir depo açıp onu bağlayın."));
    }

    async Task ExportAsync(Project p, Dictionary<string, string> sent)
    {
        var chats = Directory.CreateDirectory(Path.Combine(Home(p.Id), "chats")).FullName;
        var files = Path.Combine(Home(p.Id), "files");
        SharedProject shared;
        var repo = await OriginAsync(p.Path);
        lock (p.Views) shared = new(p.Id, p.Name, repo, p.Instructions, [.. p.Pinned], [.. p.Views], [.. p.Memory]);
        Write(Path.Combine(Home(p.Id), "project.json"), shared);
        var kept = new HashSet<string>();
        foreach (var c in host.Chats(p.Id))
        {
            string text;
            lock (c.Gate) { if (c.Messages.Count == 0) continue; text = Json.Write(c); }
            var copy = Json.Read<Conversation>(text)!;
            copy.Settle(); // What runs here does not run there.
            // The logs stay on this PC, but whoever goes on there has to know what was done.
            foreach (var t in copy.Messages.Where(m => m.Plan is { Approved: true }).SelectMany(m => m.Plan!.Tasks).Where(t => !t.Finished && t.AgentId != null))
                if (Past.Steps(store.ReadLog(t.AgentId!)) is { Length: > 0 } steps) t.Trail = steps;
            text = Travel(Json.Write(copy), p, home: false);
            WriteText(Path.Combine(chats, c.Id + ".json"), text);
            sent[c.Id] = Mark(copy) + ":" + Hash(text);
            kept.Add(c.Id);
            CopyNew(store.Attachments.Folder(c.Id), Path.Combine(files, c.Id));
        }
        foreach (var f in Directory.GetFiles(chats, "*.json").Where(f => !kept.Contains(Path.GetFileNameWithoutExtension(f)))) File.Delete(f);
        if (Directory.Exists(files)) foreach (var d in Directory.GetDirectories(files).Where(d => !kept.Contains(Path.GetFileName(d)))) DeleteFolder(d);
    }

    void Import(Project p)
    {
        if (host.Busy(p.Id)) throw new UserError(I18n.T("Bu projede çalışma sürüyor."));
        if (Read<SharedProject>(Path.Combine(Home(p.Id), "project.json")) is { } s)
        {
            var same = p.Instructions == s.Instructions && p.Pinned.SequenceEqual(s.Pinned) && Json.Write(p.Views) == Json.Write(s.Views) && (s.Memory is null || Json.Write(p.Memory) == Json.Write(s.Memory));
            if (!same) { p.Instructions = s.Instructions; p.Pinned = s.Pinned; lock (p.Views) { p.Memory = s.Memory ?? p.Memory; p.Views.Clear(); p.Views.AddRange(s.Views); } host.Put(p); }
        }
        var here = host.Chats(p.Id);
        var there = new HashSet<string>();
        var dir = Path.Combine(Home(p.Id), "chats");
        foreach (var f in Directory.Exists(dir) ? Directory.GetFiles(dir, "*.json") : [])
        {
            var id = Path.GetFileNameWithoutExtension(f);
            if (!Id().IsMatch(id)) continue;
            var raw = File.ReadAllText(f);
            Conversation? c;
            try { c = Json.Read<Conversation>(Travel(raw, p, home: true)); }
            catch (System.Text.Json.JsonException) { throw new UserError(I18n.T("Bir sohbet okunamadı. Uygulamanın iki bilgisayarda da aynı sürüm olduğundan emin olun.")); }
            if (c is null || c.Id != id || c.ProjectId != p.Id) continue;
            there.Add(id);
            var old = here.Find(x => x.Id == id);
            var (mark, hash) = (Mark(c), Hash(raw));
            string? seen; lock (_state) seen = _state.Seen.GetValueOrDefault(id);
            if (old != null)
            {
                var now = Mark(old);
                if (now != mark && seen?.Split(':')[0] != now) Keep(old); // Written here but never sent.
                else if (seen == now + ":" + hash) continue;
            }
            CopyNew(Path.Combine(Home(p.Id), "files", id), store.Attachments.Folder(id));
            host.Put(c);
            lock (_state) _state.Seen[id] = mark + ":" + hash;
        }
        // Deleted on the other PC. What was never sent from here stays.
        foreach (var c in here.Where(c => !there.Contains(c.Id)))
        {
            string? seen; lock (_state) seen = _state.Seen.GetValueOrDefault(c.Id);
            if (seen?.Split(':')[0] != Mark(c)) continue;
            host.Remove(c);
            lock (_state) _state.Seen.Remove(c.Id);
        }
    }

    void Keep(Conversation old)
    {
        Conversation copy;
        lock (old.Gate) copy = Json.Read<Conversation>(Json.Write(old))!;
        copy.Id = NewId.Short();
        copy.Title = $"{copy.Title} ({_state.Name})";
        CopyNew(store.Attachments.Folder(old.Id), store.Attachments.Folder(copy.Id));
        host.Put(copy);
    }

    /// <summary>Changes when somebody wrote or did something, not when only the way of storing it is different.</summary>
    static string Mark(Conversation c)
    {
        lock (c.Gate)
            return Hash(Json.Write(new
            {
                c.Title,
                m = c.Messages.Select(m => new { m.Id, m.Text, q = m.Question is { State: not "open" } q ? q.Answer : null, d = m.Changes?.Files.Count(f => f.Undone), p = m.Plan is { } plan ? new { plan.Approved, t = plan.Tasks.Select(t => new { t.Id, t.Result, done = t.Finished ? t.Status : "" }) } : null }),
            }));
    }

    /// <summary>Folders are in other places on other PCs. In the repository a word stands for them.</summary>
    string Travel(string json, Project p, bool home)
    {
        foreach (var (word, path) in new[] { ("project", p.Path), ("data", store.Root) })
            foreach (var (token, text) in new[] { ($"%%{word}%%", path.Replace("\\", "\\\\")), ($"%%{word}/%%", path.Replace('\\', '/')) })
                json = home ? json.Replace(token, text) : Regex.Replace(json, Regex.Escape(text) + @"(?![\p{L}\d_-])", token, RegexOptions.IgnoreCase);
        return json;
    }

    // ---- files of the project ----

    async Task CheckRepoAsync(Project p, string? newRepo, bool allowPublic)
    {
        var top = await TryAsync(p.Path, "rev-parse", "--show-toplevel");
        if (top != null && !Path.GetFullPath(top).TrimEnd('\\').Equals(Path.GetFullPath(p.Path).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) throw new UserError(I18n.T("Bu proje daha büyük bir git deposunun alt klasörü. Aktarmak için deponun ana klasörünü proje olarak ekleyin."));
        var origin = await OriginAsync(p.Path);
        if (origin is null)
        {
            if (string.IsNullOrWhiteSpace(newRepo)) throw new SyncQuestion("repo", I18n.T("Bu klasör henüz GitHub'da değil. Boş bir özel depo açıp adresini yazın."));
            newRepo = newRepo.Trim();
            if (!AnyPlace && !GitHub().IsMatch(newRepo)) throw new UserError(I18n.T("GitHub deposunun adresini yazın, örneğin https://github.com/ad/depo"));
            if ((await GitAsync(null, ["ls-remote", newRepo], true, 5)).Trim() != "") throw new UserError(I18n.T("Bu depo boş değil. Proje için boş bir depo açın."));
            origin = newRepo;
        }
        if (!allowPublic && !await IsPrivateAsync(origin, true)) throw new SyncQuestion("public", I18n.T("Bu projenin deposunu herkes görebilir. Bitmemiş dosyalarınız da orada görünecek."));
        if (top is null)
        {
            await GitAsync(p.Path, ["init", "-q", "-b", "main"]);
            await GitAsync(p.Path, ["config", "core.longpaths", "true"]);
        }
        if (await TryAsync(p.Path, "remote", "get-url", "origin") is null) await GitAsync(p.Path, ["remote", "add", "origin", origin]);
        if (await TryAsync(p.Path, "rev-parse", "--verify", "-q", "HEAD") is null)
        {
            var empty = (await GitAsync(p.Path, ["hash-object", "-t", "tree", "-w", "--stdin"], input: "")).Trim();
            await GitAsync(p.Path, ["update-ref", "HEAD", (await GitAsync(p.Path, ["commit-tree", empty, "-m", "Start"])).Trim()]);
        }
        if (await TryAsync(p.Path, "symbolic-ref", "-q", "HEAD") is null) throw new UserError(I18n.T("Projede yarım kalmış bir git işlemi var. Önce onu bitirin."));
        if (newRepo != null) await GitAsync(p.Path, ["push", "-q", "--no-verify", "origin", "HEAD"], true, 60); // A clone needs a branch to start from.
    }

    /// <summary>Puts all files on a branch of their own. The user's branch, index and files stay as they are.</summary>
    async Task<(Owner Owner, string Tree, List<string> Left)> PackAsync(Project p)
    {
        var (tree, left) = await TreeAsync(p.Path);
        var head = (await GitAsync(p.Path, ["rev-parse", "HEAD"])).Trim();
        var commit = tree == (await GitAsync(p.Path, ["rev-parse", "HEAD^{tree}"])).Trim() ? head : (await GitAsync(p.Path, ["commit-tree", tree, "-p", head, "-m", "Work in progress"])).Trim();
        await GitAsync(p.Path, ["push", "-q", "--no-verify", "origin", $"+{commit}:refs/heads/{WorkBranch}"], true, 60);
        var branch = (await GitAsync(p.Path, ["symbolic-ref", "--short", "HEAD"])).Trim();
        return (new Owner(_state.Device, _state.Name, DateTimeOffset.UtcNow, true, branch, head, commit), tree, left);
    }

    /// <summary>The current files as a git tree, built in an index of its own.</summary>
    async Task<(string Tree, List<string> Left)> TreeAsync(string path)
    {
        var index = await IndexAsync(path);
        File.Delete(index);
        await GitAsync(path, ["read-tree", "HEAD"], index: index);
        var left = Split(await GitAsync(path, ["ls-files", "-o", "-m", "--exclude-standard", "-z"], index: index)).Distinct()
            .Where(f => Secret().IsMatch(f) || new FileInfo(Path.Combine(path, f)) is { Exists: true, Length: > MaxFile }).ToList();
        await GitAsync(path, ["add", "-A", "--pathspec-from-file=-", "--pathspec-file-nul"], index: index, input: string.Join('\0', left.Select(f => ":(exclude,literal)" + f).Prepend(".")) + "\0");
        return ((await GitAsync(path, ["write-tree"], index: index)).Trim(), left);
    }
    async Task<string> IndexAsync(string path) => Path.Combine(Path.GetFullPath((await GitAsync(path, ["rev-parse", "--git-dir"])).Trim(), path), "orchestrator-index");

    /// <summary>Makes the folder what it was on the other PC, with unfinished changes still uncommitted. Different work found here goes to a branch first.</summary>
    async Task<string?> UnpackAsync(Project p, Owner o)
    {
        if (!Hex().IsMatch(o.Commit!) || !Hex().IsMatch(o.Base ?? "") || await OriginAsync(p.Path) is null) throw new UserError(I18n.T("Bu klasör projenin GitHub deposuna bağlı değil:") + " " + p.Path);
        await GitAsync(p.Path, ["fetch", "-q", "origin", $"+refs/heads/{WorkBranch}:refs/remotes/origin/{WorkBranch}"], true, 60);
        if (await TryAsync(p.Path, "cat-file", "-e", o.Commit + "^{commit}") is null) throw new UserError(I18n.T("Aktarılan dosyalar GitHub'da bulunamadı."));
        await GitAsync(p.Path, ["check-ref-format", "--branch", o.Branch!]);
        var target = (await GitAsync(p.Path, ["rev-parse", o.Commit + "^{tree}"])).Trim();
        var (now, left) = await TreeAsync(p.Path);
        var own = now != target && Split(await GitAsync(p.Path, ["status", "--porcelain", "--no-renames", "-uall", "-z"])).Any(l => !left.Contains(l[3..])) && now != _state.Trees.GetValueOrDefault(p.Id);
        string? kept = null;
        var name = "orchestrator/yedek-" + DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var branch = "refs/heads/" + o.Branch;
        var seen = new HashSet<string>();
        foreach (var tip in new[] { "HEAD", branch })
            if (await TryAsync(p.Path, "rev-parse", "--verify", "-q", tip) is { } sha && seen.Add(sha) && (await TryAsync(p.Path, "merge-base", "--is-ancestor", sha, o.Commit!) is null || own && tip == "HEAD"))
            {
                var keep = own && tip == "HEAD" ? (await GitAsync(p.Path, ["commit-tree", now, "-p", sha, "-m", "Kept before taking over"])).Trim() : sha;
                await GitAsync(p.Path, ["update-ref", "refs/heads/" + (kept is null ? name : name + "-2"), keep]);
                kept ??= name;
            }
        await GitAsync(p.Path, ["read-tree", "-m", "-u", now, target], index: await IndexAsync(p.Path), minutes: 10);
        if ((await TreeAsync(p.Path)).Tree != target) throw new UserError(I18n.T("Bazı dosyalar değiştirilemedi. Projenin açık programlarını kapatıp yeniden deneyin."));
        await GitAsync(p.Path, ["update-ref", branch, o.Base!]);
        await GitAsync(p.Path, ["symbolic-ref", "HEAD", branch]);
        await GitAsync(p.Path, ["reset", "-q"]);
        lock (_state) _state.Trees[p.Id] = target;
        return kept;
    }

    // ---- git ----

    static async Task FindGitAsync()
    {
        try { await GitAsync(null, ["--version"]); }
        catch (System.ComponentModel.Win32Exception) { throw new UserError(I18n.T("Bu bilgisayarda Git kurulu değil. git-scm.com adresinden kurup yeniden deneyin.")); }
    }

    async Task RequirePrivateAsync(string url, bool ask)
    {
        if (!await IsPrivateAsync(url, ask)) throw new UserError(I18n.T("Bu depoyu herkes görebilir. Sohbetleriniz gönderilmedi. Depoyu GitHub'da özel (private) yapın."));
        _private = DateTimeOffset.UtcNow;
    }

    /// <summary>A repository that git can read without signing in is public. Only a clear refusal counts as private.</summary>
    async Task<bool> IsPrivateAsync(string url, bool ask)
    {
        if (AnyPlace) return true;
        if (!GitHub().IsMatch(url)) return false;
        try { await GitAsync(null, ["ls-remote", url], ask, 5); }
        catch (IOException e) { throw new UserError(I18n.T("GitHub deposuna ulaşılamadı. Adresi, internet bağlantısını ve GitHub girişinizi denetleyin.") + "\n" + e.Message); }
        try { await GitAsync(null, ["-c", "credential.helper=", "-c", "http.extraHeader=", "ls-remote", url]); return false; }
        catch (IOException e) when (e.Message.Contains("could not read Username") || e.Message.Contains("Authentication failed") || e.Message.Contains("not found")) { return true; }
    }

    static async Task<string?> OriginAsync(string path)
    {
        if (!Directory.Exists(Path.Combine(path, ".git"))) return null;
        return await TryAsync(path, "remote", "get-url", "origin") is { Length: > 0 } url ? Login().Replace(url, "$1") : null;
    }
    static bool Same(string? a, string b)
    {
        static string Plain(string s) => Regex.Replace(s.Trim().TrimEnd('/').ToLowerInvariant(), @"\.git$|^git@github\.com:|^https://github\.com/", "");
        return a != null && Plain(Plain(a)) == Plain(Plain(b));
    }

    static async Task<string?> TryAsync(string dir, params string[] args)
    {
        try { return (await GitAsync(dir, args)).Trim(); } catch (IOException) { return null; }
    }

    static async Task<string> GitAsync(string? dir, string[] args, bool ask = false, int minutes = 2, string? index = null, string? input = null)
    {
        var env = new Dictionary<string, string>
        {
            ["GIT_AUTHOR_NAME"] = "Multi-Agent Orchestrator", ["GIT_AUTHOR_EMAIL"] = "orchestrator@localhost",
            ["GIT_COMMITTER_NAME"] = "Multi-Agent Orchestrator", ["GIT_COMMITTER_EMAIL"] = "orchestrator@localhost",
            ["GIT_TERMINAL_PROMPT"] = "0", ["LC_ALL"] = "C",
        };
        if (!ask) env["GCM_INTERACTIVE"] = "never";
        if (index != null)
        {
            env["GIT_INDEX_FILE"] = index;
            args = ["-c", "core.autocrlf=false", .. args]; // Files travel byte for byte; the user's own commits follow the user's settings.
        }
        var (code, output, err) = await Processes.CaptureAsync(Processes.Info("git", args, dir ?? Path.GetTempPath(), env), input, TimeSpan.FromMinutes(minutes));
        return code == 0 ? output : throw new IOException("git: " + ActivityFeed.Trim(Login().Replace(err, "$1"), 400));
    }

    // ---- small things ----

    static T? Read<T>(string path) where T : class
    {
        try { return File.Exists(path) ? Json.Read<T>(File.ReadAllText(path)) : null; }
        catch (System.Text.Json.JsonException) { return null; }
    }
    static void Write(string path, object value) => WriteText(path, Json.Write(value));
    static void WriteText(string path, string text) { Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text, new UTF8Encoding(false)); }
    static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..24];
    static string[] Split(string s) => s.TrimEnd('\r', '\n').Split('\0', StringSplitOptions.RemoveEmptyEntries);

    static void CopyNew(string from, string to)
    {
        if (!Directory.Exists(from)) return;
        foreach (var f in new DirectoryInfo(from).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.Length <= MaxFile))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, f.FullName));
            if (File.Exists(target)) continue; // An attachment never changes.
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            f.CopyTo(target);
        }
    }
    static void DeleteFolder(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories)) f.IsReadOnly = false; // Git marks its objects read-only.
        Directory.Delete(dir, true);
    }

    [GeneratedRegex("^[a-f0-9]{12}$")] private static partial Regex Id();
    [GeneratedRegex("^[a-f0-9]{40,64}$")] private static partial Regex Hex();
    [GeneratedRegex(@"^https://github\.com/[\w.-]+/[\w.-]+$", RegexOptions.IgnoreCase)] private static partial Regex GitHub();
    [GeneratedRegex(@"(https?://)[^/@\s]+@")] private static partial Regex Login();
    [GeneratedRegex("rejected|fetch first|non-fast-forward|cannot lock ref|failed to update ref", RegexOptions.IgnoreCase)] private static partial Regex Second();
    [GeneratedRegex(@"(^|/)(\.env(\.(?!example|sample|template)[^/]*)?|id_(rsa|dsa|ecdsa|ed25519)|credentials\.json|\.credentials[^/]*|[^/]+\.(pem|pfx|p12|key|keystore|jks))$", RegexOptions.IgnoreCase)] internal static partial Regex Secret();
}
