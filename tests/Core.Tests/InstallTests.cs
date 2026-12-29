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
