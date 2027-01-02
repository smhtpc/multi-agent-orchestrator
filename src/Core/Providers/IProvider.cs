namespace Orchestrator.Core.Providers;

public enum Access { ReadOnly, Write }
/// <summary>Offline: the provider could not be reached, so the same work can go on once it can.</summary>
public enum Failure { None, Quota, Auth, Offline, Other }

/// <param name="Kind">text, tool, edit, output, model, effort, now. "output" goes to the log only; "model" and "effort" report what is in use; "now" is shown but not logged; "message" is told to the user in the chat while the agent goes on, and "ask" puts <see cref="Activity.Questions"/> to them.</param>
/// <param name="Act">What the agent does at this moment, see <see cref="Doing"/>, and <paramref name="On"/> what it does it with.</param>
/// <param name="Helper">The helper that the agent called itself, when this comes from it. Its first activity has the kind "helper" and the task as text, its last one "helper-end".</param>
public record Activity(string Kind, string Text, string? Path = null, string Act = "", string On = "", string? Helper = null)
{
    public List<Asked>? Questions { get; init; }
    /// <summary>With the kind "steps": the agent's own plan for its task.</summary>
    public List<TaskStep>? Steps { get; init; }
}

/// <param name="Efforts">Empty when the model takes no effort setting.</param>
public record ModelInfo(string Id, string Label, string Description, List<string> Efforts)
{
    /// <summary>The effort that the provider uses when none is given, if it says so.</summary>
    public string? DefaultEffort { get; init; }
    /// <summary>For an alias such as "sonnet": the model that it last stood for.</summary>
    public string? Current { get; init; }
}

/// <param name="Tiers">light, standard and strong, each mapped to a model id.</param>
public record ModelCatalog(List<ModelInfo> Models, Dictionary<string, string> Tiers)
{
    public static readonly ModelCatalog Empty = new([], []);
}

/// <summary>Passes user messages to an agent while it works.</summary>
public class Steering
{
    volatile TaskCompletionSource<Func<string, Task<bool>>?> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    volatile bool _closed;
    public void Open(Func<string, Task<bool>> send) => _ready.TrySetResult(send);
    /// <summary>Holds messages until the agent is started again.</summary>
    public void Hold() { if (_ready.Task.IsCompleted) _ready = new(TaskCreationOptions.RunContinuationsAsynchronously); if (_closed) _ready.TrySetResult(null); }
    public void Close() { _closed = true; _ready.TrySetResult(null); }
    /// <summary>False when the agent cannot take the message any more, or never could.</summary>
    public async Task<bool> SendAsync(string text) => await _ready.Task is { } send && !_closed && await send(text);
}

public record AgentRequest(Account Account, string Cwd, string Prompt, string Schema, Access Access, Settings Settings)
{
    public string? Model { get; init; }
    public string? Effort { get; init; }
    public string? ResumeId { get; init; }
    /// <summary>The files that the user added to the conversation. Outside the project, so the agent needs leave to read them.</summary>
    public string? Files { get; init; }
    public Action<Activity>? OnActivity { get; init; }
    public Action<Quota>? OnQuota { get; init; }
    public Steering? Steering { get; init; }
    /// <summary>The app's own tool server. Null when the agent gets no tools beyond the CLI's.</summary>
    public Tools.ToolAccess? Tools { get; init; }
    /// <summary>The agent may call helpers of its own. They work under the same account and rules.</summary>
    public bool Helpers { get; init; }
    /// <summary>Decides whether a step that the CLI does not allow by itself may run. Null when the agent only looks.</summary>
    public Func<Tools.StepRequest, Task<bool>>? Permit { get; init; }
}

public record AgentResult(Failure Failure, string Text, System.Text.Json.JsonElement? Data = null, string? SessionId = null)
{
    public bool Ok => Failure == Failure.None;
    /// <summary>For quota failures: when the provider says the limit resets.</summary>
    public DateTimeOffset? ResetsAt { get; init; }
    public TokenUsage? Usage { get; init; }

