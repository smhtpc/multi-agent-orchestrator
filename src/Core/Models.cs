using System.Text.Json;
using System.Text.Json.Serialization;

namespace Orchestrator.Core;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    public static string Write(object value) => JsonSerializer.Serialize(value, Options);
    public static T? Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);

    public static string? Str(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    public static double? Num(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    public static bool Bool(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    public static JsonElement? Obj(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? e.GetProperty(name) : null;
    public static List<string> Strings(this JsonElement e, string name) =>
        e.Obj(name) is { ValueKind: JsonValueKind.Array } a
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
}

/// <summary>One quota window (for example the 5-hour or the weekly one).</summary>
/// <param name="Scoped">True when the window covers only some models, so it does not decide whether the account is usable.</param>
public record QuotaWindow(string Id, string Label, double UsedPercent, DateTimeOffset? ResetsAt, bool Scoped = false)
{
    public double UsedAt(DateTimeOffset now) => ResetsAt is { } r && r <= now ? 0 : UsedPercent;
}

public record Quota
{
    public List<QuotaWindow> Windows { get; init; } = [];
    /// <summary>Set when the provider rejected a request because of the usage limit.</summary>
    public DateTimeOffset? BlockedUntil { get; init; }
    public DateTimeOffset FetchedAt { get; init; } = DateTimeOffset.UtcNow;
    public string? Note { get; init; }

    /// <summary>Percent left in the tightest window, or null when the provider gives no figure.</summary>
    public double? Remaining(DateTimeOffset now)
    {
        if (BlockedUntil > now) return 0;
        var w = Windows.Where(x => !x.Scoped).ToList();
        return w.Count == 0 ? null : Math.Clamp(100 - w.Max(x => x.UsedAt(now)), 0, 100);
    }
    public QuotaWindow? Tightest(DateTimeOffset now) => Windows.Where(x => !x.Scoped).MaxBy(x => x.UsedAt(now));
    public bool Exhausted(DateTimeOffset now) => Remaining(now) is <= 0;
    /// <summary>When an exhausted account becomes usable again.</summary>
    public DateTimeOffset? AvailableAt(DateTimeOffset now)
    {
        if (!Exhausted(now)) return now;
        var full = Windows.Where(x => !x.Scoped && x.UsedAt(now) >= 100).Select(x => x.ResetsAt).ToList();
        if (BlockedUntil > now) full.Add(BlockedUntil);
        return full.Any(x => x is null) ? null : full.Max();
    }
}

public class Account
{
    public string Id { get; set; } = NewId.Short();
    public string Provider { get; set; } = "";
    public string Label { get; set; } = "";
    /// <summary>The CLI's own config directory for this account. Null means the CLI's default login on this PC.</summary>
    public string? Home { get; set; }
    public string? Email { get; set; }
    public string? Plan { get; set; }
    /// <summary>Who is signed in, for telling accounts apart (<see cref="Providers.Identity.Key"/>). Null while unknown.</summary>
    public string? Key { get; set; }
    public string? WorkspaceName { get; set; }
    /// <summary>new, login, ready, signed_out, error</summary>
    public string Status { get; set; } = "new";
    public string? Error { get; set; }
    public bool LoginFailed { get; set; }
    /// <summary>The account the orchestrator uses for its provider. One per provider; the user changes it, and for Claude the app does when the limit ends.</summary>
    public bool Active { get; set; }
    public Quota? Quota { get; set; }
}

public class Project
{
    public string Id { get; set; } = NewId.Short();
    public string Name { get; set; } = "";
    public string Path { get; set; } = "";
    /// <summary>What the user wants every agent in this project to know and follow.</summary>
    public string Instructions { get; set; } = "";
    /// <summary>Project-relative files the agents are pointed to.</summary>
    public List<string> Pinned { get; set; } = [];
    public List<ProjectView> Views { get; set; } = [];
    /// <summary>What agents or the user noted for later chats. Replaced as a whole, never changed in place.</summary>
    public List<MemoryNote> Memory { get; set; } = [];
    /// <summary>When the project was last added, opened from the taskbar or given work.</summary>
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>A file of the project shown in the side panel.</summary>
public class ProjectView
{
    public string Id { get; set; } = NewId.Short();
    public string Title { get; set; } = "";
    public string Path { get; set; } = "";
}

/// <summary>Work that starts by itself at a time of day.</summary>
public class Schedule
{
    public string Id { get; set; } = NewId.Short();
    public string ProjectId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Request { get; set; } = "";
    /// <summary>0 is Sunday. Empty means every day.</summary>
    public List<int> Days { get; set; } = [];
    public string Time { get; set; } = "09:00";
    /// <summary>Starts the plan without waiting for approval.</summary>
    public bool Auto { get; set; }
    public bool Enabled { get; set; } = true;
    public DateTimeOffset? NextAt { get; set; }
    public DateTimeOffset? LastAt { get; set; }
    public string? LastConversationId { get; set; }

    /// <summary>The first matching local time after the given moment.</summary>
    public DateTimeOffset? Next(DateTimeOffset after)
    {
        if (!TimeOnly.TryParseExact(Time, "HH:mm", out var t)) return null;
        var local = after.ToLocalTime();
        for (var i = 0; i < 9; i++)
        {
            var at = DateOnly.FromDateTime(local.DateTime).AddDays(i).ToDateTime(t);
            if (Days.Count > 0 && !Days.Contains((int)at.DayOfWeek)) continue;
            var when = new DateTimeOffset(at, TimeZoneInfo.Local.GetUtcOffset(at));
            if (when > after) return when.ToUniversalTime();
        }
        return null;
    }
}

public class Settings
{
    public string Language { get; set; } = "";
    public int DebateRounds { get; set; } = 2;
    public bool ApprovePlan { get; set; } = true;
    public int MaxParallel { get; set; } = 3;
    public int MaxPerProvider { get; set; } = 2;
    public int ReviewRounds { get; set; } = 1;
    /// <summary>auto: the CLI's own safety review decides on commands. edits: file edits only, other commands are refused.</summary>
    public string Permission { get; set; } = "auto";
    /// <summary>Agents may open programs on the user's screen and use them.</summary>
    public bool Desktop { get; set; } = true;
    /// <summary>Agents answer sooner: ChatGPT uses its fast service, which spends quota sooner, and Claude thinks one step less.</summary>
    public bool Fast { get; set; }
    /// <summary>An idle provider takes over a part of a task that another one is working on.</summary>
    public bool Help { get; set; } = true;
    public Dictionary<string, string> LeadModel { get; set; } = [];
    public Dictionary<string, string> LeadEffort { get; set; } = [];
    /// <summary>The effort a provider uses for every task instead of the one in the plan.</summary>
    public Dictionary<string, string> TaskEffort { get; set; } = [];
    /// <summary>Which model a provider uses for a tier, keyed "codex:light". Missing keys use the provider's own mapping.</summary>
    public Dictionary<string, string> TierModel { get; set; } = [];
    public Dictionary<string, string> CliPath { get; set; } = [];

    public void Clamp()
    {
        DebateRounds = Math.Clamp(DebateRounds, 0, 5);
        MaxParallel = Math.Clamp(MaxParallel, 1, 8);
        MaxPerProvider = Math.Clamp(MaxPerProvider, 1, 6);
        ReviewRounds = Math.Clamp(ReviewRounds, 0, 3);
        if (Permission is not ("auto" or "edits")) Permission = "auto";
    }
}

/// <summary>One step of the list an agent keeps for its task. Status: todo, doing or done.</summary>
public record TaskStep(string Text, string Status);

public class PlanTask
{
    /// <summary>What the task consists of, as its agent last told it.</summary>
    public List<TaskStep>? Steps { get; set; }
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Instructions { get; set; } = "";
    public List<string> Files { get; set; } = [];
    public List<string> DependsOn { get; set; } = [];
    public string Size { get; set; } = "M";
    /// <summary>light, standard, strong. Each provider maps a tier to one of its models, because quota decides late who does the task.</summary>
    public string Tier { get; set; } = "standard";
    public string Effort { get; set; } = "medium";
    /// <summary>The effort it was started with.</summary>
    public string? UsedEffort { get; set; }
    /// <summary>It was started in fast mode.</summary>
    public bool UsedFast { get; set; }
    /// <summary>The planner's reason for tier, effort and agent.</summary>
    public string Why { get; set; } = "";
    public string PreferredProvider { get; set; } = "any";
    /// <summary>The user asked for this provider by name, so quota does not outweigh the choice.</summary>
    public bool Pinned { get; set; }
    /// <summary>The Claude account the user named for this task. Empty means the one in use.</summary>
    public string? Account { get; set; }
    /// <summary>The user changed agent, model or effort on the plan card.</summary>
    public bool ChosenByUser { get; set; }
    /// <summary>An exact model the user picked. Only used with PreferredProvider.</summary>
    public string? Model { get; set; }
    /// <summary>The task this one was split off from. Both may run at the same time although their files overlap.</summary>
    public string? PartOf { get; set; }
    /// <summary>The provider that gave the task away because its quota ran low.</summary>
    public string? Avoid { get; set; }
    /// <summary>The planned model was refused, so the provider's default is used.</summary>
    public bool ModelFallback { get; set; }
    /// <summary>Who would get the task if work started now. An estimate until the task runs.</summary>
    public string? ExpectedProvider { get; set; }
    /// <summary>The model for ExpectedProvider or, once running, the one in use. Null means the CLI's default.</summary>
    public string? UsedModel { get; set; }
    public string? AssignReason { get; set; }
    /// <summary>Key of the agent's log.</summary>
    public string? AgentId { get; set; }
    public TokenUsage? Usage { get; set; }
    public int Questions { get; set; }
    /// <summary>What the user said about this task after the plan was made.</summary>
    public List<string> Notes { get; set; } = [];
    /// <summary>pending, running, asking, waiting, done, failed, skipped</summary>
    public string Status { get; set; } = "pending";
    public string? AssignedTo { get; set; }
    public string? Provider { get; set; }
    public string? Result { get; set; }
    public string? Warning { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    /// <summary>What the agent did before the work moved to another PC, where its log does not exist.</summary>
    public string? Trail { get; set; }
    /// <summary>The agent of the attempt before this one.</summary>
    [JsonIgnore] public string? Before { get; set; }
    [JsonIgnore] public bool Finished => Status is "done" or "skipped";
}

/// <param name="Input">Everything read, including what came from the cache and what was written to it.</param>
public record TokenUsage(long Input, long Cached, long Output, long Written = 0)
{
    public static TokenUsage operator +(TokenUsage? a, TokenUsage b) => a is null ? b : new(a.Input + b.Input, a.Cached + b.Cached, a.Output + b.Output, a.Written + b.Written);
}

/// <summary>A question an agent asked the user.</summary>
public class Question
{
    /// <summary>open, answered, closed, skipped (nobody answered in time, so the step was left out)</summary>
    public string State { get; set; } = "open";
    public string? Answer { get; set; }
    public string? TaskTitle { get; set; }
    /// <summary>Answers the agent suggests. The user picks from them or writes something else.</summary>
    public List<Option>? Options { get; set; }
    /// <summary>More than one option can be picked.</summary>
    public bool Multiple { get; set; }
    /// <summary>Set when the question is answered with a button. Then only these answers count.</summary>
    public List<Choice>? Choices { get; set; }
}

public record Choice(string Id, string Label);
public record Option(string Label, string Description, bool Recommended = false);

/// <summary>A question as an agent wrote it.</summary>
public record Asked(string Text, List<Option>? Options, bool Multiple)
{
    /// <summary>Reads "questions". The plain text is used when the agent gave only that.</summary>
    public static List<Asked> From(JsonElement? reply, string? plain)
    {
        var list = (reply?.Obj("questions") is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().ToList() : []).Where(q => !string.IsNullOrWhiteSpace(q.Str("question"))).Take(4).Select(q =>
        {
            var o = (q.Obj("options") is { ValueKind: JsonValueKind.Array } x ? x.EnumerateArray().ToList() : [])
                .Select(x => new Option((x.Str("label") ?? "").Trim(), (x.Str("description") ?? "").Trim(), x.Bool("recommended"))).Where(x => x.Label != "").DistinctBy(x => x.Label).Take(6).ToList();
            return new Asked(q.Str("question")!.Trim(), o.Count > 1 ? o : null, o.Count > 1 && q.Bool("multiple"));
        }).ToList();
        return list.Count > 0 || string.IsNullOrWhiteSpace(plain) ? list : [new(plain, null, false)];
    }
}

public class FileChange
{
    public string Path { get; set; } = "";
    /// <summary>A, M, D</summary>
    public string Status { get; set; } = "M";
    /// <summary>Null for binary files.</summary>
    public int? Added { get; set; }
    public int? Removed { get; set; }
    public bool Undone { get; set; }
}

public class ChangeSet
{
    public string Before { get; set; } = "";
    public string After { get; set; } = "";
    public List<FileChange> Files { get; set; } = [];
}

public record LogEntry(DateTimeOffset At, string Kind, string Text);

public class Plan
{
    public string Title { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Decision { get; set; } = "";
    public List<PlanTask> Tasks { get; set; } = [];
    public List<string> Verification { get; set; } = [];
    public bool Approved { get; set; }
    /// <summary>What the user asked for, with everything said before the plan. Kept for a run that is continued later.</summary>
    public string? Request { get; set; }
}

public class ChatMessage
{
    public string? Model { get; set; }
    /// <summary>"default" when the CLI chose it and did not say which.</summary>
    public string? Effort { get; set; }
    /// <summary>Label of the account it was written with.</summary>
    public string? Account { get; set; }
    /// <summary>Written in fast mode.</summary>
    public bool Fast { get; set; }
    public string Id { get; set; } = NewId.Short();
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>user, agent, system</summary>
    public string Author { get; set; } = "system";
    /// <summary>text, proposal, critique, question, plan, report (what a finished task tells the user), review, final, changes, notice, error</summary>
    public string Kind { get; set; } = "text";
    public string? Provider { get; set; }
    public string? Name { get; set; }
    public string Text { get; set; } = "";
    public List<string> Tags { get; set; } = [];
    public List<Attachment>? Files { get; set; }
    public Plan? Plan { get; set; }
    public Question? Question { get; set; }
    public ChangeSet? Changes { get; set; }
    /// <summary>Set on a question to one member and on its answer: the agent, or the provider when no agent was meant.</summary>
    public string? Target { get; set; }
    /// <summary>The question that this answers.</summary>
    public string? ReplyTo { get; set; }
    /// <summary>Key of the log of the agent that wrote this.</summary>
    public string? AgentId { get; set; }
    /// <summary>Tokens of the whole run by provider, on its last message.</summary>
    public Dictionary<string, TokenUsage>? Usage { get; set; }
}

public class Conversation
{
    public string Id { get; set; } = NewId.Short();
    public string ProjectId { get; set; } = "";
    public static string NewTitle => I18n.T("Yeni sohbet");
    public string Title { get; set; } = NewTitle;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>idle, running, approval, question, interrupted</summary>
    public string Status { get; set; } = "idle";
    public List<ChatMessage> Messages { get; set; } = [];
    public List<string> Runs { get; set; } = [];
    /// <summary>Folders outside the project that the user allowed in this chat.</summary>
    public List<string> Folders { get; set; } = [];
    /// <summary>Tokens of all work in this chat by provider. Null in chats of earlier versions until they are counted.</summary>
    public Dictionary<string, TokenUsage>? Usage { get; set; }
    [JsonIgnore] public bool Busy => Status is "running" or "approval" or "question";
    [JsonIgnore] public object Gate { get; } = new();

    /// <summary>True for a question of an unfinished task whose run stopped before the answer. Answering it goes on with the work. Once the task starts anew, its agent is another one.</summary>
    public bool Waits(ChatMessage m) => !Busy && m.Question is { State: "closed", Choices: null } && m.AgentId is { } id
        && Messages.FindLast(x => x.Plan is { Approved: true })?.Plan!.Tasks.Any(t => !t.Finished && t.AgentId == id) == true;

    /// <summary>Puts a run that nobody carries on any more into the state from which it can be continued.</summary>
    public void Settle()
    {
        if (!Busy) return;
        foreach (var t in Messages.Where(m => m.Plan is { Approved: true }).SelectMany(m => m.Plan!.Tasks).Where(t => t.Status is "running" or "waiting" or "asking")) t.Status = "pending";
        foreach (var m in Messages.Where(m => m.Question is { State: "open" })) m.Question!.State = "closed";
        Status = Messages.FindLast(m => m.Plan != null)?.Plan is { Approved: true } p && p.Tasks.Any(t => !t.Finished) ? "interrupted" : "idle";
    }
}

public static class NewId
{
    public static string Short() => Guid.NewGuid().ToString("N")[..12];
}
