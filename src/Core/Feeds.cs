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

    public void SetModel(string id, string? model, string? effort)
    {
        lock (Gate)
        {
            if (_agents.TryGetValue(id, out var agent))
                Agent(agent with { Model = model, Effort = effort });
        }
    }

    public void Agent(AgentState a)
    {
        a = a with { Text = Trim(a.Text), Ts = DateTimeOffset.UtcNow };
        lock (Gate)
        {
            if (_agents.TryGetValue(a.AgentId, out var old))
            {
                if (a.Role != "worker" && a.Model == null && a.Effort == null && old.Provider == a.Provider)
                    a = a with { Model = old.Model, Effort = old.Effort };
                if (old with { Ts = a.Ts } == a) return;
            }
            _agents[a.AgentId] = a;
            Publish(a);
        }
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
