using System.Globalization;
using System.Text;

namespace Orchestrator.Core;

/// <summary>Finds chats and projects by their names and by what was written in them.</summary>
public static class Search
{
    /// <param name="Snippet">The part of the message around what was found, on one line.</param>
    public record Hit(string ConversationId, string ProjectId, string Title, string MessageId, string Author, string? Provider, string? Name, DateTimeOffset At, string Snippet);
    public record Chat(string Id, string ProjectId, string Title, DateTimeOffset UpdatedAt);
    public record Results(List<Project> Projects, List<Chat> Chats, List<Hit> Messages);

    const int MostChats = 20, MostMessages = 40, MostPerChat = 3;

    /// <summary>The words that are looked for. Each has to be there, in any order; words in quotation marks belong together.</summary>
    public static string[] Terms(string query) =>
        [.. query.Split('"').SelectMany((part, i) => i % 2 == 1 ? [part.Trim()] : part.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Where(t => t != "").Select(Fold).Distinct().Take(12)];

    /// <summary>Makes upper and lower case, accents and the Turkish i and ı alike. Every character stays one character, so places in the text stay the same.</summary>
    public static string Fold(string text) => string.Create(text.Length, text, (to, from) => { for (var i = 0; i < from.Length; i++) to[i] = Fold(from[i]); });

    static char Fold(char c)
    {
        if (c < 128) return c is >= 'A' and <= 'Z' ? (char)(c | 32) : c;
        if (c is 'ı' or 'İ') return 'i';
        if (char.IsSurrogate(c)) return c;
        var plain = c.ToString().Normalize(NormalizationForm.FormD)[0];
        return char.ToLowerInvariant(char.GetUnicodeCategory(plain) == UnicodeCategory.NonSpacingMark ? c : plain);
    }

    static bool Has(string folded, string[] terms) => terms.All(t => folded.Contains(t, StringComparison.Ordinal));

    public static Results Find(string query, IEnumerable<Project> projects, IEnumerable<Conversation> conversations)
    {
        var terms = Terms(query);
        if (terms.Length == 0) return new([], [], []);
        var chats = new List<Chat>();
        var hits = new List<Hit>();
        foreach (var c in conversations.OrderByDescending(c => c.UpdatedAt))
        {
            if (chats.Count < MostChats && Has(Fold(c.Title), terms)) chats.Add(new(c.Id, c.ProjectId, c.Title, c.UpdatedAt));
            if (hits.Count >= MostMessages) continue;
            List<ChatMessage> messages;
            lock (c.Gate) messages = [.. c.Messages];
            var here = 0;
            for (var i = messages.Count - 1; i >= 0 && here < MostPerChat && hits.Count < MostMessages; i--)
            {
                var m = messages[i];
                if (m.Kind is "changes" or "notice") continue;
                var text = Text(m);
                var folded = Fold(text);
                if (!Has(folded, terms)) continue;
                here++;
                hits.Add(new(c.Id, c.ProjectId, c.Title, m.Id, m.Author, m.Provider, m.Name, m.At, Around(text, folded, terms)));
            }
        }
        return new([.. projects.Where(p => Has(Fold(p.Name), terms)).Take(8)], chats, hits);
    }

    static string Text(ChatMessage m) => m.Plan is { } p ? string.Join('\n', p.Tasks.SelectMany(t => new[] { t.Title, t.Result ?? t.Instructions }).Prepend(p.Summary).Prepend(p.Title)) : m.Text;

    static string Around(string text, string folded, string[] terms)
    {
        var at = terms.Min(t => folded.IndexOf(t, StringComparison.Ordinal));
        var from = Math.Max(0, at - 40);
        // Begin with a whole word.
        if (from > 0) while (from < at && !char.IsWhiteSpace(text[from - 1])) from++;
        var to = Math.Min(text.Length, from + 180);
        if (to < text.Length && char.IsLowSurrogate(text[to])) to--;
        var b = new StringBuilder(from > 0 ? "…" : "");
        foreach (var c in text.AsSpan(from, to - from))
        {
            if (c is '*' or '`') continue;
            if (!char.IsWhiteSpace(c)) b.Append(c);
            else if (b.Length > 0 && b[^1] != ' ') b.Append(' ');
        }
        return b.ToString().TrimEnd() + (to < text.Length ? "…" : "");
    }
}
