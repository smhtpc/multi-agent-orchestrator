using System.Text.RegularExpressions;
using System.Text.Json;

namespace Orchestrator.Core.Providers;

/// <summary>Scripted agent for --demo and the tests. Uses no quota; its tasks write small files so that the whole flow is real.</summary>
public class DemoProvider(string id, string name, TimeSpan pace) : IProvider
{
    public string Id => id;
    public string Name => name;
    public bool MultipleAccounts => true;
    public string? InstallScript => null;
    public IReadOnlyList<string> LoginArgs => [];
    public IReadOnlyList<string> LogoutArgs => [];
    public string? FindExecutable(Settings s) => "demo";
    public Dictionary<string, string> Env(Account a) => [];
    public Task<Identity> IdentifyAsync(Account a, Settings s, CancellationToken ct) => Task.FromResult(new Identity(true, a.Label.ToLowerInvariant().Replace(' ', '.') + "@demo", "demo"));
    double _used = id == "claude" ? 38 : 21;
    public Task<Quota?> ReadQuotaAsync(Account a, Settings s, CancellationToken ct) => Task.FromResult<Quota?>(Snapshot());
    Quota Snapshot() => new()
    {
        Windows = [new("five_hour", I18n.T("5 saatlik"), _used, DateTimeOffset.UtcNow.AddHours(2.5)), new("seven_day", I18n.T("Haftalık"), _used / 2, DateTimeOffset.UtcNow.AddDays(3))],
    };

    /// <summary>Test hook: replaces the reply for a request when it returns something.</summary>
    public Func<AgentRequest, AgentResult?>? Override;
    /// <summary>Runs inside each task, so a demo or a test can use the tools of the agent.</summary>
    public Func<AgentRequest, Task>? OnWork;
    public Action<AgentRequest>? OnCall;
    public List<AgentRequest> Requests { get; } = [];
    public List<string> Steered { get; } = [];
    static volatile bool _ask;
    /// <summary>The current request mentions a permission.</summary>
    public static bool Permission { get; private set; }
    /// <summary>The current request mentions a password.</summary>
    public static bool Secret { get; private set; }
    static readonly List<string> Efforts = ["low", "medium", "high"];
    public Task<ModelCatalog> ModelsAsync(Account a, Settings s, CancellationToken ct) => Task.FromResult(new ModelCatalog(
        [new(id + "-small", id == "claude" ? "Haiku 4.5" : "GPT-5.4 mini", "", Efforts), new(id + "-medium", id == "claude" ? "Sonnet 4.6" : "GPT-5.4", "", Efforts), new(id + "-large", id == "claude" ? "Opus 4.6" : "GPT-5.5", "", Efforts)],
        new() { ["light"] = id + "-small", ["standard"] = id + "-medium", ["strong"] = id + "-large" }));

