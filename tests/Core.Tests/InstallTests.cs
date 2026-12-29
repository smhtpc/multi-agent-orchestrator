using System.Net;
using System.Net.Sockets;
using System.Text;
using Orchestrator.Core;
using Orchestrator.Core.Providers;
using Xunit;

public sealed class InstallTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("mao-install-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Newest_desktop_copy_of_claude_is_found_in_both_folder_layouts()
    {
        string Put(string path, int age)
        {
            var f = Path.Combine(_dir, path, "claude.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(f)!);
            File.WriteAllText(f, "");
            File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddDays(-age));
            return f;
        }
        Assert.Null(ClaudeProvider.FromDesktopApp([_dir, Path.Combine(_dir, "missing")]));
        var plain = Put(@"a\2.1.9", 5);
        Assert.Equal(plain, ClaudeProvider.FromDesktopApp([Path.Combine(_dir, "a")]));
        var nested = Put(@"b\2.1.10\30b9c0b1", 1);
        Assert.Equal(nested, ClaudeProvider.FromDesktopApp([Path.Combine(_dir, "a"), Path.Combine(_dir, "b")]));
    }

    class Fake(string script, string exe) : DemoProvider("claude", "Fake", TimeSpan.Zero), IProvider
    {
        string? IProvider.InstallScript => script;
        string? IProvider.FindExecutable(Settings s) => File.Exists(exe) ? exe : null;
        Dictionary<string, string> IProvider.InstallEnv => new() { ["FAKE_EXE"] = exe };
    }

    /// <summary>Serves the script once and returns how the installation ended.</summary>
    async Task<Install> RunAsync(string script)
    {
        using var server = new TcpListener(IPAddress.Loopback, 0);
        server.Start();
        _ = Task.Run(async () =>
        {
            using var c = await server.AcceptTcpClientAsync();
            var s = c.GetStream();
            _ = await s.ReadAsync(new byte[4096]);
            await s.WriteAsync(Encoding.UTF8.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nContent-Length: {Encoding.UTF8.GetByteCount(script)}\r\nConnection: close\r\n\r\n{script}"));
        });
        var p = new Fake($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/install.ps1", Path.Combine(_dir, "tool.exe"));
        var ui = new Hub();
        var installer = new Installer(new AccountService(new Store(Path.Combine(_dir, "data")), ui, [p]), ui);
        await installer.RunAsync("claude");
        return installer.State("claude")!;
    }

    [Fact]
    public async Task Install_script_runs_and_the_program_is_then_found() =>
        Assert.Equal(new Install("claude", "done"), await RunAsync("Write-Host 'working'; Set-Content $env:FAKE_EXE 'x'"));

    [Fact]
    public async Task Failed_install_gives_the_scripts_own_message()
    {
        var r = await RunAsync("$ErrorActionPreference='Stop'; Write-Error 'No space left'; exit 1");
        Assert.Equal(("error", "No space left"), (r.State, r.Error));
        Assert.Equal("error", (await RunAsync("Write-Host 'did nothing'")).State);
    }
}

public sealed class AccountNameTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("mao-names-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void Old_default_names_change_and_chosen_names_stay()
    {
        var store = new Store(_dir);
        store.Save("accounts", new[] { "Claude Code 1", "Codex 2", "Codex iş", "Benim Claude Code 1" }.Select(l => new Account { Provider = "claude", Label = l }).ToList());
        Assert.Equal(["Claude 1", "ChatGPT 2", "Codex iş", "Benim Claude Code 1"], new AccountService(store, new Hub(), []).All.Select(a => a.Label));
    }
}

/// <summary>Adding an account that is already in the list.</summary>
public sealed class SameAccountTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("mao-same-").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>A provider whose logins are set by the test. Its login command ends at once.</summary>
    class Fake : DemoProvider, IProvider
    {
        public Fake() : base("claude", "Fake", TimeSpan.Zero) { }
        /// <summary>What the next login signs in to.</summary>
        public Identity Next = new(false);
        public Identity Pc = new(false);
        public readonly Dictionary<string, Identity> Logins = [];
        string? IProvider.FindExecutable(Settings s) => Path.Combine(Environment.SystemDirectory, "cmd.exe");
        IReadOnlyList<string> IProvider.LoginArgs => ["/c", "exit"];
        IReadOnlyList<string> IProvider.LogoutArgs => ["/c", "exit"];
        void IProvider.PrepareHome(string home) { Logins[home] = Next; File.WriteAllText(Path.Combine(home, "login"), ""); }
        Task<Identity> IProvider.IdentifyAsync(Account a, Settings s, CancellationToken ct) => Task.FromResult(a.Home is null ? Pc : Logins.GetValueOrDefault(a.Home) ?? new(false));
    }

    readonly Fake _p = new();
    AccountService Service() => new(new Store(_dir), new Hub(), [_p]);
    static Identity Ana(string workspace) => new(true, "ana@x.com", "plus", workspace);
    async Task<Account> SignIn(AccountService s, Identity who) { _p.Next = who; var a = s.Add("claude", null, false); await s.LoginAsync(a.Id); return a; }
    int Homes => Directory.GetDirectories(Path.Combine(_dir, "accounts")).Length;

    [Fact]
    public async Task Signing_in_to_a_known_account_adds_nothing()
    {
        var s = Service();
        var first = await SignIn(s, Ana("w1"));
        await SignIn(s, Ana("w1") with { Email = "Ana@X.com" });
        Assert.Equal([first], s.All);
        Assert.True(first.Active && first.Status == "ready" && Directory.Exists(first.Home));
        Assert.Equal(1, Homes);
    }

    [Fact]
    public async Task Another_workspace_or_person_is_another_account()
    {
        var s = Service();
        await SignIn(s, Ana("w1")); await SignIn(s, Ana("w2")); await SignIn(s, Ana("w1") with { Email = "can@x.com" });
        Assert.Equal(3, s.All.Count);
        Assert.All(s.All, a => Assert.Null(a.Error));
        Assert.Single(s.All, a => a.Active);
        // Without a workspace id nothing is thrown away; the user is told instead.
        var unsure = await SignIn(s, new(true, "ana@x.com"));
        Assert.Equal(4, s.All.Count);
        Assert.NotNull(unsure.Error);
    }

    [Fact]
    public async Task An_expired_entry_gets_the_new_login()
    {
        var s = Service();
        var first = await SignIn(s, Ana("w1"));
        s.Rename(first.Id, "Benim");
        var old = first.Home!;
        _p.Logins[old] = new(false);
        await s.RefreshAsync(first.Id);
        Assert.Equal("signed_out", first.Status);
        await SignIn(s, Ana("w1"));
        Assert.Equal([first], s.All);
        Assert.Equal(("ready", "Benim", true), (first.Status, first.Label, first.Active));
        Assert.False(Directory.Exists(old)); Assert.True(Directory.Exists(first.Home));
        // The folder now has another name than the entry, and still goes away with it.
        await s.RemoveAsync(first.Id);
        Assert.Equal(0, Homes);
    }

    [Fact]
    public async Task The_session_of_the_pc_is_not_offered_or_added_twice()
    {
        var s = Service();
        _p.Pc = Ana("w1");
        Assert.NotNull(await s.OfferSessionAsync("claude"));
        var first = await SignIn(s, Ana("w1"));
        Assert.Null(await s.OfferSessionAsync("claude"));
        Assert.Equal((first, true), await s.AddExistingAsync("claude", null));
        Assert.Single(s.All); Assert.NotNull(first.Home);
        _p.Pc = Ana("w2");
        Assert.False((await s.AddExistingAsync("claude", null)).Known);
        // And the other way round: the browser sign-in finds the entry of the session.
        await s.RefreshAllAsync();
        await SignIn(s, Ana("w2"));
        Assert.Equal(2, s.All.Count); Assert.Equal(1, Homes);
    }

    [Fact]
    public async Task Copies_from_an_older_version_are_merged()
    {
        // The older version stored no key and could hold the same account twice.
        var list = new List<Account>();
        foreach (var (label, workspace) in new[] { ("A", "w1"), ("B", "w1"), ("C", "w2") })
        {
            var home = Path.Combine(_dir, "accounts", label);
            Directory.CreateDirectory(home);
            _p.Logins[home] = Ana(workspace);
            list.Add(new Account { Provider = "claude", Label = label, Home = home, Email = "ana@x.com", Status = "ready", Active = label == "B" });
        }
        new Store(_dir).Save("accounts", list);
        var s = Service();
        await s.RefreshAllAsync(); await s.RefreshAllAsync();
        Assert.Equal(3, s.All.Count);
        await s.MergeAsync(s.All[0].Id);
        Assert.Equal(["B", "C"], s.All.Select(a => a.Label));
        Assert.True(s.All[0].Active);
        Assert.Equal(["B", "C"], Directory.GetDirectories(Path.Combine(_dir, "accounts")).Select(Path.GetFileName));
        await s.MergeAsync(s.All[1].Id); // Nothing to merge.
        Assert.Equal(2, s.All.Count);
    }
}
