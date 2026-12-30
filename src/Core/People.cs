namespace Orchestrator.Core;

/// <summary>The names and ranks under which the user sees the agents. Both follow the language of the app, so only the seat is stored.</summary>
public static class People
{
    // Seats: 0-2 leads, 3-5 reviewers (Claude, ChatGPT, others), 6-21 workers, 22-29 helpers that an agent called itself.

    static int Member(string provider) => provider switch { "claude" => 0, "codex" => 1, _ => 2 };
    public static int Lead(string provider) => Member(provider);
    public static int Reviewer(string provider) => 3 + Member(provider);
    public static int Worker(Plan plan, PlanTask t) => 6 + Math.Max(0, plan.Tasks.FindIndex(x => x.Id == t.Id)) % 16;
    public static int Helper(int n) => 22 + n % 8;

    public static string Name(int seat)
    {
        var names = I18n.T("Ece|Mert|Defne|Selin|Kerem|Nil|Emre|Zeynep|Can|Elif|Deniz|Burak|Aslı|Ozan|Derya|Tolga|İpek|Barış|Ceren|Umut|Melis|Kaan|Ada|Efe|Duru|Arda|Lara|Ege|Mira|Rüzgar").Split('|');
        return names[seat % names.Length];
    }

    public static string Rank(string role, string? tier) => role switch
    {
        "lead" => I18n.T("Takım lideri"),
        "reviewer" => I18n.T("Denetçi"),
        "helper" => I18n.T("Yardımcı"),
        _ => tier switch { "light" => I18n.T("Uzman yardımcısı"), "strong" => I18n.T("Kıdemli uzman"), _ => I18n.T("Uzman") },
    };

    /// <summary>Lets the agents understand the user, who reads these names on the screen.</summary>
    public static string Note(IEnumerable<string> providers, Plan? plan = null) =>
        "In the 3D office, a playful view of the app, the user sees the team under these names: " + string.Join(", ", providers.Distinct().Select(p => $"{Name(Lead(p))} is the {p} lead, {Name(Reviewer(p))} is {p} as the reviewer"))
        + (plan is null ? "" : "; " + string.Join(", ", plan.Tasks.Take(16).Select(t => $"{Name(Worker(plan, t))} has task \"{Prompts.Number(plan, t)}\"")))
        + ". Use this only to understand whom the user means, and never write these names yourself.\n\n";
}
