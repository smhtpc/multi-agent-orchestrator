using System.Diagnostics;
using Orchestrator.Core.Providers;

namespace Orchestrator.Core;

public class UserError(string message) : Exception(message);

/// <summary>Accounts, their sign-in through the official CLIs, and their quotas.</summary>
public partial class AccountService
{
    [System.Text.RegularExpressions.GeneratedRegex(@"^(Claude Code|Codex) (\d+)$")] private static partial System.Text.RegularExpressions.Regex OldLabel();
    readonly Store _store;
    readonly Hub _ui;
    readonly object _gate = new();
    readonly List<Account> _accounts;
    readonly Dictionary<string, Process> _logins = [];
    /// <summary>Called before a login starts; the result is called when its page is being opened, to bring the browser to the front.</summary>
    public Func<Action>? WatchBrowser { get; init; }
    readonly HashSet<string> _loginAgain = [], _loginCancelled = [];
    readonly Dictionary<string, SemaphoreSlim> _refresh = [];

    public Dictionary<string, IProvider> Providers { get; }
    public Settings Settings { get; private set; }
    public Dictionary<string, ModelCatalog> Catalogs { get; }
    // Lists from an earlier session are used until they have been read again. New models show up when the CLI is updated or, for ChatGPT, on its server.
    readonly Dictionary<string, (string? Cli, DateTime Built, DateTimeOffset At)> _modelsRead = [];
    static readonly TimeSpan ModelsAge = TimeSpan.FromHours(3);

    public Dictionary<string, ModelCatalog> CatalogsCopy() { lock (_gate) return new(Catalogs); }

    /// <summary>The model a provider would use for a task. Null means the CLI's default.</summary>
    public string? ModelFor(string provider, PlanTask t)
    {
        if (t.ModelFallback) return null;
        if (t.Model != null && t.PreferredProvider == provider) return t.Model;
        if (Settings.TierModel.TryGetValue(provider + ":" + t.Tier, out var own) && own.Trim() != "") return own.Trim();
        lock (_gate) return Catalogs.GetValueOrDefault(provider)?.Tiers.GetValueOrDefault(t.Tier);
    }
    /// <summary>The model for the discussion and the review. Null means the CLI's default.</summary>
    public string? LeadModel(string provider)
    {
        if (Settings.LeadModel.GetValueOrDefault(provider) is { Length: > 0 } own) return own;
        lock (_gate) return Catalogs.GetValueOrDefault(provider)?.Tiers.GetValueOrDefault("lead");
    }
    /// <summary>The effort, lowered to the highest one the model supports.</summary>
    public string EffortFor(string provider, string? model, string effort)
    {
        lock (_gate)
            return Catalogs.GetValueOrDefault(provider)?.Models.Find(m => m.Id == model)?.Efforts is { Count: > 0 } known && !known.Contains(effort) ? known[^1] : effort;
    }
    /// <summary>The effort for a task or question: the user's choice for this provider, or else the given one.</summary>
    public string EffortFor(string provider, string? model, string planned, bool chosen) =>
        EffortFor(provider, model, !chosen && Settings.TaskEffort.GetValueOrDefault(provider) is { Length: > 0 } own ? own : planned);
    /// <summary>The effort for the discussion, the plan and the review. It is always given to the CLI, because its own default can be low and is not always reported.</summary>
    public string LeadEffort(string provider, string? model) => Speed(provider, EffortFor(provider, model, Settings.LeadEffort.GetValueOrDefault(provider) is { Length: > 0 } own ? own : "high"))!;
    /// <summary>In fast mode Claude thinks one step less. Its own fast service is billed apart from the plan, so it is never used.</summary>
    public string? Speed(string provider, string? effort) => !Settings.Fast || provider != "claude" ? effort
        : effort switch { "max" => "xhigh", "xhigh" => "high", "high" or null => "medium", _ => "low" };

