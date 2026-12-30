namespace Orchestrator.Core;

/// <summary>Decides which account does which task, and which tasks may run side by side.</summary>
public static partial class Allocator
{
    const double Reserve = 3, UnknownRemaining = 50;
    /// <summary>At this much left, a running task is handed to another provider that has at least <see cref="Plenty"/> left.</summary>
    public const double Low = 8, Plenty = 20;

    /// <summary>Rough share of a quota window one task uses. Only for spreading load; never shown as a fact.</summary>
    public static double Cost(string size) => size switch { "S" => 2, "L" => 10, _ => 5 };

    public static Account? Pick(PlanTask task, IEnumerable<Account> accounts, IReadOnlyCollection<(string AccountId, string Size)> running,
        int maxPerProvider, DateTimeOffset now)
    {
        var pool = accounts.ToList();
        if (task.Avoid != null && pool.Where(a => a.Provider != task.Avoid && a.Quota?.Remaining(now) is not <= Reserve).ToList() is { Count: > 0 } others) pool = others;
        // A pinned task waits for its provider, unless that provider is out of quota or not signed in.
        if (task.Pinned && pool.Where(a => a.Provider == task.PreferredProvider && a.Quota?.Remaining(now) is not <= Reserve).ToList() is { Count: > 0 } pinned) pool = pinned;
        return pool
            .Select(a => (Account: a, Score: Score(task, a, running.Where(r => r.AccountId == a.Id).Select(r => r.Size).ToList(), maxPerProvider, now)))
            .Where(x => x.Score != null).OrderByDescending(x => x.Score).Select(x => x.Account).FirstOrDefault();
    }

    public static double? Score(PlanTask task, Account a, IReadOnlyCollection<string> running, int maxPerProvider, DateTimeOffset now)
    {
        if (running.Count >= maxPerProvider) return null;
        var left = a.Quota?.Remaining(now);
        var free = (left ?? UnknownRemaining) - running.Sum(Cost);
        if (left != null && free <= Reserve) return null;
        var score = free;
        // Quota that is about to reset is lost if unused, so spend it first.
        if (a.Quota?.Tightest(now)?.ResetsAt is { } reset && reset > now && reset - now < TimeSpan.FromHours(1)) score += 15;
        if (task.PreferredProvider == a.Provider) score += 20;
        // An idle agent finishes the plan sooner than a queued one.
        return score - running.Count * 15;
    }

    /// <summary>The account that should take over from one whose quota is nearly used up, or null when the task is better off where it is.</summary>
    public static Account? Heir(Account from, IEnumerable<Account> pool, IReadOnlyCollection<(string AccountId, string Size)> running, int maxPerProvider, DateTimeOffset now)
    {
        if (from.Quota?.Remaining(now) is not { } left || left > Low) return null;
        if (from.Quota.Tightest(now)?.ResetsAt is { } reset && reset > now && reset - now < TimeSpan.FromMinutes(10)) return null;
        return Idle(pool.Where(a => a.Provider != from.Provider && running.Count(r => r.AccountId == a.Id) < maxPerProvider), now);
    }

    /// <summary>The account with the most quota, if it has plenty.</summary>
    public static Account? Idle(IEnumerable<Account> pool, DateTimeOffset now) =>
        pool.Where(a => (a.Quota?.Remaining(now) ?? UnknownRemaining) >= Plenty).MaxBy(a => a.Quota?.Remaining(now) ?? UnknownRemaining);

    /// <summary>The soonest moment one of the accounts can work again, or null if unknown.</summary>
    public static DateTimeOffset? NextReset(IEnumerable<Account> accounts, DateTimeOffset now) =>
        accounts.Select(a =>
        {
            if (a.Quota is not { } q) return now;
            if (q.BlockedUntil > now || q.Exhausted(now)) return q.AvailableAt(now);
            return q.Remaining(now) <= Reserve ? q.Tightest(now)?.ResetsAt : now;
        }).Where(x => x != null).Min();

    /// <summary>Tells the user why this account got the task.</summary>
    public static string Explain(PlanTask t, Account chosen, IReadOnlyCollection<Account> pool, Func<string, string> name, DateTimeOffset now)
    {
        if (t.Pinned && t.PreferredProvider == chosen.Provider) return t.ChosenByUser ? I18n.T("Bu ajanı siz seçtiniz.") : I18n.T("İsteğinizde bu ajan belirtilmişti.");
        string Left(Account a) => $"{name(a.Provider)} {(a.Quota?.Remaining(now) is { } q ? (q / 100.0).ToString("P0", I18n.Culture) : I18n.T("bilinmiyor"))}";
        var quota = I18n.T("Kalan kota:") + " " + string.Join(", ", pool.Select(Left)) + ".";
        if (t.Pinned) return I18n.T("{0} şu an kullanılamıyor. {1}", name(t.PreferredProvider), quota);
        if (pool.Count == 1) return I18n.T("Kullanılabilir tek ajan.") + " " + quota;
        return (t.PreferredProvider == chosen.Provider ? (I18n.T("Plan bu ajanı önerdi.") + " ") : t.PreferredProvider == "any" ? (I18n.T("Kota ve yüke göre en uygunu.") + " ") : (I18n.T("Planın önerdiği ajan yerine, kota ve yük nedeniyle.") + " ")) + quota;
    }

