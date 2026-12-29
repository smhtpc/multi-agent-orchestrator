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
    // Lists from an earlier session are used until they have been read again.
    readonly HashSet<string> _staleModels;

    public Dictionary<string, ModelCatalog> CatalogsCopy() { lock (_gate) return new(Catalogs); }

    /// <summary>The model a provider would use for a task. Null means the CLI's default.</summary>
    public string? ModelFor(string provider, PlanTask t)
    {
        if (t.ModelFallback) return null;
        if (t.Model != null && t.PreferredProvider == provider) return t.Model;
        if (Settings.TierModel.TryGetValue(provider + ":" + t.Tier, out var own) && own.Trim() != "") return own.Trim();
        lock (_gate) return Catalogs.GetValueOrDefault(provider)?.Tiers.GetValueOrDefault(t.Tier);
    }
    /// <summary>The effort, lowered to the highest one the model supports.</summary>
    public string EffortFor(string provider, string? model, string effort)
    {
        lock (_gate)
            return Catalogs.GetValueOrDefault(provider)?.Models.Find(m => m.Id == model)?.Efforts is { Count: > 0 } known && !known.Contains(effort) ? known[^1] : effort;
    }

    public AccountService(Store store, Hub ui, IEnumerable<IProvider> providers)
    {
        (_store, _ui) = (store, ui);
        Providers = providers.ToDictionary(p => p.Id);
        Settings = store.Load<Settings>("settings");
        Catalogs = store.Load<Dictionary<string, ModelCatalog>>("models");
        _staleModels = [.. Catalogs.Keys];
        Settings.Clamp();
        I18n.Select(Settings.Language);
        _accounts = store.Load<List<Account>>("accounts");
        foreach (var a in _accounts.Where(a => a.Status is "login" or "new")) a.Status = "signed_out";
        // Default names from before the providers were shown as Claude and ChatGPT.
        foreach (var a in _accounts) a.Label = OldLabel().Replace(a.Label, m => (m.Groups[1].Value == "Codex" ? "ChatGPT " : "Claude ") + m.Groups[2].Value);
    }

    public List<Account> All { get { lock (_gate) return [.. _accounts]; } }
    public Account Get(string id) { lock (_gate) return _accounts.Find(a => a.Id == id) ?? throw new UserError(I18n.T("Hesap bulunamadı.")); }
    /// <summary>At most one account per provider takes part in a run.</summary>
    public List<Account> ActiveReady() { lock (_gate) return _accounts.Where(a => a.Active && a.Status == "ready" && Providers.ContainsKey(a.Provider)).ToList(); }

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

    /// <summary>The login the CLI already has on this PC, or null. The Claude desktop app, for example, keeps its login to itself.</summary>
    public async Task<Identity?> FindSessionAsync(string provider)
    {
        if (!Providers.TryGetValue(provider, out var p) || p.FindExecutable(Settings) is null) return null;
        try { return await p.IdentifyAsync(new Account { Provider = provider }, Settings, default) is { SignedIn: true } who ? who : null; }
        catch (Exception e) when (e is not OperationCanceledException) { return null; } // Signing in still works, and shows what is wrong.
    }

    /// <summary>Adds that login. Without one, nothing is added.</summary>
    public async Task<Account> AddExistingAsync(string provider, string? label)
    {
        if (Providers.TryGetValue(provider, out var p) && p.FindExecutable(Settings) != null && await FindSessionAsync(provider) is null)
            throw new UserError(I18n.T("Bu bilgisayardaki {0} oturumu kullanılamıyor. Tarayıcıda giriş yaparak ekleyin.", p.Name));
        return Add(provider, label, true);
    }

    /// <summary>Runs the CLI's own login. The CLI opens the browser and receives the result itself; the app only waits for it to end.</summary>
    public async Task LoginAsync(string id)
    {
        var a = Get(id);
        var p = Providers[a.Provider];
        lock (_gate) if (_logins.ContainsKey(id)) return;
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
                a.Email = who.Email; a.Plan = who.Plan; a.Status = "ready"; a.Error = null; a.LoginFailed = false;
                if (who.Email != null && _accounts.Any(x => x != a && x.Provider == a.Provider && x.Email == who.Email))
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

    async Task ReadModelsAsync(Account a, IProvider p, CancellationToken ct)
    {
        lock (_gate) if (!_staleModels.Contains(p.Id) && Catalogs.ContainsKey(p.Id)) return;
        try
        {
            if (await p.ModelsAsync(a, Settings, ct) is not { Models.Count: > 0 } models) return;
            lock (_gate)
            {
                Catalogs[p.Id] = models;
                _staleModels.Remove(p.Id);
                _store.Save("models", Catalogs);
                _ui.Publish(new { type = "models", provider = p.Id, catalog = models });
            }
        }
        catch (Exception e) when (e is not OperationCanceledException) { } // The last known list stays; the next refresh tries again.
    }

    public Task RefreshAllAsync() => Task.WhenAll(All.Where(a => Providers.ContainsKey(a.Provider)).Select(a => RefreshAsync(a.Id)));

    public void UpdateQuota(Account a, Quota q)
    {
        lock (_gate)
        {
            // A report about one window must not erase what is known about the others.
            var known = a.Quota?.Windows.Where(w => q.Windows.All(n => n.Id != w.Id)) ?? [];
            a.Quota = q with { Windows = [.. q.Windows, .. known] };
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
        var own = Path.GetFullPath(Path.Combine(_store.AccountsDir, a.Id));
        if (a.Home != null && string.Equals(Path.GetFullPath(a.Home), own, StringComparison.OrdinalIgnoreCase) && Directory.Exists(own))
            try { Directory.Delete(own, true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new UserError(I18n.T("Hesap kaldırıldı, ancak klasörü silinemedi:") + " " + own); }
    }
}
