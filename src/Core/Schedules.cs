namespace Orchestrator.Core;

/// <summary>Starts recurring work when its time comes. A time that passed while the app was closed is made up for once.</summary>
public class Schedules(Store store, Hub ui, Func<Schedule, string?> start)
{
    readonly object _gate = new();
    readonly List<Schedule> _all = store.Load<List<Schedule>>("schedules");

    public List<Schedule> All { get { lock (_gate) return [.. _all]; } }
    public bool Any { get { lock (_gate) return _all.Any(s => s.Enabled); } }

    void Changed() { lock (_gate) { store.Save("schedules", _all); ui.Publish(new { type = "schedules", schedules = _all }); } }

    /// <summary>Adds a schedule, or replaces the one with the same id.</summary>
    public void Put(Schedule s)
    {
        s.Title = ActivityFeed.Trim(s.Title, 60);
        s.Request = s.Request.Trim();
        s.Days = [.. s.Days.Where(d => d is >= 0 and <= 6).Distinct().Order()];
        if (s.Request == "") throw new UserError(I18n.T("Ne yapılacağını yazın."));
        if (s.Title == "") s.Title = ActivityFeed.Trim(s.Request, 60);
        s.NextAt = s.Next(DateTimeOffset.UtcNow) ?? throw new UserError(I18n.T("Saat geçersiz."));
        lock (_gate)
        {
            var i = _all.FindIndex(x => x.Id == s.Id);
            if (i < 0) _all.Add(s);
            else { (s.LastAt, s.LastConversationId) = (_all[i].LastAt, _all[i].LastConversationId); _all[i] = s; }
        }
        Changed();
    }

    public void Remove(Predicate<Schedule> match) { lock (_gate) if (_all.RemoveAll(match) == 0) return; Changed(); }

    /// <summary>Starts what is due. Work that cannot start now, for example because the project is busy, stays due.</summary>
    public void Tick(DateTimeOffset now)
    {
        List<Schedule> due;
        lock (_gate) due = [.. _all.Where(s => s.Enabled && s.NextAt <= now)];
        foreach (var s in due) Run(s, now);
    }

    public bool Run(Schedule s, DateTimeOffset now)
    {
        if (start(s) is not { } conversation) return false;
        lock (_gate) (s.LastAt, s.LastConversationId, s.NextAt) = (now, conversation, s.NextAt <= now ? s.Next(now) : s.NextAt);
        Changed();
        return true;
    }
}