    /// <summary>Accepts a reply only when it is a JSON object, also when the model wrapped it in a code fence.</summary>
    public static AgentResult FromText(string text, string? session)
    {
        int a = text.IndexOf('{'), b = text.LastIndexOf('}');
        if (a >= 0 && b > a)
            try { return new(Failure.None, text, System.Text.Json.JsonDocument.Parse(text[a..(b + 1)]).RootElement.Clone(), session); }
            catch (System.Text.Json.JsonException) { }
        return new(Failure.Other, I18n.T("Ajan beklenen biçimde yanıt vermedi:") + " " + ActivityFeed.Trim(text, 300), null, session);
    }
}

/// <param name="Workspace">The provider's id for the organization or workspace the login belongs to. One e-mail can have several.</param>
public record Identity(bool SignedIn, string? Email = null, string? Plan = null, string? Workspace = null, string? WorkspaceName = null)
{
    /// <summary>Equal only for the same person in the same workspace. Null when the CLI does not tell enough.</summary>
    public string? Key => Email is null || Workspace is null ? null : Email.ToLowerInvariant() + "|" + Workspace;
}

/// <summary>One agent CLI. Sign-in always happens in the CLI's own login command; the app never reads its credentials.</summary>
public interface IProvider
{
    string Id { get; }
    string Name { get; }
    /// <summary>False when the CLI has no way to keep two logins apart.</summary>
    bool MultipleAccounts { get; }
    /// <summary>The provider's official PowerShell install script. Null when there is nothing to install.</summary>
    string? InstallScript { get; }
    /// <summary>The CLI's own update command, when the copy in use is one that nothing else keeps up to date.</summary>
    IReadOnlyList<string>? UpdateArgs(Settings s) => null;
    Dictionary<string, string> InstallEnv => [];
    string? FindExecutable(Settings settings);
    IReadOnlyList<string> LoginArgs { get; }
    IReadOnlyList<string> LogoutArgs { get; }
    /// <summary>True when the login asks for input in a terminal, so its window must be shown.</summary>
    bool LoginNeedsConsole => false;
    Dictionary<string, string> Env(Account account);
    /// <summary>Settings a new account folder needs before its first use.</summary>
    void PrepareHome(string home) { }
    Task<Identity> IdentifyAsync(Account account, Settings settings, CancellationToken ct);
    /// <summary>Reads the quota without spending any, or returns null when the CLI does not expose it.</summary>
    Task<Quota?> ReadQuotaAsync(Account account, Settings settings, CancellationToken ct);
    Task<ModelCatalog> ModelsAsync(Account account, Settings settings, CancellationToken ct) => Task.FromResult(ModelCatalog.Empty);
    Task<AgentResult> RunAsync(AgentRequest request, CancellationToken ct);
}

public static class Cli
{
    public static string? Find(Settings s, string provider, string exe, params string?[] candidates) =>
        s.CliPath.TryGetValue(provider, out var custom) && !string.IsNullOrWhiteSpace(custom) ? File.Exists(custom) ? custom : null : All(exe, candidates).FirstOrDefault();

    /// <summary>The copy with the highest version. A CLI knows only the models that existed when it was built, so an old copy would hide the new ones.</summary>
    public static string? Newest(Settings s, string provider, string exe, params string?[] candidates) =>
        s.CliPath.TryGetValue(provider, out var custom) && !string.IsNullOrWhiteSpace(custom) ? File.Exists(custom) ? custom : null : Newest(All(exe, candidates), Version);

    public static string? Newest(IEnumerable<string> paths, Func<string, Version> version) => paths.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(version).FirstOrDefault();

    static Version Version(string path)
    {
        try { var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(path); return new(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart); }
        catch (IOException) { return new(0, 0); }
    }

    static IEnumerable<string> All(string exe, string?[] candidates)
    {
        // Only real executables: npm's .cmd shims pass through cmd.exe, which mangles quoted JSON arguments.
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Path.IsPathFullyQualified(dir)) continue;
            var p = Path.Combine(dir, exe);
            if (File.Exists(p)) yield return p;
        }
        foreach (var c in candidates) if (c != null && File.Exists(c)) yield return c;
    }

    public static string Require(this IProvider p, Settings s) =>
        p.FindExecutable(s) ?? throw new FileNotFoundException(I18n.T("{0} bu bilgisayarda bulunamadı. Hesap ekle menüsünden kurabilirsiniz.", p.Name));
}
