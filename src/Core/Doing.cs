using Orchestrator.Core.Providers;

namespace Orchestrator.Core;

/// <summary>Says in the user's language what an agent does at this moment.</summary>
public static class Doing
{
    public static string Verb(string act) => act switch
    {
        "think" => I18n.T("Düşünüyor"),
        "web" => I18n.T("Webde arıyor"),
        "page" => I18n.T("Web sayfası okuyor"),
        "read" => I18n.T("Dosya okuyor"),
        "find" => I18n.T("Dosyalarda arıyor"),
        "run" => I18n.T("Komut çalıştırıyor"),
        "edit" => I18n.T("Dosya düzenliyor"),
        "image" => I18n.T("Resim üretiyor"),
        "skill" => I18n.T("Beceri kullanıyor"),
        "tool" => I18n.T("Araç kullanıyor"),
        "plan" => I18n.T("Adımlarını planlıyor"),
        "wait" => I18n.T("Çalışan komutu bekliyor"),
        "sleep" => I18n.T("Bekliyor"),
        "team" => I18n.T("Yardımcılarıyla çalışıyor"),
        "compact" => I18n.T("Uzun konuşmayı özetliyor"),
        "retry" => I18n.T("Bağlantıyı yeniden deniyor"),
        _ => "", // "say" and "step" are sentences already.
    };
    public static string Phrase(string act, string on) => (Verb(act), on) switch { ("", _) => on, (var v, "") => v, var (v, o) => $"{v}: {o}" };

    /// <summary>What an activity without a step of its own stands for.</summary>
    public static string Act(Activity a) => a.Act != "" ? a.Act : a.Kind switch { "text" => "say", "edit" => "edit", _ => "step" };
}

/// <summary>Follows the steps of one agent that are open at the same time, so that the end of one does not hide the others.</summary>
public class OpenSteps(Action<Activity>? report)
{
    readonly List<(string Id, string Act, string On)> _open = [];

    public void Start(string id, string act, string on) { lock (_open) _open.Add((id, act, on)); }

    /// <summary>Shows what still runs, or that the model is thinking again.</summary>
    public void End(string id)
    {
        (string Id, string Act, string On) now;
        lock (_open) { _open.RemoveAll(x => x.Id == id); now = _open.Count > 0 ? _open[^1] : ("", "think", ""); }
        report?.Invoke(new("now", "", Act: now.Act, On: now.On));
    }
}
