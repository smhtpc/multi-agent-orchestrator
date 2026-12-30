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
    string SessionsDir => Path.Combine(Root, "sessions");
    string TranscriptsDir => Path.Combine(Root, "transcripts");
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
        foreach (var f in new[] { SessionsPath(c.Id), TranscriptPath(c.Id) }) if (File.Exists(f)) File.Delete(f);
        foreach (var m in c.Messages.Where(m => m.ReplyTo != null && m.AgentId != null)) File.Delete(LogPath(m.AgentId!));
        try { Directory.Delete(Attachments.Folder(c.Id), true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // A file that is open stays behind.
        foreach (var run in c.Runs.Where(r => IdPattern().IsMatch(r)))
            foreach (var f in Directory.EnumerateFiles(LogsDir, run + "-*.jsonl").ToList()) File.Delete(f);
    }

    string SessionsPath(string id) => IdPattern().IsMatch(id) ? Path.Combine(SessionsDir, id + ".json") : throw new ArgumentException(I18n.T("Geçersiz kimlik"));
    string TranscriptPath(string id) => IdPattern().IsMatch(id) ? Path.Combine(TranscriptsDir, id + ".md") : throw new ArgumentException(I18n.T("Geçersiz kimlik"));
    /// <summary>The leads' sessions of a chat by provider. They exist on this PC only, so they are not part of the chat, which may move to another one.</summary>
    public Dictionary<string, LeadSession> Sessions(string conversationId) => ReadFile<Dictionary<string, LeadSession>>(SessionsPath(conversationId)) ?? [];
    public void SaveSession(string conversationId, string provider, LeadSession session)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(SessionsDir);
            var all = Sessions(conversationId);
            all[provider] = session;
            WriteFile(SessionsPath(conversationId), all);
        }
    }

    string Files(Conversation c, ChatMessage m) => Attachments.Note(c.Id, m.Files);
    /// <summary>What an agent is told about a chat. The complete text is written to a file that it may search.</summary>
    /// <param name="until">The number of messages that belong to the past.</param>
    public string History(Conversation c, int until, DateTimeOffset? after = null, string? own = null)
    {
        var path = Transcript(c);
        lock (c.Gate) return Past.Text([.. c.Messages.Take(until)], path, m => Files(c, m), after, own);
    }
    public string Transcript(Conversation c)
    {
        Directory.CreateDirectory(TranscriptsDir);
        string text;
        lock (c.Gate) text = Past.Transcript(c.Messages, m => Files(c, m));
        var path = TranscriptPath(c.Id);
        try { lock (_gate) File.WriteAllText(path, text, new UTF8Encoding(false)); } catch (IOException) { } // An agent is reading the last one.
        return path;
    }

    /// <summary>Counts the tokens of a chat that an earlier version wrote. They are in the logs of its agents.</summary>
    public void CountUsage(Conversation c)
    {
        lock (c.Gate)
        {
            if (c.Usage != null) return;
            var sum = new Dictionary<string, TokenUsage>();
            void Add(string provider, TokenUsage u) => sum[provider] = sum.GetValueOrDefault(provider) + u;
            var asked = c.Messages.Where(m => m.ReplyTo != null && m.AgentId is { } id && AgentPattern().IsMatch(id)).Select(m => LogPath(m.AgentId!));
            foreach (var f in c.Runs.Where(r => IdPattern().IsMatch(r)).SelectMany(r => Directory.EnumerateFiles(LogsDir, r + "-*.jsonl")).Concat(asked).Distinct().Where(File.Exists))
                try
                {
                    var provider = "";
                    foreach (var e in ReadLog(Path.GetFileNameWithoutExtension(f)))
                        if (e.Kind == "model") provider = e.Text.StartsWith("claude", StringComparison.OrdinalIgnoreCase) ? "claude" : "codex";
                        else if (e.Kind == "usage" && provider != "" && Json.Read<TokenUsage>(e.Text) is { } u) Add(provider, u);
                }
                catch (Exception e) when (e is IOException or System.Text.Json.JsonException) { }
            // The logs stay on the PC that wrote them.
            if (sum.Count == 0) foreach (var (p, u) in c.Messages.Where(m => m.Usage != null).SelectMany(m => m.Usage!)) Add(p, u);
            c.Usage = sum;
        }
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
