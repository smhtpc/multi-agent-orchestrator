using System.Text;
using System.Text.RegularExpressions;

namespace Orchestrator.Core;

/// <summary>What the agents of a plan are told about each other: who does what, how far it is, and what the user has decided.</summary>
public static class Board
{
    static string Time(DateTimeOffset? at) => at is { } t ? t.ToLocalTime().ToString("HH:mm") : "";
    static string Line(string? s, int max) => ActivityFeed.Trim(Regex.Replace(s ?? "", @"\s+", " ").Trim(), max);

    /// <summary>One line for each task.</summary>
    /// <param name="own">The task of the agent that reads this.</param>
    public static string Lines(Plan plan, PlanTask? own = null, int result = 300)
    {
        var sb = new StringBuilder();
        foreach (var t in plan.Tasks)
        {
            sb.Append($"- [{t.Id}] \"{Prompts.Number(plan, t)}\": {State(t)}. {t.Title}{(t == own ? " (this is your task)" : "")}");
            if (t.Status == "skipped") { sb.Append('\n'); continue; }
            if (!t.Finished && t != own) sb.Append($". Files: {(t.Files.Count == 0 ? "unknown" : Line(string.Join(", ", t.Files), 300))}");
            if (t.Finished || t.Status == "failed") sb.Append(t.Result is { Length: > 0 } r ? ". Result: " + Line(r, result) : "");
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd();
    }

    static string State(PlanTask t)
    {
        var who = t.Provider is null ? "" : $" ({t.Provider}{(t.AssignedTo is { Length: > 0 } on ? $" account \"{on}\"" : "")}{(t.StartedAt is null ? "" : t.Finished || t.Status == "failed" ? $", {Time(t.StartedAt)} to {Time(t.FinishedAt)}" : $", since {Time(t.StartedAt)}")})";
        return t.Status switch
        {
            "asking" => "waits for the user's answer" + who,
            "waiting" => "waits for free quota",
            "skipped" => "cancelled",
            "pending" => "not started",
            _ => t.Status + who,
        };
    }

    /// <summary>The last steps of an agent, newest at the end.</summary>
    public static string Steps(IEnumerable<LogEntry> log, int count) => string.Join('\n', log.Where(e => e.Kind is "text" or "tool" or "edit").TakeLast(count).Select(e => $"- {Time(e.At)} {Line(e.Text, 300)}"));

    /// <summary>What the user answered to the questions of all agents since the plan was made. One agent asks, but the answer holds for everybody.</summary>
    public static string Decisions(IReadOnlyList<ChatMessage> messages, Plan plan)
    {
        var from = messages.TakeWhile(m => m.Plan != plan).Count();
        return string.Join('\n', messages.Skip(from).Where(m => m.Question is { State: "answered", Choices: null, Answer.Length: > 0 }).TakeLast(20).Select(m => $"- {Line(m.Text, 500)} The user answered: {Line(m.Question!.Answer, 700)}"));
    }

    /// <summary>The last messages of the chat, for a lead that did not write them itself.</summary>
    public static string Said(IReadOnlyList<ChatMessage> messages, int count) => string.Join('\n', messages.Where(m => m.Kind is "text" or "report" && m.Target is null).TakeLast(count)
        .Select(m => $"- {Time(m.At)} {(m.Author == "user" ? "User" : m.Kind == "report" ? "Report of an agent" : "Team")}: {Line(m.Text, 700)}"));

    /// <summary>Finds a task by its id or by the number that the user sees.</summary>
    public static PlanTask? Find(Plan plan, string name)
    {
        name = name.Trim().Trim('[', ']', '"', ' ');
        return plan.Tasks.Find(t => t.Id == name) ?? (Regex.Match(name, @"^\D*(\d+)$") is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) && n >= 1 && n <= plan.Tasks.Count ? plan.Tasks[n - 1] : null);
    }

    /// <summary>The other chats of a project, for a team that starts in a new one.</summary>
    public static string Chats(IEnumerable<(Conversation Chat, string Transcript)> chats) => string.Join('\n', chats.Select(x =>
    {
        var c = x.Chat;
        var open = c.Messages.FindLast(m => m.Plan is { Approved: true })?.Plan!.Tasks.Where(t => !t.Finished).ToList() ?? [];
        var last = c.Messages.FindLast(m => m.Author == "agent" && m.Kind is "final" or "report" or "text");
        return $"- \"{Line(c.Title, 100)}\", last changed {c.UpdatedAt.ToLocalTime():yyyy-MM-dd HH:mm}{(open.Count == 0 ? "" : $", unfinished tasks: {Line(string.Join("; ", open.Select(t => t.Title)), 400)}")}{(last is null ? "" : $". Last word: {Line(last.Text, 300)}")} Full text: {x.Transcript}";
    }));
}