    public AccountService(Store store, Hub ui, IEnumerable<IProvider> providers)
    {
        (_store, _ui) = (store, ui);
        Providers = providers.ToDictionary(p => p.Id);
        Settings = store.Load<Settings>("settings");
        Catalogs = store.Load<Dictionary<string, ModelCatalog>>("models");
        Settings.Clamp();
        I18n.Select(Settings.Language);
        _accounts = store.Load<List<Account>>("accounts");
        foreach (var a in _accounts.Where(a => a.Status is "login" or "new")) a.Status = "signed_out";
        foreach (var a in _accounts) if (a.Quota is { } q && q.Windows.Any(w => !Unnamed(w))) a.Quota = q with { Windows = [.. q.Windows.Where(w => !Unnamed(w))] };
        // Default names from before the providers were shown as Claude and ChatGPT.
        foreach (var a in _accounts) a.Label = OldLabel().Replace(a.Label, m => (m.Groups[1].Value == "Codex" ? "ChatGPT " : "Claude ") + m.Groups[2].Value);
    }

    public List<Account> All { get { lock (_gate) return [.. _accounts]; } }
    public Account Get(string id) { lock (_gate) return _accounts.Find(a => a.Id == id) ?? throw new UserError(I18n.T("Hesap bulunamadı.")); }
    /// <summary>At most one account per provider takes part in a run.</summary>
    public List<Account> ActiveReady()
    {
        bool moved;
        List<Account> list;
        lock (_gate)
        {
            moved = Rotate(); // A limit may have reset since the last report.
            list = _accounts.Where(a => a.Active && a.Status == "ready" && Providers.ContainsKey(a.Provider)).ToList();
        }
        if (moved) Changed();
        return list;
    }

    /// <summary>When the Claude account in use is at the end of its limit, the one with the most left takes its place.
    /// ChatGPT accounts are never changed for the user: its rules do not let an app move between accounts to get past a limit.</summary>
    bool Rotate()
    {
        var now = DateTimeOffset.UtcNow;
        var used = _accounts.Find(a => a.Provider == "claude" && a.Active && a.Status == "ready");
        if (used?.Quota?.Remaining(now) is not <= Allocator.Low) return false;
        var next = _accounts.Where(a => a.Provider == "claude" && a.Status == "ready" && (a.Quota?.Remaining(now) ?? 50) > Allocator.Low).MaxBy(a => a.Quota?.Remaining(now) ?? 50);
        if (next is null) return false;
        (used.Active, next.Active) = (false, true);
        return true;
    }

    public void SaveSettings(Settings s) { s.Clamp(); I18n.Select(s.Language); Settings = s; _store.Save("settings", s); _ui.Publish(new { type = "settings", settings = s }); }

    void Changed()
    {
        lock (_gate) { _store.Save("accounts", _accounts); _ui.Publish(new { type = "accounts", accounts = _accounts }); }
    }

    /// <summary>Creates the account entry. With <paramref name="existing"/> it uses the login the CLI already has on this PC.</summary>
    public Account Add(string provider, string? label, bool existing)
    {
        if (!Providers.TryGetValue(provider, out var p)) throw new UserError(I18n.T("Bilinmeyen sağlayıcı."));
        if (p.FindExecutable(Settings) is null) throw new UserError(I18n.T("{0} bu bilgisayarda bulunamadı. Hesap ekle menüsünden kurabilirsiniz.", p.Name));
        Account a;
        lock (_gate)
        {
            var same = _accounts.Where(x => x.Provider == provider).ToList();
            if (!p.MultipleAccounts && same.Count > 0) throw new UserError(I18n.T("{0} aynı anda yalnızca bir oturum destekliyor.", p.Name));
            if (existing && same.Any(x => x.Home is null)) throw new UserError(I18n.T("Bu bilgisayardaki mevcut oturum zaten ekli."));
            a = new Account { Provider = provider, Label = string.IsNullOrWhiteSpace(label) ? $"{p.Name} {same.Count + 1}" : label.Trim() };
            if (!existing && p.MultipleAccounts)
            {
                a.Home = Path.Combine(_store.AccountsDir, a.Id);
                Directory.CreateDirectory(a.Home);
                p.PrepareHome(a.Home);
            }
            _accounts.Add(a);
        }
        Changed();
        return a;
    }