    public async Task<AgentResult> RunAsync(AgentRequest r, CancellationToken ct)
    {
        lock (Requests) Requests.Add(r);
        OnCall?.Invoke(r);
        r.OnActivity?.Invoke(new("model", r.Model ?? id + "-medium"));
        r.Steering?.Open(m => { lock (Steered) Steered.Add(m); return Task.FromResult(true); });
        var first = r.Prompt.Contains("<user_request>"); // Not a later turn about the same message.
        if (r.Schema == Prompts.ProposalSchema && first)
            (_ask, Secret, Permission) = (r.Prompt.Contains("soru sor", StringComparison.OrdinalIgnoreCase), r.Prompt.Contains("parola iste", StringComparison.OrdinalIgnoreCase), r.Prompt.Contains("izin iste", StringComparison.OrdinalIgnoreCase));
        var work = r.Schema == Prompts.WorkSchema;
        if (work) r.OnActivity?.Invoke(new("steps", "") { Steps = [new(I18n.T("Proje dosyalarını okuyor"), "done"), new(I18n.T("Örnek kayıtları incele"), "doing"), new("npm test", "todo")] });
        foreach (var (kind, act, on) in work
            ? new[] { ("tool", "read", "README.md"), ("text", "say", I18n.T("Proje dosyalarını okuyor")), ("tool", "run", "npm test") }
            : id == "claude" ? [("tool", "find", "src/**"), ("text", "say", I18n.T("Seçenekleri tartıyor")), ("now", "think", "")] : [("tool", "web", "offline first storage"), ("tool", "page", "https://sqlite.org/whentouse.html"), ("now", "think", "")])
        {
            r.OnActivity?.Invoke(new(kind, on, Act: act, On: on));
            await Task.Delay(pace, ct);
        }
        if (work && r.Helpers && id == "claude")
        {
            r.OnActivity?.Invoke(new("helper", I18n.T("Örnek kayıtları incele"), On: I18n.T("Örnek kayıtları incele"), Helper: "demo"));
            r.OnActivity?.Invoke(new("model", id + "-small", Helper: "demo"));
            r.OnActivity?.Invoke(new("tool", "Read: data.json", Act: "read", On: "data.json", Helper: "demo"));
            r.OnActivity?.Invoke(new("now", "", Act: "team", On: I18n.T("Örnek kayıtları incele")));
            await Task.Delay(pace * 7, ct);
            r.OnActivity?.Invoke(new("helper-end", "", Helper: "demo"));
        }
        if (Override?.Invoke(r) is { } o) return o;
        _used = Math.Min(97, _used + 2);
        r.OnQuota?.Invoke(Snapshot());
        object data;
        if (r.Schema == Prompts.AnswerSchema || r.Schema == Prompts.DirectSchema) data = new { answer = I18n.T("Demo yanıtı: gerçek bir model çağrılmadı.") };
        else if (r.Schema == Prompts.CommitSchema) data = new { message = I18n.T("Demo commit mesajı") + "\n\n" + I18n.T("Demo yanıtı: gerçek bir model çağrılmadı.") };
        else if (r.Schema == Prompts.ProposalSchema && _ask && first) data = new { kind = "question", answer = "", questions = new[]
        {
            new { question = I18n.T("Veriler dosyada mı, veritabanında mı tutulsun?"), multiple = false, options = new[] { new { label = I18n.T("Dosyada"), description = I18n.T("Kurulum gerekmez, tek kullanıcı için yeterli.") }, new { label = I18n.T("Veritabanında"), description = I18n.T("Çok kayıtta ve birden fazla kullanıcıda daha hızlı.") } } },
            new { question = I18n.T("Hangi dışa aktarma biçimleri olsun?"), multiple = true, options = new[] { new { label = "PDF", description = "" }, new { label = "Excel", description = "" }, new { label = "CSV", description = "" } } },
        }, summary = "", approach = "", risks = Array.Empty<string>() };
        else if (r.Schema == Prompts.ProposalSchema)
            data = new
            {
                small = Regex.IsMatch(r.Prompt, "<user_request>[^<]*k\u00fc\u00e7\u00fck i\u015f"), kind = "work", answer = "", summary = id == "claude" ? I18n.T("Katmanlı yapı, ince arayüz") : I18n.T("Tek modül, az bağımlılık"),
                approach = id == "claude" ? I18n.T("Veri, iş kuralları ve arayüz ayrı dosyalarda olsun.") : I18n.T("Önce çalışan en küçük sürüm, sonra bölme."), risks = new[] { I18n.T("Kapsamın büyümesi") },
            };
        else if (r.Schema == Prompts.CritiqueSchema)
            data = new { agree = r.ResumeId?.EndsWith('2') == true, critique = I18n.T("Dosya ayrımı doğru, ancak ilk sürümde üç dosya yeterli."), revisedApproach = I18n.T("Üç dosya: veri, mantık, arayüz.") };
        else if (r.Schema == Prompts.SplitSchema) data = new { possible = false };
        else if (r.Schema == Prompts.PlanReviewSchema) data = new { approve = true, objections = "" };
        else if (r.Schema == Prompts.WorkSchema && _ask && r.ResumeId is null && r.Prompt.Contains("(t1)")) data = new { status = "needs_input", summary = "", notes = "", question = I18n.T("Kayıtlar silinince geri alınabilsin mi?") };
        else if (r.Schema == Prompts.WorkSchema)
        {
            if (OnWork != null) await OnWork(r);
            var file = Path.Combine(r.Cwd, "demo", Guid.NewGuid().ToString("N")[..6] + ".txt");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            await File.WriteAllTextAsync(file, "demo\n", ct);
            r.OnActivity?.Invoke(new("edit", I18n.T("Yazdı:") + " " + Path.GetFileName(file), Act: "edit", On: Path.GetFileName(file)));
            r.OnActivity?.Invoke(new("output", I18n.T("1 test geçti")));
            await Task.Delay(pace * 4, ct);
            data = new { status = "done", summary = I18n.T("Görev tamamlandı ve denetlendi."), notes = "" };
        }
        else if (r.Schema == Prompts.ReviewSchema) data = new { ok = true, summary = I18n.T("Parçalar birlikte çalışıyor."), issues = Array.Empty<object>() };
        else if (r.Schema.Contains("\"forward\""))
            data = new { reply = I18n.T("Mesajınızı çalışan göreve ilettim."), forward = new[] { new { taskId = "t2", message = I18n.T("Kullanıcının isteğini uygula.") } }, newTasks = Array.Empty<object>(), cancel = Array.Empty<string>(), answers = Array.Empty<object>() };
        else
            data = new
            {
                title = I18n.T("Demo planı"), summary = I18n.T("Üç parçalı küçük uygulama."), decision = I18n.T("Üç dosyalı yapı seçildi: hem sade hem paralel çalışmaya uygun."),
                tasks = new object[]
                {
                    new { id = "t1", title = I18n.T("Veri katmanı"), instructions = I18n.T("Kayıt okuma ve yazma."), files = new[] { "demo/data/**" }, dependsOn = Array.Empty<string>(), size = "S", tier = "light", effort = "low", why = I18n.T("Küçük ve tanımı net."), preferredProvider = "any" },
                    new { id = "t2", title = I18n.T("Arayüz"), instructions = I18n.T("Liste ve form."), files = new[] { "demo/ui/**" }, dependsOn = Array.Empty<string>(), size = "M", tier = "standard", effort = "medium", why = I18n.T("Olağan arayüz işi."), preferredProvider = "claude", pinned = false },
                    new { id = "t3", title = I18n.T("Birleştirme ve testler"), instructions = I18n.T("Parçaları bağla."), files = new[] { "demo/app/**" }, dependsOn = new[] { "t1", "t2" }, size = "M", tier = "strong", effort = "high", why = I18n.T("Parçaların uyumu bu adımda belli oluyor."), preferredProvider = "any" },
                },
                verification = new[] { I18n.T("Testleri çalıştır") },
            };
        var turn = r.ResumeId is { } s && int.TryParse(s.Split('-')[^1], out var n) ? n + 1 : 1;
        return new(Failure.None, "", JsonSerializer.SerializeToElement(data, Json.Options), $"demo-{turn}") { Usage = new(12000, 8000, 900) };
    }
}
