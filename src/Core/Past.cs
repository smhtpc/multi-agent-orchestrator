using System.Text;
using System.Text.RegularExpressions;

namespace Orchestrator.Core;

/// <summary>Where a lead's own conversation with a provider can be taken up again when the user writes the next message. The provider's CLI keeps it, and shortens it by itself when it gets long.</summary>
/// <param name="Upto">What was said in the chat after this moment is not in it.</param>
public record LeadSession(string Account, string Session, string Folder, DateTimeOffset Upto, string AgentId);

/// <summary>What an agent that was not there is told about the chat so far.</summary>
public static class Past
{
    // Characters. Recent messages are given in full, older ones shortened; the rest is in the transcript.
    const int Recent = 60_000, Older = 30_000, Single = 12_000;

    /// <param name="own">The agent that is told. It knows its own replies.</param>
    public static string Text(IReadOnlyList<ChatMessage> messages, string transcript, Func<ChatMessage, string> files, DateTimeOffset? after = null, string? own = null)
    {
        // A plan is written once and changes while the work goes on, so its state is news although the message is old.
        var plan = after is null ? null : messages.LastOrDefault(m => m.Plan is { Approved: true } p && p.Tasks.Any(t => !t.Finished || t.FinishedAt > after));
        var all = messages.Where(m => Counts(m) && (after is not { } t || m == plan || m.At > t && !(own != null && m.AgentId == own && m.Kind == "text"))).ToList();
        var lines = new List<string>();
        int full = Recent, rest = Older, left = 0;
        var cut = false;
        for (var i = all.Count - 1; i >= 0; i--)
        {
            var m = all[i];
            var text = Render(m) + files(m);
            var user = m.Author == "user";
            // What the user asked for first often holds for the whole chat.
            var limit = full >= Math.Min(text.Length, Single) ? Single : i == 0 && user && after is null ? 6000 : rest > 0 ? user ? 2000 : 500 : 0;
            if (limit == 0) { left++; continue; }
            if (text.Length > limit) { text = text[..limit] + "… [shortened]"; cut = true; }
            if (full > 0) full -= text.Length; else rest -= text.Length;
            if (left > 0 && i == 0) lines.Add($"[{left} messages left out]");
            lines.Add($"{(user ? m.Target is null ? "User" : $"User, only to {m.Name}" : "Team" + (m.Name is { Length: > 0 } n ? $" ({n})" : ""))}: {text}");
        }
        if (left > 0 && !lines.Any(l => l.EndsWith("left out]"))) lines.Add($"[{left} earlier messages left out]");
        if (lines.Count == 0) return "";
        lines.Reverse();
        return string.Join("\n\n", lines) + (cut || left > 0 ? $"\n\n[The complete chat is in {transcript}. Search it before you rely on something that is shortened or left out here.]" : "");
    }

    static bool Counts(ChatMessage m) => m.Kind is "text" or "report" or "final" or "question" or "plan" or "review" or "changes" or "error";

    static string Render(ChatMessage m)
    {
        var s = new StringBuilder();
        if (m.Plan is { } p)
        {
            s.Append($"[plan{(p.Approved ? "" : ", not approved")}] {p.Title}: {p.Summary}\nDecision: {p.Decision}");
            foreach (var t in p.Tasks) s.Append($"\n- \"{Prompts.Number(p, t)}\": {t.Title} ({t.Status}{(t.Provider is null ? "" : ", " + t.Provider)}){(t.Result is { Length: > 0 } r ? ": " + ActivityFeed.Trim(r, 900) : "")}");
        }
        else s.Append(m.Text);
        if (m.Question is { } q) s.Append(q.Answer is { Length: > 0 } a ? "\nThe user answered: " + (q.Choices?.Find(c => c.Id == a)?.Label ?? a) : "\n(no answer)");
        if (m.Changes is { Files: { Count: > 0 } f })
            s.Append($"\nFiles changed: {string.Join(", ", f.Take(60).Select(x => $"{x.Path} ({x.Status}{(x.Undone ? ", undone by the user" : "")})"))}{(f.Count > 60 ? $" and {f.Count - 60} more" : "")}");
        return s.ToString();
    }

    /// <summary>The whole chat as text, for agents that look something up in it.</summary>
    public static string Transcript(IEnumerable<ChatMessage> messages, Func<ChatMessage, string> files) =>
        string.Join("\n\n", messages.Where(m => Counts(m) || m.Kind is "proposal" or "critique").Select(m => $"## {(m.Author == "user" ? "User" : "Team " + m.Name)}, {m.At.ToLocalTime():yyyy-MM-dd HH:mm}{(m.Kind == "text" ? "" : ", " + m.Kind)}\n{Render(m)}{files(m)}"));

    /// <summary>What an attempt that was cut off did, for the agent that goes on.</summary>
    public static string Steps(IReadOnlyList<LogEntry> log)
    {
        var steps = log.Where(e => e.Kind is "tool" or "edit" or "text").ToList();
        if (steps.Count == 0) return "";
        var edited = steps.Where(e => e.Kind == "edit").Select(e => Regex.Replace(ActivityFeed.Trim(e.Text, 200), @"\s+", " ")).Distinct().TakeLast(40).ToList();
        return "The earlier attempt went like this" + (steps.Count > 40 ? $" (last 40 of {steps.Count} steps)" : "") + ":\n" + string.Join('\n', steps.TakeLast(40).Select(e => "- " + ActivityFeed.Trim(e.Text.Replace('\n', ' '), 400))) +
            (edited.Count > 0 ? "\nFiles it changed: " + string.Join("; ", edited) : "");
    }
}

/// <summary>Something the agents of a project should still know in the next chat.</summary>
public class MemoryNote
{
    public string Id { get; set; } = NewId.Short()[..6];
    public string Text { get; set; } = "";
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>The provider that wrote it, or "user".</summary>
    public string By { get; set; } = "user";
}
