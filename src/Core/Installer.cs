using System.Runtime.InteropServices;
using Orchestrator.Core.Providers;

namespace Orchestrator.Core;

/// <param name="State">running, done, error or cancelled.</param>
/// <param name="Megabytes">Roughly what the installer has written so far. The scripts themselves report no progress.</param>
public record Install(string Provider, string State, long Megabytes = 0, string? Error = null);

/// <summary>Installs a missing CLI with its provider's own install script, without a window.</summary>
public class Installer(AccountService accounts, Hub ui)
{
    static readonly TimeSpan Limit = TimeSpan.FromHours(1);
    readonly object _gate = new();
    readonly Dictionary<string, CancellationTokenSource> _running = [];
    readonly Dictionary<string, Install> _state = [];

    public bool AnyRunning { get { lock (_gate) return _running.Count > 0; } }
    public Install? State(string provider) { lock (_gate) return _state.GetValueOrDefault(provider); }

    void Set(Install i) { lock (_gate) _state[i.Provider] = i; ui.Publish(new { type = "install", install = i }); }

    public void Cancel(string provider) { lock (_gate) _running.GetValueOrDefault(provider)?.Cancel(); }

    /// <summary>Does nothing when the installation is already running.</summary>
    public async Task RunAsync(string provider)
    {
        if (!accounts.Providers.TryGetValue(provider, out var p) || p.InstallScript is null) throw new UserError(I18n.T("Bilinmeyen sağlayıcı."));
        using var stop = new CancellationTokenSource();
        lock (_gate) if (!_running.TryAdd(provider, stop)) return;
        Install end;
        try
        {
            Set(new(provider, "running"));
            end = await InstallAsync(p, stop.Token);
        }
        catch (OperationCanceledException) { end = new(provider, "cancelled"); }
        catch (Exception e) { end = new(provider, "error", 0, ActivityFeed.Trim(e.Message, 300)); }
        finally { lock (_gate) _running.Remove(provider); }
        Set(end);
    }

    /// <summary>Lets each CLI update itself, so that new models arrive without a new version of this app. Failures are left to the next day.</summary>
    public async Task UpdateAsync(CancellationToken ct = default)
    {
        if (Environment.GetEnvironmentVariable("DISABLE_AUTOUPDATER") is { Length: > 0 }) return;
        foreach (var p in accounts.Providers.Values)
            try
            {
                if (p.UpdateArgs(accounts.Settings) is { } args) await Processes.CaptureAsync(Processes.Info(p.Require(accounts.Settings), args, Path.GetTempPath()), null, TimeSpan.FromMinutes(20), ct);
            }
            catch (Exception e) when (e is IOException or TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    async Task<Install> InstallAsync(IProvider p, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(Limit);
        var psi = Processes.Info(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", Command(p.InstallScript!)], Path.GetTempPath(), p.InstallEnv);
        // Inherited from PowerShell 7, this would hide Windows PowerShell's own modules, which the scripts need.
        psi.Environment.Remove("PSModulePath");
        string last = "";
        using var tick = new CancellationTokenSource();
        try
        {
            var (code, error) = await Processes.RunAsync(psi, null, l => { if (l.Trim() != "") last = l.Trim(); }, limit.Token,
                started: proc => _ = WatchAsync(p.Id, proc.Handle, tick.Token));
            if (code != 0)
                return new(p.Id, "error", 0, ActivityFeed.Trim(error.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l != "") ?? (last != "" ? last : I18n.T("Kurulum tamamlanmadı.")), 300));
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return new(p.Id, "error", 0, I18n.T("Kurulum bir saat içinde bitmedi.")); }
        finally { tick.Cancel(); }

        // A program chosen by hand that no longer exists would keep hiding the new one.
        if (accounts.Settings.CliPath.TryGetValue(p.Id, out var own) && !File.Exists(own))
        {
            accounts.Settings.CliPath.Remove(p.Id);
            accounts.SaveSettings(accounts.Settings);
        }
        return p.FindExecutable(accounts.Settings) is null ? new(p.Id, "error", 0, I18n.T("Kurulum bitti, ancak program bulunamadı.")) : new(p.Id, "done");
    }

    /// <summary>The provider's documented "irm ... | iex", with a plain error line instead of PowerShell's formatted one.</summary>
    public static string Command(string url) =>
        "$ProgressPreference='SilentlyContinue'; [Console]::OutputEncoding=[Text.Encoding]::UTF8; " +
        $"try {{ irm '{url}' | iex }} catch {{ [Console]::Error.WriteLine($_.Exception.Message); exit 1 }}";

    async Task WatchAsync(string provider, IntPtr process, CancellationToken ct)
    {
        try
        {
            for (long shown = 0; ; await Task.Delay(1000, ct))
                if (GetProcessIoCounters(process, out var io) && (long)(io.WriteBytes >> 20) is var mb && mb != shown && !ct.IsCancellationRequested)
                    Set(new(provider, "running", shown = mb));
        }
        catch (OperationCanceledException) { }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct IoCounters { public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes; }
    [DllImport("kernel32.dll")] static extern bool GetProcessIoCounters(IntPtr process, out IoCounters counters);
}