    /// <summary>The login the CLI already has on this PC, or null when there is none or it is in the list. The Claude desktop app, for example, keeps its login to itself.</summary>
    public async Task<Identity?> OfferSessionAsync(string provider) =>
        await FindSessionAsync(provider) is { } who && await KnownAsync(provider, who) is not { Status: "ready" } ? who : null;

    async Task<Identity?> FindSessionAsync(string provider)
    {
        if (!Providers.TryGetValue(provider, out var p) || p.FindExecutable(Settings) is null) return null;
        try { return await p.IdentifyAsync(new Account { Provider = provider }, Settings, default) is { SignedIn: true } who ? who : null; }
        catch (Exception e) when (e is not OperationCanceledException) { return null; } // Signing in still works, and shows what is wrong.
    }

    /// <summary>Adds that login. Without one, nothing is added. An account that is already in the list is returned instead of a second entry.</summary>
    public async Task<(Account Account, bool Known)> AddExistingAsync(string provider, string? label)
    {
        if (Providers.TryGetValue(provider, out var p) && p.FindExecutable(Settings) != null)
        {
            if (await FindSessionAsync(provider) is not { } who)
                throw new UserError(I18n.T("Bu bilgisayardaki {0} oturumu kullanılamıyor. Tarayıcıda giriş yaparak ekleyin.", p.Name));
            if (await KnownAsync(provider, who) is { } known) { await RenewAsync(known, null); return (known, true); }
        }
        return (Add(provider, label, true), false);
    }

    /// <summary>The entry that already holds this identity.</summary>
    async Task<Account?> KnownAsync(string provider, Identity who, Account? except = null)
    {
        if (who.Key is null) return null;
        foreach (var a in All.Where(a => a != except && a.Provider == provider && a.Status != "login" && string.Equals(a.Email, who.Email, StringComparison.OrdinalIgnoreCase)))
        {
            if (a.Key is null && a.Status == "ready") await RefreshAsync(a.Id); // Added by a version that did not store the key.
            if (a.Key == who.Key) return a;
        }
        return null;
    }

    /// <summary>Checks an entry whose account signed in once more. It keeps its own login while that works; otherwise it gets the new one.
    /// Returns the login folder that is no longer needed.</summary>
    async Task<string?> RenewAsync(Account a, string? home)
    {
        var key = a.Key;
        await RefreshAsync(a.Id);
        if (a.Status == "ready" && a.Key == key) return home;
        string? old;
        lock (_gate) (old, a.Home) = (a.Home, home);
        await RefreshAsync(a.Id);
        return old;
    }

    /// <summary>After a sign-in for a new entry: when the account is already in the list, the new entry goes away again.</summary>
    async Task<bool> WasKnownAsync(Account a)
    {
        Identity who;
        try { who = await Providers[a.Provider].IdentifyAsync(a, Settings, default); }
        catch (Exception e) when (e is not OperationCanceledException) { return false; } // The refresh that follows reports it.
        if (!who.SignedIn || await KnownAsync(a.Provider, who, a) is not { } known) return false;
        var unused = await RenewAsync(known, a.Home);
        lock (_gate)
        {
            _accounts.Remove(a);
            if (!_accounts.Any(x => x.Provider == a.Provider && x.Active)) known.Active = true;
        }
        _ui.Publish(new { type = "account.known", from = a.Id, id = known.Id });
        Changed();
        await DropLoginAsync(unused);
        return true;
    }

