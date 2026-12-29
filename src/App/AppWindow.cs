using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using Orchestrator.Core;

namespace Orchestrator.App;

/// <summary>The app's window. It shows the interface with WebView2, which is part of Windows 11 and is installed when missing.</summary>
sealed class AppWindow : Form
{
    record Look(int X, int Y, int Width, int Height, bool Maximized, bool Dark, string Color);

    // Microsoft's permanent link to the small installer that fetches the current version.
    const string RuntimeUrl = "https://go.microsoft.com/fwlink/p/?LinkId=2124703";
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, Visible = false };
    readonly string _data, _origin;
    readonly Func<string> _url;
    readonly Action<string> _openOutside;
    string LookFile => Path.Combine(_data, "window.json");
    bool _dark;
    string _color;

    /// <param name="url">Gives an address that signs the window in. Each works once.</param>
    public AppWindow(string data, Func<string> url, string origin, Action<string> openOutside)
    {
        (_data, _url, _origin, _openOutside) = (data, url, origin, openOutside);
        Text = "Multi-Agent Orchestrator";
        Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "app.ico"));
        MinimumSize = new(480, 400);
        Look? look = null;
        try { look = JsonSerializer.Deserialize<Look>(File.ReadAllText(LookFile)); }
        catch (Exception e) when (e is IOException or JsonException) { }
        var place = look is null ? Rectangle.Empty : new Rectangle(look.X, look.Y, look.Width, look.Height);
        // A monitor that is gone must not leave the window out of reach.
        if (look != null && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(new(place.X + 40, place.Y, Math.Max(1, place.Width - 80), 30))))
            (StartPosition, Bounds) = (FormStartPosition.Manual, place);
        else
        {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            (StartPosition, Size) = (FormStartPosition.CenterScreen, new(Math.Min(area.Width, LogicalToDeviceUnits(1440)), Math.Min(area.Height, LogicalToDeviceUnits(920))));
        }
        if (look is { Maximized: true }) WindowState = FormWindowState.Maximized;
        (_dark, _color) = look is null ? (SystemDark(), SystemDark() ? "#181818" : "#f7f7f7") : (look.Dark, look.Color);
        Controls.Add(_web);
        ApplyColors();
    }

    static bool SystemDark() => Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    /// <summary>Gives the title bar and the empty window the colour of the page.</summary>
    void ApplyColors()
    {
        var c = ColorTranslator.FromHtml(_color);
        BackColor = _web.DefaultBackgroundColor = c;
        ForeColor = _dark ? Color.White : Color.Black;
        int dark = _dark ? 1 : 0, caption = ColorTranslator.ToWin32(c);
        _ = DwmSetWindowAttribute(Handle, 20, ref dark, 4);
        _ = DwmSetWindowAttribute(Handle, 35, ref caption, 4); // Windows 11 only; earlier versions keep their own colour.
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try { await StartAsync(); }
        catch (Exception x) when (IsDisposed || Disposing) { Debug.WriteLine(x.Message); }
        catch (Exception x) { MessageBox.Show(this, x.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); Close(); }
    }

    async Task StartAsync()
    {
        try { CoreWebView2Environment.GetAvailableBrowserVersionString(); }
        catch (WebView2RuntimeNotFoundException) { await InstallRuntimeAsync(); }
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(_data, "window"));
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = core.Settings.AreDevToolsEnabled = core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsPasswordAutosaveEnabled = core.Settings.IsGeneralAutofillEnabled = false;
        core.NewWindowRequested += (_, a) => { a.Handled = true; Outside(a.Uri); };
        core.NavigationStarting += (_, a) => { if (!a.Uri.StartsWith(_origin + "/")) { a.Cancel = true; Outside(a.Uri); } };
        core.WindowCloseRequested += (_, _) => Close();
        core.WebMessageReceived += (_, a) =>
        {
            using var d = JsonDocument.Parse(a.WebMessageAsJson);
            if (!a.Source.StartsWith(_origin + "/")) return;
            if (d.RootElement.Num("badge") is { } count) { _badge = (int)count; ShowBadge(); return; }
            if (d.RootElement.Str("color") is not { } color) return;
            (_dark, _color) = (d.RootElement.Bool("dark"), color);
            ApplyColors();
        };
        core.ProcessFailed += (_, a) =>
        {
            // The page can be loaded again; a lost browser process needs a new window, which the tray icon or a new start opens.
            if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessExited) BeginInvoke(() => core.Navigate(_url()));
            else if (a.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited) BeginInvoke(() => { Lost?.Invoke(); });
        };
        core.Navigate(_url());
        _web.Visible = true;
        _web.Focus();
    }

    int _badge;
    void ShowBadge()
    {
        try { Windows.Badge(Handle, _badge, SystemInformation.SmallIconSize.Width); }
        catch (COMException e) { Debug.WriteLine(e.Message); } // Without a taskbar there is nothing to mark.
    }

    // Windows makes a new button when Explorer restarts.
    static readonly int ButtonCreated = RegisterWindowMessage("TaskbarButtonCreated");
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == ButtonCreated && _badge > 0) ShowBadge();
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int RegisterWindowMessage(string name);

    /// <summary>The browser process behind the window has ended.</summary>
    public event Action? Lost;

    void Outside(string uri) { if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") _openOutside(uri); }

    async Task InstallRuntimeAsync()
    {
        var text = new Label { AutoSize = true, Anchor = AnchorStyles.None, TextAlign = ContentAlignment.MiddleCenter, Font = new Font(Font.FontFamily, 11) };
        var bar = new ProgressBar { Style = ProgressBarStyle.Marquee, Anchor = AnchorStyles.None, Width = LogicalToDeviceUnits(260), Margin = new(0, 16, 0, 0) };
        var again = new Button { Text = I18n.T("Yeniden dene"), AutoSize = true, Anchor = AnchorStyles.None, Margin = new(0, 16, 0, 0) };
        using var panel = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
        panel.RowStyles.Add(new(SizeType.Percent, 50)); panel.RowStyles.Add(new(SizeType.AutoSize)); panel.RowStyles.Add(new(SizeType.AutoSize)); panel.RowStyles.Add(new(SizeType.AutoSize)); panel.RowStyles.Add(new(SizeType.Percent, 50));
        panel.Controls.Add(text, 0, 1); panel.Controls.Add(bar, 0, 2); panel.Controls.Add(again, 0, 3);
        Controls.Add(panel);
        while (true)
        {
            (text.Text, bar.Visible, again.Visible) = (I18n.T("Pencere için gereken Microsoft WebView2 kuruluyor…"), true, false);
            string problem;
            try
            {
                await DownloadAndInstallAsync();
                CoreWebView2Environment.GetAvailableBrowserVersionString();
                return;
            }
            catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException or Win32Exception or InvalidOperationException or WebView2RuntimeNotFoundException) { problem = e.Message; }
            (text.Text, bar.Visible, again.Visible) = (I18n.T("Microsoft WebView2 kurulamadı.") + "\n" + ActivityFeed.Trim(problem, 200), false, true);
            var pressed = new TaskCompletionSource();
            void Press(object? s, EventArgs e) => pressed.TrySetResult();
            again.Click += Press;
            await pressed.Task;
            again.Click -= Press;
        }
    }

    static async Task DownloadAndInstallAsync()
    {
        var dir = Directory.CreateTempSubdirectory("mao-webview2-");
        try
        {
            var file = Path.Combine(dir.FullName, "MicrosoftEdgeWebview2Setup.exe");
            using (var http = new HttpClient()) await File.WriteAllBytesAsync(file, await http.GetByteArrayAsync(RuntimeUrl));
            // Without administrator rights this installs for the current user only.
            using var p = Process.Start(new ProcessStartInfo(file, "/silent /install") { UseShellExecute = false })!;
            await p.WaitForExitAsync();
            if (p.ExitCode != 0) throw new InvalidOperationException($"0x{p.ExitCode:X8}");
        }
        finally { try { dir.Delete(true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    public void Front()
    {
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        Windows.Raise(Handle);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        try { File.WriteAllText(LookFile, JsonSerializer.Serialize(new Look(b.X, b.Y, b.Width, b.Height, WindowState == FormWindowState.Maximized, _dark, _color))); }
        catch (IOException) { }
    }

    /// <summary>Earlier versions showed the interface in an Edge window with its own profile. Its cookies hold the theme and the panel layout:
    /// one hidden visit with that profile hands them to the server, which passes them on to the new window.</summary>
    public static void ImportLook(string data, Func<string> url)
    {
        var old = Path.Combine(data, "webview");
        if (Directory.Exists(Path.Combine(data, "window")) || !Directory.Exists(old)) return;
        var exe = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }.Select(f => Path.Combine(Environment.GetFolderPath(f), @"Microsoft\Edge\Application\msedge.exe")).FirstOrDefault(File.Exists);
        if (exe is null) return;
        try
        {
            using var p = Processes.Start(Processes.Info(exe, ["--headless=new", "--user-data-dir=" + old, "--no-first-run", "--disable-extensions", "--dump-dom", url()], data));
            p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(8000)) Processes.Kill(p);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { } // The look then starts from its defaults.
    }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attribute, ref int value, int size);
}
