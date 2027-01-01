using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Orchestrator.Core;

namespace Orchestrator.App;

/// <summary>The app's window. It is a program of its own, made with Electron (see electron/main.js), which this one starts, talks to over a pipe and takes along when it ends.
/// Create and use it on the thread that shows the tray icon; its events come there too.</summary>
sealed class AppWindow
{
    record Look(int X, int Y, int Width, int Height, bool Maximized, bool Dark, string Color);

    const string Title = "Multi-Agent Orchestrator";
    readonly Process _process;
    readonly NamedPipeServerStream _pipe;
    readonly SynchronizationContext _thread = SynchronizationContext.Current!;
    readonly SemaphoreSlim _writing = new(1);
    readonly ConcurrentDictionary<int, TaskCompletionSource<string?>> _picks = new();
    readonly Func<string> _url;
    readonly Action<string> _openOutside;
    readonly DateTime _started = DateTime.UtcNow;
    IntPtr _window;
    int _pickId;
    bool _asked;
    string? _problem;

    /// <summary>What the agents' browser tabs in the window answer.</summary>
    public Action<JsonElement>? Browser;
    /// <summary>A message for those tabs. False while the window is not there to take it.</summary>
    public bool ToBrowser(string message)
    {
        if (Closing || _window == IntPtr.Zero) return false;
        _ = SendAsync(new { type = "cdp", data = message });
        return true;
    }

    /// <summary>The window is closed and its program is about to end.</summary>
    public bool Closing { get; private set; }
    /// <summary>The window's program has ended. True when nobody closed it and a new one may be opened.</summary>
    public event Action<bool>? Closed;

