namespace Orchestrator.Core;

/// <summary>What the agents of a project or of one chat have used.</summary>
public static class UsageReport
{
    public record Row(string Kind, string? Id, string Title, string? Provider, string? Model, int Files, long Tokens);
    public record ByProvider(string Id, TokenUsage Usage);
    /// <param name="Back">The report is about one chat, and there is one about the project.</param>
    public record Report(string Title, bool Back, int Tasks, int Files, List<ByProvider> Providers, List<Row> Rows);

    static long Total(TokenUsage u) => u.Input + u.Output;

    public static Report Of(Store store, Project project, IReadOnlyList<Conversation> chats, bool one)
    {
        var sum = new Dictionary<string, TokenUsage>();
        var rows = new List<Row>();
        var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var done = 0;
        foreach (var c in chats)
        {
            store.CountUsage(c);
            lock (c.Gate)
            {
                foreach (var (p, u) in c.Usage!) sum[p] = sum.GetValueOrDefault(p) + u;
                var files = c.Messages.Where(m => m.Changes != null).SelectMany(m => m.Changes!.Files).Select(f => f.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
                all.UnionWith(files);
                var tasks = c.Messages.Where(m => m.Plan != null).SelectMany(m => m.Plan!.Tasks).ToList();
                done += tasks.Count(t => t.Status == "done");
                var total = c.Usage.Values.Sum(Total);
                if (!one) { if (total > 0) rows.Add(new("chat", c.Id, c.Title, null, null, files.Count, total)); continue; }
                rows.AddRange(tasks.Where(t => t.Usage != null).Select(t => new Row("task", t.Id, t.Title, t.Provider, t.UsedModel, 0, Total(t.Usage!))));
                if (total - rows.Sum(r => r.Tokens) is > 0 and var rest) rows.Add(new("rest", null, "", null, null, 0, rest));
            }
        }
        return new(one && chats.Count > 0 ? chats[0].Title : project.Name, one, done, all.Count, [.. sum.OrderByDescending(x => Total(x.Value)).Select(x => new ByProvider(x.Key, x.Value))], [.. rows.OrderByDescending(r => r.Tokens)]);
    }
}