    /// <summary>Makes one entry out of all that hold the same account as this one. Chats and settings do not refer to entries, so they stay as they are.</summary>
    public async Task MergeAsync(string id)
    {
        List<Account> Same() { var a = Get(id); lock (_gate) return a.Key is null ? [a] : _accounts.Where(x => x.Provider == a.Provider && x.Key == a.Key && x.Status != "login").ToList(); }
        await Task.WhenAll(Same().Select(a => RefreshAsync(a.Id))); // One of them may have changed since the last look.
        List<Account> gone;
        lock (_gate)
        {
            var same = Same().OrderByDescending(a => a.Status == "ready").ThenByDescending(a => a.Active).ToList();
            if (same[0].Status != "ready") throw new UserError(I18n.T("Giriş yapılmamış."));
            gone = same[1..];
            if (gone.Any(a => a.Active)) same[0].Active = true;
            _accounts.RemoveAll(gone.Contains);
        }
        Changed();
        foreach (var a in gone) await DropLoginAsync(a.Home);
    }

    /// <summary>Deletes a spare login of an account that stays. It is not signed out first, because that could end the account's other login too.</summary>
    async Task DropLoginAsync(string? home)
    {
        for (var i = 0; ; i++)
            try { DeleteHome(home); return; }
            catch (UserError) when (i < 5) { await Task.Delay(500); } // A CLI that has just ended can still hold a file.
            catch (UserError e) { _ui.Publish(new { type = "toast", text = e.Message }); return; }
    }

