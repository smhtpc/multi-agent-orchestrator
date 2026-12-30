using Orchestrator.Core;
using Xunit;

public class SearchTests
{
    static Conversation Chat(string title, int day, params string[] texts)
    {
        var c = new Conversation { Title = title, ProjectId = "p", UpdatedAt = new(2026, 12, day, 0, 0, 0, TimeSpan.Zero) };
        c.Messages.AddRange(texts.Select(t => new ChatMessage { Author = "user", Text = t }));
        return c;
    }

    [Theory]
    [InlineData("IĞDIR İstanbul Çağrı", "igdir istanbul cagri")]
    [InlineData("Crème 日本 😀", "creme 日本 😀")]
    public void Folding_keeps_every_place(string text, string folded)
    {
        Assert.Equal(folded, Search.Fold(text));
        Assert.Equal(text.Length, Search.Fold(text).Length);
    }

    [Fact]
    public void Finds_projects_titles_and_texts_newest_first()
    {
        Conversation[] all = [Chat("Eski iş", 1, "Kedi eğitimi başladı"), Chat("Kedi yürüyüşü", 3, "Başka bir şey"), Chat("Yeni iş", 5, "Kedinin EĞİTİMİ bitti mi?")];
        var r = Search.Find("kedi", [new Project { Name = "Kedi", Path = "x" }, new Project { Name = "Köpek", Path = "y" }], all);
        Assert.Equal(["Kedi"], r.Projects.Select(p => p.Name));
        Assert.Equal(["Kedi yürüyüşü"], r.Chats.Select(c => c.Title));
        Assert.Equal(["Yeni iş", "Eski iş"], r.Messages.Select(m => m.Title));
        Assert.Equal(["Yeni iş", "Eski iş"], Search.Find("egitimi KEDİ", [], all).Messages.Select(m => m.Title));
        Assert.Empty(Search.Find("\"eğitimi kedi\"", [], all).Messages);
        Assert.Empty(Search.Find("  ", [], all).Messages);
    }

    [Fact]
    public void Shows_the_text_around_the_find_and_looks_into_plans()
    {
        var c = Chat("a", 1, string.Concat(Enumerable.Repeat("önceki sözler ", 30)) + "**aranan**\n\n  söz " + string.Concat(Enumerable.Repeat("sonra ", 60)));
        c.Messages.Add(new ChatMessage { Plan = new Plan { Title = "Plan", Tasks = [new PlanTask { Title = "Gizli görev" }] } });
        c.Messages.Add(new ChatMessage { Kind = "notice", Text = "aranan" });
        var hit = Assert.Single(Search.Find("aranan", [], [c]).Messages);
        Assert.StartsWith("…", hit.Snippet); Assert.EndsWith("…", hit.Snippet);
        Assert.Contains("sözler aranan söz sonra", hit.Snippet);
        Assert.Single(Search.Find("gizli", [], [c]).Messages);
    }
}

public class QuotaTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("mao-quota").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void A_limit_that_got_another_id_is_not_shown_twice()
    {
        QuotaWindow W(string id, double used) => new(id, id, used, null);
        var store = new Store(_dir);
        store.Save("accounts", new List<Account> { new() { Provider = "codex", Quota = new Quota { Windows = [W("five_hour", 61), W("seven_day", 10), W("primary", 42), W("secondary", 7)] } } });
        var accounts = new AccountService(store, new Hub(), []);
        Assert.Equal(["five_hour", "seven_day"], accounts.All[0].Quota!.Windows.Select(w => w.Id));

        accounts.All[0].Quota = new Quota { Windows = [W("primary", 42), W("secondary", 7), W("other", 1)] };
        accounts.UpdateQuota(accounts.All[0], new Quota { Windows = [W("five_hour", 61)] });
        Assert.Equal(["five_hour", "other"], accounts.All[0].Quota!.Windows.Select(w => w.Id));
    }
}