    /// <param name="url">Gives an address that signs the window in. Each works once.</param>
    /// <param name="arguments">What the app needs to be started with, for the taskbar button when it is pinned.</param>
    public AppWindow(string data, Func<string> url, string origin, string appId, string arguments, Action<string> openOutside)
    {
        (_url, _openOutside) = (url, openOutside);
        var name = "mao-" + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        _pipe = new(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        var info = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "electron", "MultiAgentOrchestratorWindow.exe")) { UseShellExecute = false, WorkingDirectory = data };
        info.Environment["MAO_WINDOW_PIPE"] = name;
        // Set by programs that are made with Electron themselves, for example when the app is started from one's terminal.
        foreach (var other in new[] { "ELECTRON_RUN_AS_NODE", "NODE_OPTIONS", "ELECTRON_ENABLE_LOGGING" }) info.Environment.Remove(other);
        try { _process = Process.Start(info)!; }
        catch { _pipe.Dispose(); throw; }
        var start = new
        {
            type = "start", title = Title, origin, url = url(), appId, icon = Path.Combine(AppContext.BaseDirectory, "app.ico"), look = LookFile(data), profile = Profile(data),
            relaunch = $"\"{Environment.ProcessPath}\" {arguments}".Trim(), buttonCreated = RegisterWindowMessage("TaskbarButtonCreated"),
        };
        _ = Task.Run(() => TalkAsync(start));
    }

    static string LookFile(string data) => Path.Combine(data, "window.json");
    static string Profile(string data) => Path.Combine(data, "electron");

    async Task TalkAsync(object start)
    {
        try
        {
            using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
            {
                _process.Exited += (_, _) => { try { wait.Cancel(); } catch (ObjectDisposedException) { } };
                _process.EnableRaisingEvents = true;
                await _pipe.WaitForConnectionAsync(wait.Token);
            }
            // The first message holds the address that signs in, so it goes to nobody but the program started here.
            if (!GetNamedPipeClientProcessId(_pipe.SafePipeHandle, out var pid) || pid != _process.Id) throw new IOException("Another program answered.");
            await SendAsync(start);
            using var reader = new StreamReader(_pipe, new UTF8Encoding(false), false, 4096, true);
            while (await reader.ReadLineAsync() is { } line)
            {
                using var d = JsonDocument.Parse(line);
                var m = d.RootElement.Clone();
                _thread.Post(_ => Hear(m), null);
            }
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or JsonException or InvalidOperationException) { Debug.WriteLine(e.Message); }
        // Without its pipe the window's program has nothing left to do.
        using (var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            try { await _process.WaitForExitAsync(wait.Token); }
            catch (OperationCanceledException) { Processes.Kill(_process); }
        _thread.Post(_ => End(), null);
    }

    void End()
    {
        var closed = Closing || _asked;
        Closing = true;
        foreach (var p in _picks.Values) p.TrySetResult(null);
        _pipe.Dispose(); _process.Dispose();
        // One that never got as far as a window would only fail again.
        if (_window == IntPtr.Zero && !closed) MessageBox.Show(I18n.T("Pencere açılamadı.") + (_problem is null ? "" : "\n" + _problem), Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        Closed?.Invoke(!closed && _window != IntPtr.Zero && DateTime.UtcNow - _started > TimeSpan.FromSeconds(10));
    }

    async Task SendAsync(object message)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message) + "\n");
        await _writing.WaitAsync();
        try { await _pipe.WriteAsync(bytes); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { Debug.WriteLine(e.Message); } // It has just been closed.
        finally { _writing.Release(); }
    }

    void Hear(JsonElement m)
    {
        switch (m.Str("type"))
        {
            case "ready":
                _window = (IntPtr)long.Parse(m.Str("window")!);
                ApplyColors(m);
                Windows.Raise(_window);
                break;
            case "look": ApplyColors(m); break;
            case "cdp" when m.Obj("data") is { } data: Browser?.Invoke(data); break;
            case "front": Front(); break;
            case "count":
                var count = (int)(m.Num("count") ?? 0);
                _ = SendAsync(new { type = "badge", png = count > 0 ? Convert.ToBase64String(Windows.Badge(count, SystemInformation.SmallIconSize.Width)) : null, text = count.ToString() });
                break;
            case "outside" when m.Str("url") is { } link && Uri.TryCreate(link, UriKind.Absolute, out var u) && u.Scheme is "http" or "https": _openOutside(m.Str("url")!); break;
            case "reload": _ = SendAsync(new { type = "load", url = _url() }); break;
            case "picked" when _picks.TryRemove((int)(m.Num("id") ?? 0), out var pick): pick.TrySetResult(m.Str("path")); break;
            case "failed": _problem = m.Str("text"); break;
            case "closed": Closing = true; break;
        }
    }

    /// <summary>Gives the title bar the colour of the page.</summary>
    void ApplyColors(JsonElement look)
    {
        if (look.Str("color") is not { } color || _window == IntPtr.Zero) return;
        int dark = look.Bool("dark") ? 1 : 0, caption = ColorTranslator.ToWin32(ColorTranslator.FromHtml(color));
        _ = DwmSetWindowAttribute(_window, 20, ref dark, 4);
        _ = DwmSetWindowAttribute(_window, 35, ref caption, 4); // Windows 11 only; earlier versions keep their own colour.
    }

    public void Front()
    {
        if (_window == IntPtr.Zero) return; // It comes to the front as soon as it is there.
        _ = SendAsync(new { type = "front" });
        Windows.Raise(_window);
    }

    /// <summary>Closes the window and waits until its program has ended.</summary>
    public void Close()
    {
        _asked = true;
        try
        {
            SendAsync(new { type = "close" }).Wait(TimeSpan.FromSeconds(1));
            if (!_process.WaitForExit(4000)) Processes.Kill(_process);
        }
        catch (InvalidOperationException) { } // It ended on its own.
    }

    public Task<string?> PickFolderAsync() => PickAsync(I18n.T("Proje klasörünü seçin"), true, null);
    public Task<string?> PickProgramAsync(string name) => PickAsync(I18n.T("{0} programını seçin", name), false, I18n.T("Program (*.exe)|*.exe").Split('|')[0]);

    /// <summary>Shows a dialog on top of the window. The result is null when nothing was chosen.</summary>
    async Task<string?> PickAsync(string title, bool folder, string? filter)
    {
        if (Closing || _window == IntPtr.Zero) return null;
        var id = Interlocked.Increment(ref _pickId);
        var done = _picks[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await SendAsync(new { type = "pick", id, title, folder, filter });
        if (Closing) done.TrySetResult(null);
        return await done.Task;
    }

    /// <summary>Earlier versions showed the interface with Edge's WebView2. The cookies of its profile hold the theme and the panel layout:
    /// one hidden visit with that profile hands them to the server, which passes them on to the new window.</summary>
    public static void ImportLook(string data, Func<string> url)
    {
        var old = Path.Combine(data, "window", "EBWebView");
        if (Directory.Exists(Profile(data)) || !Directory.Exists(old)) return;
        var exe = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }.Select(f => Path.Combine(Environment.GetFolderPath(f), @"Microsoft\Edge\Application\msedge.exe")).FirstOrDefault(File.Exists);
        if (exe is null) return;
        try
        {
            using var p = Processes.Start(Processes.Info(exe, ["--headless=new", "--user-data-dir=" + old, "--no-first-run", "--disable-extensions", "--dump-dom", url()], data));
            p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(8000)) Processes.Kill(p);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { } // The look then starts from its defaults.
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out int pid);
}