    void DeleteHome(string? home)
    {
        if (home is null || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(home)), Path.GetFullPath(_store.AccountsDir), StringComparison.OrdinalIgnoreCase) || !Directory.Exists(home)) return;
        try { Directory.Delete(home, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new UserError(I18n.T("Hesap kaldırıldı, ancak klasörü silinemedi:") + " " + home); }
    }

    /// <summary>Runs the CLI's own login. The CLI opens the browser and receives the result itself; the app only waits for it to end.</summary>
    public async Task LoginAsync(string id)
    {
        var a = Get(id);
        var p = Providers[a.Provider];
        lock (_gate) if (_logins.ContainsKey(id)) return;
        var added = a.Email is null;
        Set(a, "login", null);
        string? problem = null;
        bool again;
        do
        {
            again = false;
            var output = new List<string>();
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(10));
            try
            {
                var psi = Processes.Info(p.Require(Settings), p.LoginArgs, a.Home ?? _store.Root, p.Env(a), window: p.LoginNeedsConsole);
                var opened = p.LoginNeedsConsole ? null : WatchBrowser?.Invoke();
                using var proc = Processes.Start(psi);
                lock (_gate) _logins[id] = proc;
                if (!p.LoginNeedsConsole)
                {
                    // Stdin stays open: Claude Code ends its login when it closes. The output can hold one-time links, so it is not stored.
                    async Task Read(StreamReader r) { while (await r.ReadLineAsync() is { } l) lock (output) { if (l.Contains("://")) Interlocked.Exchange(ref opened, null)?.Invoke(); if (l.Trim() != "" && !l.Contains("://")) output.Add(l.Trim()); } }
                    _ = Read(proc.StandardOutput);
                    _ = Read(proc.StandardError);
                }
                try { await proc.WaitForExitAsync(limit.Token); }
                catch (OperationCanceledException) { Processes.Kill(proc); problem = I18n.T("Giriş 10 dakika içinde tamamlanmadı."); }
                if (problem is null && proc.ExitCode != 0) lock (output) problem = I18n.T("Giriş tamamlanmadı.") + " " + ActivityFeed.Trim(output.LastOrDefault(), 200);
            }
            catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) { problem = e.Message; }
            finally { lock (_gate) { _logins.Remove(id); if (_loginAgain.Remove(id)) (again, problem) = (true, null); } }
        } while (again);

        bool cancelled;
        lock (_gate) cancelled = _loginCancelled.Remove(id);
        if (!All.Contains(a)) return; // Removed while its login was open.
        if (added && problem is null && await WasKnownAsync(a)) return;
        await RefreshAsync(id);
        // A failed sign-in to an account that was already open leaves its old session in place.
        if (a.Status == "ready") { if (problem != null && !cancelled) Set(a, "ready", problem, loginFailed: true); return; }
        // A new account whose login was given up leaves nothing behind.
        if (cancelled && a.Email is null) { await RemoveAsync(id); return; }
        Set(a, "signed_out", cancelled ? null : problem ?? I18n.T("Giriş tamamlanmadı."));
    }

    public void CancelLogin(string id) { lock (_gate) if (_logins.TryGetValue(id, out var p)) { _loginCancelled.Add(id); Processes.Kill(p); } }
    /// <summary>Starts the login over, which opens the browser page again.</summary>
    public void RestartLogin(string id) { lock (_gate) if (_logins.TryGetValue(id, out var p)) { _loginAgain.Add(id); Processes.Kill(p); } }

    void Set(Account a, string status, string? error, bool loginFailed = false) { lock (_gate) { a.Status = status; a.Error = error; a.LoginFailed = loginFailed; } Changed(); }

    /// <summary>Checks who is signed in and reads the quota.</summary>
    public async Task RefreshAsync(string id, CancellationToken ct = default)
    {
        var a = Get(id);
        var p = Providers[a.Provider];
        SemaphoreSlim sem;
        lock (_gate)
        {
            if (_logins.ContainsKey(id)) return;
            if (!_refresh.TryGetValue(id, out sem!)) _refresh[id] = sem = new(1);
        }
        await sem.WaitAsync(ct);
        try
        {
            var who = await p.IdentifyAsync(a, Settings, ct);
            if (!who.SignedIn) { Set(a, "signed_out", I18n.T("Giriş yapılmamış.")); return; }
            lock (_gate)
            {
                a.Email = who.Email; a.Plan = who.Plan; a.Key = who.Key; a.WorkspaceName = who.WorkspaceName; a.Status = "ready"; a.Error = null; a.LoginFailed = false;
                // With both keys known the interface tells copies from different workspaces of one e-mail.
                if (who.Email != null && _accounts.Any(x => x != a && x.Provider == a.Provider && x.Email == who.Email && (x.Key is null || a.Key is null)))
                    a.Error = I18n.T("Aynı e-posta başka bir kayıtta da var. Farklı bir hesap istiyorsanız tarayıcıda önce o hesaba geçip yeniden giriş yapın.");
                if (!_accounts.Any(x => x.Provider == a.Provider && x.Active)) a.Active = true;
            }
            Changed();
            // The two readings fail independently: a server error on one must not hide the other.
            var models = ReadModelsAsync(a, p, ct);
            try { if (await p.ReadQuotaAsync(a, Settings, ct) is { } q) UpdateQuota(a, q); }
            catch (Exception e) when (e is not OperationCanceledException) { Set(a, "ready", I18n.T("Kota okunamadı, son bilinen değer gösteriliyor.") + " " + ActivityFeed.Trim(e.Message, 200)); }
            await models;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // A failed check does not prove the login is gone, so a working account stays usable.
            Set(a, a.Status == "ready" ? "ready" : "error", ActivityFeed.Trim(e.Message, 300));
        }
        finally { sem.Release(); }
    }

    /// <summary>Remembers which model an alias stands for, so that its version can be shown before the next start too.</summary>
    public void Resolved(string provider, string? asked, string used)
    {
        lock (_gate)
        {
            if (asked is null || asked == used || !Catalogs.TryGetValue(provider, out var c) || c.Models.FindIndex(m => m.Id == asked) is var i && (i < 0 || c.Models[i].Current == used)) return;
            var models = c.Models.ToList();
            models[i] = models[i] with { Current = used };
            Catalogs[provider] = c = c with { Models = models };
            _store.Save("models", Catalogs);
            _ui.Publish(new { type = "models", provider, catalog = c });
        }
    }

    async Task ReadModelsAsync(Account a, IProvider p, CancellationToken ct)
    {
        try
        {
            var cli = p.FindExecutable(Settings);
            var built = cli is null ? default : File.GetLastWriteTimeUtc(cli);
            lock (_gate) if (Catalogs.ContainsKey(p.Id) && _modelsRead.TryGetValue(p.Id, out var last) && last.Cli == cli && last.Built == built && DateTimeOffset.UtcNow - last.At < ModelsAge) return;
            if (await p.ModelsAsync(a, Settings, ct) is not { Models.Count: > 0 } models) return;
            lock (_gate)
            {
                if (Catalogs.GetValueOrDefault(p.Id) is { } old)
                    models = models with { Models = [.. models.Models.Select(m => m with { Current = m.Current ?? old.Models.Find(o => o.Id == m.Id)?.Current })] };
                Catalogs[p.Id] = models;
                _modelsRead[p.Id] = (cli, built, DateTimeOffset.UtcNow);
                _store.Save("models", Catalogs);
                _ui.Publish(new { type = "models", provider = p.Id, catalog = models });
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { } // The last known list stays; the next refresh tries again.
    }

    public Task RefreshAllAsync() => Task.WhenAll(All.Where(a => Providers.ContainsKey(a.Provider)).Select(a => RefreshAsync(a.Id)));

    // ChatGPT's limits had these ids before they were told apart by their length. A reading always holds all of them, so an old one is never needed.
    static bool Unnamed(QuotaWindow w) => w.Id is "primary" or "secondary";

    public void UpdateQuota(Account a, Quota q)
    {
        lock (_gate)
        {
            // A report about one window must not erase what is known about the others.
            var known = a.Quota?.Windows.Where(w => q.Windows.All(n => n.Id != w.Id) && !Unnamed(w)) ?? [];
            a.Quota = q with { Windows = [.. q.Windows, .. known] };
            Rotate();
        }
        Changed();
    }

    public void MarkExhausted(Account a, DateTimeOffset? until)
    {
        lock (_gate)
        {
            var now = DateTimeOffset.UtcNow;
            var tight = a.Quota?.Tightest(now);
            // Without a stated reset time, use the fullest window if it is nearly full, otherwise retry after a while.
            var at = until ?? (tight is { ResetsAt: { } r } && tight.UsedAt(now) >= 90 ? r : now.AddMinutes(30));
            a.Quota = (a.Quota ?? new Quota()) with { BlockedUntil = at, FetchedAt = now };
            Rotate();
        }
        Changed();
    }

    public void MarkSignedOut(Account a) => Set(a, "signed_out", I18n.T("Oturumun süresi dolmuş. Yeniden giriş yapın."));

    public void Activate(string id)
    {
        lock (_gate)
        {
            var a = Get(id);
            foreach (var x in _accounts.Where(x => x.Provider == a.Provider)) x.Active = x == a;
        }
        Changed();
    }

    public void SetActive(string id, bool active)
    {
        if (active) { Activate(id); return; }
        lock (_gate) Get(id).Active = false;
        Changed();
    }

    public void Rename(string id, string label)
    {
        if (string.IsNullOrWhiteSpace(label)) throw new UserError(I18n.T("Ad boş olamaz."));
        lock (_gate) Get(id).Label = label.Trim();
        Changed();
    }

    /// <summary>Removes the account. A login this app created is signed out and its folder deleted; the PC's own login is left alone.</summary>
    public async Task RemoveAsync(string id)
    {
        var a = Get(id);
        CancelLogin(id);
        if (a.Home != null && Providers.TryGetValue(a.Provider, out var p) && p.FindExecutable(Settings) is { } exe && a.Status == "ready")
            try { await Processes.CaptureAsync(Processes.Info(exe, p.LogoutArgs, _store.Root, p.Env(a)), null, TimeSpan.FromSeconds(20)); }
            catch (TimeoutException) { }
        lock (_gate) _accounts.Remove(a);
        Changed();
        DeleteHome(a.Home);
    }
}