    /// <summary>Fills in who would get each unstarted task if work began now.</summary>
    public static void Preview(Plan plan, List<Account> pool, int maxPerProvider, Func<string, PlanTask, string?> model, Func<string, string> name, DateTimeOffset now)
    {
        var load = new List<(string, string)>();
        foreach (var t in plan.Tasks.Where(t => t.Status is "pending" or "waiting"))
        {
            // Tasks run in turns, so the limit on parallel work does not apply here; only the quota they use up does.
            var a = Pick(t, pool, load, int.MaxValue, now);
            t.ExpectedProvider = a?.Provider;
            t.UsedModel = a is null ? null : model(a.Provider, t);
            t.AssignReason = a is null ? null : Explain(t, a, pool, name, now);
            if (a != null) load.Add((a.Id, t.Size));
        }
    }

    public static bool Conflicts(PlanTask a, PlanTask b)
    {
        if (a.PartOf == b.Id || b.PartOf == a.Id) return false; // They agreed on who does what.
        // A task that does not say what it touches may touch anything.
        if (a.Files.Count == 0 || b.Files.Count == 0) return true;
        return a.Files.Any(x => b.Files.Any(y => Overlap(Root(x), Root(y))));
    }

    /// <summary>The fixed part of a path pattern: "src/api/**/*.cs" becomes "src/api".</summary>
    public static string Root(string pattern)
    {
        var parts = pattern.Replace('\\', '/').ToLowerInvariant().Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p != ".").TakeWhile(p => p.IndexOfAny(['*', '?', '{', '[']) < 0);
        return string.Join('/', parts);
    }

    static bool Overlap(string a, string b) => a == b || a == "" || b == "" || a.StartsWith(b + "/") || b.StartsWith(a + "/");

    public static bool InScope(PlanTask t, string relativePath) =>
        t.Files.Count == 0 || t.Files.Any(f => Root(f) is var r && (r == "" || Root(relativePath) == r || Root(relativePath).StartsWith(r + "/")));

    /// <summary>Tasks that can start now, those that unblock the most work first.</summary>
    public static List<PlanTask> Ready(Plan plan)
    {
        // A task waiting for the user's answer still owns its files.
        var running = plan.Tasks.Where(t => t.Status is "running" or "asking").ToList();
        var done = plan.Tasks.Where(t => t.Finished).Select(t => t.Id).ToHashSet();
        return plan.Tasks.Where(t => t.Status is "pending" or "waiting" && t.DependsOn.All(done.Contains) && !running.Any(r => Conflicts(r, t)))
            .OrderByDescending(t => ChainCost(plan, t)).ToList();
    }

    static double ChainCost(Plan plan, PlanTask t) =>
        Cost(t.Size) + plan.Tasks.Where(x => x.DependsOn.Contains(t.Id)).Select(x => ChainCost(plan, x)).DefaultIfEmpty(0).Max();

    /// <summary>Returns the problem with a plan, or null when it can be executed.</summary>
    public static string? Validate(Plan plan)
    {
        if (plan.Tasks.Count == 0) return I18n.T("Planda görev yok.");
        if (plan.Tasks.Count(t => !t.Finished) > 24) return I18n.T("Planda 24'ten fazla görev var. Küçük görevleri birleştirin.");
        if (plan.Tasks.GroupBy(t => t.Id).FirstOrDefault(g => g.Count() > 1 || g.Key == "") is { } dup) return I18n.T("Görev kimliği '{0}' boş veya tekrarlanmış.", dup.Key);
        if (plan.Tasks.Find(t => !TaskId().IsMatch(t.Id)) is { } odd) return I18n.T("Görev kimliği '{0}' 1–24 karakter olmalı. Harf, rakam, '-' ve '_' kullanılabilir.", odd.Id);
        var ids = plan.Tasks.Select(t => t.Id).ToHashSet();
        foreach (var t in plan.Tasks)
        {
            if (t.DependsOn.FirstOrDefault(d => !ids.Contains(d)) is { } missing) return I18n.T("'{0}' görevi bilinmeyen '{1}' görevine bağlı.", t.Id, missing);
            if (t.Files.FirstOrDefault(f => f.Contains("..") || Path.IsPathRooted(f)) is { } bad) return I18n.T("'{0}' görevindeki '{1}' yolu proje klasörünün dışında.", t.Id, bad);
        }
        var left = plan.Tasks.ToList();
        var ok = new HashSet<string>();
        while (left.Count > 0)
        {
            var next = left.Where(t => t.DependsOn.All(ok.Contains)).ToList();
            if (next.Count == 0) return I18n.T("Görev bağımlılıkları döngü oluşturuyor.");
            foreach (var t in next) { ok.Add(t.Id); left.Remove(t); }
        }
        return null;
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z0-9_-]{1,24}$")] private static partial System.Text.RegularExpressions.Regex TaskId();
}
