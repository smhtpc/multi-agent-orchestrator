using System.Threading.Channels;

namespace Orchestrator.Core;

/// <summary>Fan-out of JSON strings to any number of SSE clients.</summary>
public class Hub
{
    readonly Dictionary<Guid, Channel<string>> _clients = [];
    protected readonly object Gate = new();
    public int Count { get { lock (Gate) return _clients.Count; } }

    public void Publish(object message)
    {
        var json = Json.Write(message);
        lock (Gate) foreach (var c in _clients.Values) c.Writer.TryWrite(json);
    }

    public (Guid Id, ChannelReader<string> Reader) Subscribe(Func<IEnumerable<object>>? first = null)
    {
        lock (Gate)
        {
            var ch = Channel.CreateUnbounded<string>();
            foreach (var m in first?.Invoke() ?? []) ch.Writer.TryWrite(Json.Write(m));
            var id = Guid.NewGuid();
            _clients[id] = ch;
            return (id, ch.Reader);
        }
    }
    public void Unsubscribe(Guid id) { lock (Gate) if (_clients.Remove(id, out var c)) c.Writer.TryComplete(); }
}

public record AgentState(string RunId, string AgentId, string Name, string Provider, string Role, string State, string Text, string? TaskId, string? Model = null, string? Effort = null)
{
    public int V => 1;
    public string Type => "agent";
    public DateTimeOffset Ts { get; init; } = DateTimeOffset.UtcNow;
    /// <summary>Stands for the name, see <see cref="People"/>.</summary>
    public int Seat { get; init; }
    public string? Tier { get; init; }
    /// <summary>Label of the account it works with.</summary>
    public string? Account { get; init; }
    public bool? Fast { get; init; }
    /// <summary>The agent that called this helper.</summary>
    public string? Parent { get; init; }
    public string Act { get; init; } = "";
    public string On { get; init; } = "";
    /// <summary>When the current step began.</summary>
    public DateTimeOffset Since { get; init; }
    public string Person => People.Name(Seat);
    public string Rank => People.Rank(Role, Tier);
    public string Verb => Doing.Verb(Act);
    public bool Working => State is "thinking" or "debating" or "coding" or "reviewing";
}
public record RunState(string RunId, string Phase, string Text)
{
    public int V => 1;
    public string Type => "run";
    public DateTimeOffset Ts { get; init; } = DateTimeOffset.UtcNow;
}

/// <summary>Live activity (docs/EVENTS.md). Read by the UI's agent list and by the office.</summary>
public class ActivityFeed : Hub
{
    readonly Dictionary<string, AgentState> _agents = [];
    readonly Dictionary<string, RunState> _runs = [];

    public static string Trim(string? text, int max = 140)
    {
        var t = string.Join(' ', (text ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return t.Length <= max ? t : t[..(max - 1)] + "…";
    }

    public void SetModel(string id, string? model, string? effort, string account, bool fast)
    {
        lock (Gate)
        {
            if (_agents.TryGetValue(id, out var agent))
                Agent(agent with { Model = model, Effort = effort, Account = account, Fast = fast });
        }
    }

    public void Agent(AgentState a)
    {
        a = a with { Text = Trim(a.Text), On = Trim(a.On), Ts = DateTimeOffset.UtcNow };
        if (!a.Working) a = a with { Act = "", On = "" };
        lock (Gate)
        {
            var same = _agents.TryGetValue(a.AgentId, out var old) && old.Working == a.Working && (old.Act, old.On) == (a.Act, a.On);
            a = a with { Since = same ? old!.Since : a.Ts };
            if (old != null)
            {
                if (a.Role != "worker" && a.Model == null && a.Effort == null && old.Provider == a.Provider)
                    a = a with { Model = old.Model, Effort = old.Effort };
                if (old.Provider == a.Provider) a = a with { Account = a.Account ?? old.Account, Fast = a.Fast ?? old.Fast };
                if (old with { Ts = a.Ts } == a) return;
            }
            _agents[a.AgentId] = a;
            Publish(a);
        }
    }

    public void Remove(string agentId)
    {
        lock (Gate)
            if (_agents.Remove(agentId, out var a)) Publish(new { v = 1, type = "agent.removed", ts = DateTimeOffset.UtcNow, runId = a.RunId, agentId });
    }

    public void Run(string runId, string phase, string text)
    {
        lock (Gate) { var r = new RunState(runId, phase, Trim(text)); _runs[runId] = r; Publish(r); }
    }

    public void Clear(string runId)
    {
        lock (Gate)
        {
            foreach (var a in _agents.Values.Where(a => a.RunId == runId).ToList())
            {
                _agents.Remove(a.AgentId);
                Publish(new { v = 1, type = "agent.removed", ts = DateTimeOffset.UtcNow, runId, agentId = a.AgentId });
            }
            _runs.Remove(runId);
        }
    }

    public List<AgentState> Agents(string runId) { lock (Gate) return _agents.Values.Where(a => a.RunId == runId).ToList(); }

    public (Guid Id, ChannelReader<string> Reader) SubscribeWithSnapshot() => Subscribe(() =>
        new object[] { new { v = 1, type = "hello", ts = DateTimeOffset.UtcNow } }.Concat(_runs.Values).Concat(_agents.Values));
}
