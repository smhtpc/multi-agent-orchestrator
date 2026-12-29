using System.Text;
using System.Text.RegularExpressions;

namespace Orchestrator.Core;

/// <summary>Plain JSON files under one data folder, each replaced atomically.</summary>
public partial class Store
{
    readonly object _gate = new(), _logGate = new();
    public string Root { get; }
    public string AccountsDir => Path.Combine(Root, "accounts");
    public Attachments Attachments { get; }
    string LogsDir => Path.Combine(Root, "logs");
    string ConversationsDir => Path.Combine(Root, "conversations");

    public Store(string root)
    {
        Root = root;
        Attachments = new(Path.Combine(root, "attachments"));
        Directory.CreateDirectory(AccountsDir);
        Directory.CreateDirectory(ConversationsDir);
        Directory.CreateDirectory(LogsDir);
    }

    public T Load<T>(string name) where T : new() => ReadFile<T>(Path.Combine(Root, name + ".json")) ?? new T();
    public void Save(string name, object value) => WriteFile(Path.Combine(Root, name + ".json"), value);

    public IEnumerable<Conversation> LoadConversations()
    {
        foreach (var f in Directory.EnumerateFiles(ConversationsDir, "*.json"))
            if (ReadFile<Conversation>(f) is { } c) yield return c;
    }
    public void Save(Conversation c) { lock (c.Gate) WriteFile(ConversationPath(c.Id), c); }
    public void DeleteConversation(Conversation c)
    {
        File.Delete(ConversationPath(c.Id));
        foreach (var m in c.Messages.Where(m => m.ReplyTo != null && m.AgentId != null)) File.Delete(LogPath(m.AgentId!));
        try { Directory.Delete(Attachments.Folder(c.Id), true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // A file that is open stays behind.
        foreach (var run in c.Runs.Where(r => IdPattern().IsMatch(r)))
            foreach (var f in Directory.EnumerateFiles(LogsDir, run + "-*.jsonl").ToList()) File.Delete(f);
    }

    /// <summary>Appends to an agent's log. Agent ids are "run-name" with letters, digits, "-" and "_".</summary>
    public void Log(string agentId, LogEntry entry)
    {
        var line = Json.Write(entry) + "\n";
        lock (_logGate) File.AppendAllText(LogPath(agentId), line, new UTF8Encoding(false));
    }
    public List<LogEntry> ReadLog(string agentId)
    {
        var path = LogPath(agentId);
        lock (_logGate) return File.Exists(path) ? File.ReadLines(path).Where(l => l.Length > 0).Select(l => Json.Read<LogEntry>(l)!).ToList() : [];
    }
    // Older conversations recorded the actual model only in the agent log.
    // A resumed agent may have changed models between messages.
    public void RestoreModels(Conversation conversation)
    {
        lock (conversation.Gate)
        {
            var missing = conversation.Messages.Where(m => m.Author == "agent" && m.Model == null &&
                m.AgentId is { } id && AgentPattern().IsMatch(id)).GroupBy(m => m.AgentId!);
            foreach (var group in missing)
            {
                try
                {
                    var models = ReadLog(group.Key).Where(e => e.Kind == "model").ToList();
                    foreach (var message in group)
                        message.Model = models.FindLast(e => e.At <= message.At)?.Text;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    System.Diagnostics.Trace.TraceWarning("Agent log unavailable: {0}", e.Message);
                }
            }
        }
    }

    string LogPath(string id) => AgentPattern().IsMatch(id) ? Path.Combine(LogsDir, id + ".jsonl") : throw new UserError(I18n.T("Geçersiz ajan kimliği."));

    string ConversationPath(string id) =>
        IdPattern().IsMatch(id) ? Path.Combine(ConversationsDir, id + ".json") : throw new ArgumentException(I18n.T("Geçersiz kimlik"));

    static T? ReadFile<T>(string path)
    {
        if (!File.Exists(path)) return default;
        try { return Json.Read<T>(File.ReadAllText(path)); }
        catch (System.Text.Json.JsonException)
        {
            // Keep the damaged file for recovery instead of overwriting it on the next save.
            File.Move(path, path + ".bozuk-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true);
            return default;
        }
    }

    void WriteFile(string path, object value)
    {
        lock (_gate)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, Json.Write(value), new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
    }

    [GeneratedRegex("^[a-f0-9]{12}-[A-Za-z0-9_-]{1,60}$")] private static partial Regex AgentPattern();
    [GeneratedRegex("^[a-f0-9]{12}$")] private static partial Regex IdPattern();
}
