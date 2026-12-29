using System.Text.Json;

namespace Orchestrator.Core.Providers;

/// <summary>
/// Google's Antigravity CLI (agy), which replaced Gemini CLI for personal accounts in June 2026.
/// Written from its documentation and not yet run against a real installation. The CLI keeps its login in the Windows
/// credential store with no per-account switch, so only one account is possible.
/// </summary>
public class AntigravityProvider(string scratchDir) : IProvider
{
    public string Id => "gemini";
    public string Name => "Gemini (Antigravity CLI)";
    public bool MultipleAccounts => false;
    public string InstallUrl => "https://antigravity.google/docs/install?tab=cli";
    public IReadOnlyList<string> LoginArgs => ["login"];
    public IReadOnlyList<string> LogoutArgs => ["logout"];
    // Not verified without a terminal, so the window stays visible.
    public bool LoginNeedsConsole => true;

    public string? FindExecutable(Settings s) => Cli.Find(s, Id, "agy.exe",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "agy", "bin", "agy.exe"));

    public Dictionary<string, string> Env(Account a) => [];

    public async Task<Identity> IdentifyAsync(Account a, Settings s, CancellationToken ct)
    {
        var (code, _, _) = await Processes.CaptureAsync(Processes.Info(this.Require(s), ["login", "--status"], scratchDir), null, TimeSpan.FromSeconds(30), ct);
        return new(code == 0);
    }

    // "agy usage --json" exists, but its fields are undocumented, so the quota is shown as unknown rather than guessed.
    public Task<Quota?> ReadQuotaAsync(Account a, Settings s, CancellationToken ct) => Task.FromResult<Quota?>(null);

    public async Task<AgentResult> RunAsync(AgentRequest r, CancellationToken ct)
    {
        var args = new List<string> { "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--json-schema", r.Schema,
            "--mode", r.Access == Access.ReadOnly ? "plan" : r.Settings.Permission == "auto" ? "auto" : "accept-edits", "--sandbox" };
        if (!string.IsNullOrWhiteSpace(r.Model)) args.AddRange(["--model", r.Model]);
        if (r.ResumeId != null) args.AddRange(["--conversation", r.ResumeId]);

        AgentResult? result = null;
        void OnLine(string line)
        {
            JsonDocument doc;
            try { doc = JsonDocument.Parse(line); } catch (JsonException) { return; }
            using (doc)
            {
                var e = doc.RootElement;
                if (e.Str("event") == "step_update" && e.Obj("step_update") is { } u && u.Str("step_type") == "tool" && u.Str("state") == "ACTIVE")
                    r.OnActivity?.Invoke(new("tool", u.Str("tool_name") ?? I18n.T("Araç")));
                else if (e.Str("event") == "result" && e.Obj("result") is { } x)
                {
                    var id = x.Str("conversation_id");
                    var error = x.Str("error") ?? x.Obj("error")?.Str("message") ?? x.Str("status") ?? "";
                    result = x.Str("status") == "SUCCESS"
                        ? x.Obj("structured_output") is { } data ? new(Failure.None, x.Str("response") ?? "", data.Clone(), id) : AgentResult.FromText(x.Str("response") ?? "", id)
                        : new(error.Contains("quota", StringComparison.OrdinalIgnoreCase) ? Failure.Quota
                            : error.Contains("authentication required", StringComparison.OrdinalIgnoreCase) ? Failure.Auth : Failure.Other, error, null, id);
                }
            }
        }
        var input = Json.Write(new { @event = "user", message = new { content = r.Prompt } }) + "\n";
        var (code, err) = await Processes.RunAsync(Processes.Info(this.Require(r.Settings), args, r.Cwd), input, OnLine, ct);
        return result ?? new(Failure.Other, I18n.T("Antigravity CLI sonuç vermeden kapandı (kod {0}). {1}", code, ActivityFeed.Trim(err, 400)));
    }
}
