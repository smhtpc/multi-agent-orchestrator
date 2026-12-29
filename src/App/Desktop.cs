using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Microsoft.Win32;
using Orchestrator.Core;
using Orchestrator.Core.Tools;

namespace Orchestrator.App;

/// <summary>Lets agents see and use windows on the user's screen. Looking and pressing named controls leave the mouse and the window in use alone;
/// anything else borrows them only while the user is not using them, and lets go as soon as the user does.</summary>
sealed class Desktop : IDesktop
{
    const int Quiet = 3000, Patience = 120_000;
    readonly SemaphoreSlim _input = new(1);
    readonly ConcurrentDictionary<long, List<AutomationElement?>> _controls = new();
    int _mine = Environment.TickCount - 1_000_000; // When this class last sent input; Windows counts it like the user's own.
    Point _at;       // Where this class last put the mouse.
    nint _before;    // The window that was in use before an agent needed the keyboard.
    int _turn;

    // Window positions are in real pixels only for threads that say they understand them.
    static Task<T> OnThread<T>(Func<T> work, CancellationToken ct, int seconds = 20)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() =>
        {
            SetThreadDpiAwarenessContext(-4);
            try { done.SetResult(work()); }
            catch (OperationCanceledException) { done.SetCanceled(CancellationToken.None); }
            catch (Exception e) when (e is McpException) { done.SetException(e); }
            catch (Exception e) when (e is ElementNotAvailableException or ElementNotEnabledException or InvalidOperationException or COMException or ExternalException or ArgumentException or Win32Exception or TimeoutException) { done.SetException(new McpException("This did not work: " + e.Message + " Look at the window again.")); }
            catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true }.Start();
        return Wait();
        async Task<T> Wait()
        {
            try { return await done.Task.WaitAsync(TimeSpan.FromSeconds(seconds), ct); }
            catch (TimeoutException) { throw new McpException("The program does not respond."); }
        }
    }

    // ---- programs ----

    public string? Find(string program, string root)
    {
        static string? Exe(string p) => p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(p) && !p.StartsWith(@"\\") ? p : null;
        try
        {
            if (program.Contains('\\') || program.Contains('/')) return Exe(Path.GetFullPath(program, root));
            var name = program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? program[..^4] : program;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            if (Exe(Path.Combine(root, name + ".exe")) is { } here) return here;
            foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                using var k = hive.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{name}.exe");
                if (k?.GetValue(null) is string p && Exe(p.Trim('"')) is { } found) return found;
            }
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
                if (Path.IsPathFullyQualified(dir) && Exe(Path.Combine(dir, name + ".exe")) is { } found) return found;
            return FromStartMenu(name) is { } target ? Exe(target) : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException) { return null; }
    }

    static string? FromStartMenu(string name)
    {
        var all = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
        var link = new[] { Environment.SpecialFolder.StartMenu, Environment.SpecialFolder.CommonStartMenu }.Select(Environment.GetFolderPath).Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.lnk", all)).Where(f => Path.GetFileNameWithoutExtension(f).Contains(name, StringComparison.OrdinalIgnoreCase)).MinBy(f => Path.GetFileName(f).Length);
        if (link is null || Type.GetTypeFromProgID("WScript.Shell") is not { } type) return null;
        dynamic shell = Activator.CreateInstance(type)!;
        try { return (string)shell.CreateShortcut(link).TargetPath; }
        catch (COMException) { return null; }
        finally { Marshal.FinalReleaseComObject(shell); }
    }

    static long StartOf(Process p) { try { return p.StartTime.Ticks; } catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return 0; } }

    public async Task<(int Pid, long Started, int? Exit, string? Moved)> StartAsync(string path, IReadOnlyList<string> args, string folder, CancellationToken ct)
    {
        var before = Windows().Select(w => w.Id).ToHashSet();
        var since = DateTime.Now.AddSeconds(-1).Ticks;
        Process p;
        try { p = Process.Start(new ProcessStartInfo(path, args) { WorkingDirectory = folder, UseShellExecute = false })!; }
        catch (Win32Exception e) { throw new McpException(e.NativeErrorCode == 740 ? "This program needs administrator rights, which agents do not get. The user has to start it." : "The program could not be started: " + e.Message); }
        using (p)
        {
            var (pid, started) = (p.Id, StartOf(p));
            string? moved = null;
            for (var i = 0; i < 50 && moved is null; i++)
            {
                await Task.Delay(200, ct);
                var open = Windows();
                if (open.Any(w => w.Pid == pid)) break;
                // The small starter of a Store program shares the beginning of its name, such as calc and CalculatorApp.
                var stem = Path.GetFileNameWithoutExtension(path);
                stem = stem[..Math.Min(4, stem.Length)];
                moved = open.FirstOrDefault(w => !before.Contains(w.Id) && w.Started >= since && Path.GetFileName(w.Program).StartsWith(stem, StringComparison.OrdinalIgnoreCase))?.Program;
                if (p.HasExited && i > 10) break;
            }
            await Task.Delay(500, ct); // Its first picture is often still empty.
            return (pid, started, p.HasExited ? p.ExitCode : null, moved);
        }
    }

    public async Task EndAsync(int pid, long started)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (StartOf(p) != started) return;
            foreach (var w in Windows().Where(w => w.Pid == pid)) PostMessageW((nint)w.Id, 0x0010, 0, 0);
            using var limit = new CancellationTokenSource(4000);
            try { await p.WaitForExitAsync(limit.Token); } catch (OperationCanceledException) { p.Kill(entireProcessTree: true); }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception) { } // Already gone.
    }

    static (string Path, long Started)? Owner(uint pid)
    {
        var h = OpenProcess(0x1000, false, pid); // Works without rights to the process itself.
        if (h == 0) return null;
        try
        {
            var b = new StringBuilder(1024);
            var n = b.Capacity;
            if (!QueryFullProcessImageNameW(h, 0, b, ref n) || !GetProcessTimes(h, out var created, out _, out _, out _)) return null;
            return (b.ToString(), DateTime.FromFileTime(created).Ticks);
        }
        finally { CloseHandle(h); }
    }

    static DesktopWindow? Describe(nint h)
    {
        GetWindowThreadProcessId(h, out var pid);
        // Windows shows Store programs inside a frame of its own.
        if (Owner(pid) is { } frame && Path.GetFileName(frame.Path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            var inner = pid;
            EnumChildWindows(h, (c, _) => { GetWindowThreadProcessId(c, out var q); if (q != pid) inner = q; return inner == pid; }, 0);
            pid = inner;
        }
        if (Owner(pid) is not { } o) return null;
        var t = new StringBuilder(300);
        GetWindowTextW(h, t, t.Capacity);
        return new(h, t.ToString(), o.Path, (int)pid, o.Started);
    }

    public IReadOnlyList<DesktopWindow> Windows()
    {
        var list = new List<DesktopWindow>();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && (DwmGetWindowAttribute(h, 14, out int cloaked, 4) != 0 || cloaked == 0) && GetWindowRect(h, out var r) && r.Right - r.Left > 1 && r.Bottom - r.Top > 1 && Describe(h) is { } w) list.Add(w);
            return true;
        }, 0);
        return list;
    }

    // ---- looking ----

    static Rectangle Bounds(nint h) => GetWindowRect(h, out var r) ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) : throw new McpException("The window is closed.");
    // Models see large pictures reduced anyway. Points are given in the reduced picture.
    static double Scale(Rectangle b) => Math.Min(1, 1400.0 / Math.Max(b.Width, b.Height));

    static readonly ControlType[] Useful =
    [
        ControlType.Button, ControlType.CheckBox, ControlType.ComboBox, ControlType.Edit, ControlType.Hyperlink, ControlType.ListItem, ControlType.MenuItem, ControlType.RadioButton, ControlType.TabItem,
        ControlType.TreeItem, ControlType.Slider, ControlType.Spinner, ControlType.SplitButton, ControlType.Document, ControlType.DataItem, ControlType.Text,
    ];

    public async Task<DesktopView> ViewAsync(long window, bool picture, CancellationToken ct)
    {
        var h = (nint)window;
        var (b, jpeg) = await OnThread(() =>
        {
            if (IsIconic(h)) { ShowWindow(h, 4); Thread.Sleep(400); } // Shown again without becoming the window in use.
            var b = Bounds(h);
            return (b, picture ? Picture(h, b, Scale(b)) : "");
        }, ct);
        var s = Scale(b);
        List<DesktopElement> list = [];
        List<AutomationElement?> controls = [];
        // A program that is busy can still be seen, but it does not tell its controls.
        try { (list, controls) = await OnThread(() => Controls(h, b, s), ct, 8); } catch (McpException) { }
        _controls[window] = controls;
        return new DesktopView((int)(b.Width * s), (int)(b.Height * s), list, jpeg);
    }

    static (List<DesktopElement>, List<AutomationElement?>) Controls(nint h, Rectangle b, double s)
    {
        var (list, controls) = (new List<DesktopElement>(), new List<AutomationElement?>());
        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.Full };
        foreach (var p in new[] { AutomationElement.NameProperty, AutomationElement.ControlTypeProperty, AutomationElement.BoundingRectangleProperty, AutomationElement.IsEnabledProperty, AutomationElement.IsPasswordProperty, AutomationElement.IsOffscreenProperty, ValuePattern.ValueProperty, TogglePattern.ToggleStateProperty, SelectionItemPattern.IsSelectedProperty }) cache.Add(p);
        try
        {
            using (cache.Activate())
                foreach (AutomationElement e in AutomationElement.FromHandle(h).FindAll(TreeScope.Descendants, new AndCondition(new PropertyCondition(AutomationElement.IsOffscreenProperty, false), new OrCondition([.. Useful.Select(t => new PropertyCondition(AutomationElement.ControlTypeProperty, t))]))))
                {
                    if (list.Count == 200) break;
                    var (c, r) = (e.Cached, e.Cached.BoundingRectangle);
                    if (r.IsEmpty || c.ControlType == ControlType.Text && c.Name == "") continue;
                    object? Get(AutomationProperty p) => e.GetCachedPropertyValue(p, true) is var v && v != AutomationElement.NotSupported ? v : null;
                    var value = c.IsPassword ? "" : Get(ValuePattern.ValueProperty) as string ?? "";
                    if (Get(TogglePattern.ToggleStateProperty) is ToggleState t) value = t.ToString().ToLowerInvariant();
                    else if (Get(SelectionItemPattern.IsSelectedProperty) is true) value = "selected";
                    list.Add(new(list.Count + 1, c.ControlType.ProgrammaticName.Replace("ControlType.", "").ToLowerInvariant(), c.Name, value, c.IsEnabled, c.IsPassword,
                        (int)((r.X - b.X) * s), (int)((r.Y - b.Y) * s), (int)(r.Width * s), (int)(r.Height * s)));
                    controls.Add(e);
                }
        }
        catch (Exception e) when (e is ElementNotAvailableException or COMException or InvalidOperationException) { } // It names nothing; the picture remains.
        return (list, controls);
    }

    // The window draws itself, so nothing that lies over it or around it gets into the picture.
    // One that gives Windows a finished picture with transparent parts cannot do that and is copied from the screen, unless something else covers it.
    static string Picture(nint h, Rectangle b, double s)
    {
        var shaped = (GetWindowLongW(h, -20) & 0x80000) != 0 && !GetLayeredWindowAttributes(h, out _, out _, out _);
        if (shaped && Covered(h, b)) return "";
        using var full = new Bitmap(b.Width, b.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(full))
        {
            if (shaped)
            {
                try { g.CopyFromScreen(b.Location, Point.Empty, b.Size, CopyPixelOperation.SourceCopy | CopyPixelOperation.CaptureBlt); }
                catch (Win32Exception) { return ""; } // The screen is locked.
            }
            else
            {
                var dc = g.GetHdc();
                var ok = PrintWindow(h, dc, 2); // Includes what the graphics card draws.
                g.ReleaseHdc(dc);
                if (!ok) return "";
            }
        }
        using var small = new Bitmap(Math.Max(1, (int)(b.Width * s)), Math.Max(1, (int)(b.Height * s)), PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(small))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            using var look = new ImageAttributes();
            look.SetColorMatrix(new ColorMatrix { Matrix33 = 0, Matrix43 = 1 }); // Windows leaves the transparency empty although it is solid.
            g.DrawImage(full, new Rectangle(0, 0, small.Width, small.Height), 0, 0, full.Width, full.Height, GraphicsUnit.Pixel, look);
        }
        using var m = new MemoryStream();
        using var quality = new EncoderParameters(1) { Param = [new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 75L)] };
        small.Save(m, ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == ImageFormat.Jpeg.Guid), quality);
        return Convert.ToBase64String(m.ToArray());
    }

    /// <summary>True when a window of another program lies over this one.</summary>
    static bool Covered(nint window, Rectangle b)
    {
        GetWindowThreadProcessId(window, out var own);
        var covered = false;
        EnumWindows((h, _) => // From the top down.
        {
            if (h == window) return false;
            GetWindowThreadProcessId(h, out var pid);
            covered = pid != own && IsWindowVisible(h) && !IsIconic(h) && (DwmGetWindowAttribute(h, 14, out int cloaked, 4) != 0 || cloaked == 0) && (GetWindowLongW(h, -20) & 0x20) == 0 && Bounds(h).IntersectsWith(b);
            return !covered;
        }, 0);
        return covered;
    }

    // ---- without the mouse ----

    AutomationElement Control(long window, int id)
    {
        var e = _controls.GetValueOrDefault(window)?.ElementAtOrDefault(id - 1) ?? throw new McpException("There is no such control in the last reading.");
        // What the user allowed must still be what is used.
        if (e.Current.Name != e.Cached.Name || e.Current.ControlType != e.Cached.ControlType) throw new McpException("The control changed in the meantime. Look at the window again.");
        return e;
    }

    public async Task<bool> PressAsync(long window, int element, CancellationToken ct)
    {
        var press = OnThread(() =>
        {
            var e = Control(window, element);
            // A press that opens a dialog would hold up every later question to the program, so a classic button only gets the message.
            if (e.Current.NativeWindowHandle is var own and not 0 && e.Current.ClassName.Contains("Button", StringComparison.OrdinalIgnoreCase) && e.Current.IsEnabled) return PostMessageW(own, 0x00F5, 0, 0);
            if (e.TryGetCurrentPattern(InvokePattern.Pattern, out var p)) ((InvokePattern)p).Invoke();
            else if (e.TryGetCurrentPattern(TogglePattern.Pattern, out p)) ((TogglePattern)p).Toggle();
            else if (e.TryGetCurrentPattern(SelectionItemPattern.Pattern, out p)) ((SelectionItemPattern)p).Select();
            else if (e.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p)) { var x = (ExpandCollapsePattern)p; if (x.Current.ExpandCollapseState == ExpandCollapseState.Expanded) x.Collapse(); else x.Expand(); }
            else return false;
            return true;
        }, ct, 60);
        // A press that opens a dialog returns only when the dialog is closed.
        if (await Task.WhenAny(press, Task.Delay(3000, ct)) == press) return await press;
        _ = press.ContinueWith(t => t.Exception, TaskScheduler.Default);
        ct.ThrowIfCancellationRequested();
        return true;
    }

    public Task<bool> FillAsync(long window, int element, string text, CancellationToken ct) => OnThread(() =>
    {
        var e = Control(window, element);
        if (e.Current.IsPassword) throw new McpException("Only the user can fill in this field.");
        if (!e.TryGetCurrentPattern(ValuePattern.Pattern, out var p) || ((ValuePattern)p).Current.IsReadOnly) return false;
        ((ValuePattern)p).SetValue(text);
        return true;
    }, ct);

    public async Task<bool> CloseAsync(long window, CancellationToken ct)
    {
        PostMessageW((nint)window, 0x0010, 0, 0);
        for (var i = 0; i < 25; i++)
        {
            await Task.Delay(200, ct);
            if (!IsWindow((nint)window) || !IsWindowVisible((nint)window)) return true;
        }
        return false;
    }

    // ---- with the user's mouse and keyboard ----

    static int LastInput() { var i = new LASTINPUTINFO { Size = 8 }; return GetLastInputInfo(ref i) ? (int)i.Time : 0; }
    /// <summary>True when the user has moved the mouse or pressed something since the last step of this class.</summary>
    bool Interrupted() => LastInput() - _mine > 40 || GetCursorPos(out var p) && _at != default && (Math.Abs(p.X - _at.X) > 4 || Math.Abs(p.Y - _at.Y) > 4);

    void Guard(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Interrupted()) throw new McpException("The user started using the mouse or keyboard, so this step was stopped halfway. Look at the window, then try again; it waits for the user to pause.");
    }

    async Task<T> BorrowAsync<T>(Func<T> work, CancellationToken ct)
    {
        await _input.WaitAsync(ct);
        try
        {
            for (var waited = 0; Environment.TickCount - LastInput() < Quiet && LastInput() - _mine > 40; waited += 200)
            {
                if (waited > Patience) throw new McpException("The user is using the computer. Go on with something else and try this step later, or use a control by its number.");
                await Task.Delay(200, ct);
            }
            Interlocked.Increment(ref _turn);
            using var notice = new Notice(I18n.T("Bir ajan fareyi ya da klavyeyi kullanıyor. Durdurmak için fareyi oynatın."));
            return await OnThread(() =>
            {
                GetCursorPos(out var home);
                _at = home;
                _mine = Environment.TickCount;
                try { return work(); }
                finally
                {
                    if (!Interrupted()) { Thread.Sleep(120); Move(home); }
                    _at = default;
                }
            }, ct, 60);
        }
        finally { _ = GiveBackAsync(_turn); _input.Release(); }
    }

    // The next key the user presses must reach the window they were working in, not the agent's.
    async Task GiveBackAsync(int turn)
    {
        var (before, mine) = (_before, _mine);
        if (before == 0) return;
        var agents = GetForegroundWindow();
        for (var i = 0; i < 40 && LastInput() - mine <= 40; i++) await Task.Delay(100);
        if (turn != _turn) return;
        _before = 0;
        if (IsWindow(before) && GetForegroundWindow() == agents && agents != before) SetForegroundWindow(before);
    }

    void Send(params INPUT[] inputs)
    {
        if (SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>()) != inputs.Length) throw new McpException("Windows did not accept the input. The screen may be locked, or the program may run as administrator.");
        _mine = Environment.TickCount;
    }

    static INPUT Mouse(uint flags, int x = 0, int y = 0) => new() { Type = 0, U = new() { M = new() { X = x, Y = y, Flags = flags } } };
    static INPUT KeyInput(ushort vk, ushort scan, uint flags) => new() { Type = 1, U = new() { K = new() { Vk = vk, Scan = scan, Flags = flags } } };

    void Move(Point p)
    {
        int left = GetSystemMetrics(76), top = GetSystemMetrics(77), w = GetSystemMetrics(78), h = GetSystemMetrics(79);
        p = new(Math.Clamp(p.X, left, left + w - 1), Math.Clamp(p.Y, top, top + h - 1));
        Send(Mouse(0x0001 | 0x8000 | 0x4000, (int)Math.Ceiling((p.X - left) * 65536.0 / w), (int)Math.Ceiling((p.Y - top) * 65536.0 / h)));
        _at = p;
    }

    static DesktopWindow? Under(Point p) => WindowFromPoint(p) is var h and not 0 ? Describe(GetAncestor(h, 2)) : null;

    void Front(nint h)
    {
        var now = GetForegroundWindow();
        if (now == h) return;
        if (_before == 0) _before = now;
        // Windows lets a program change the window in use only when it shares the input of the one that has it.
        var (me, other) = (GetCurrentThreadId(), GetWindowThreadProcessId(now, out _));
        var joined = other != 0 && other != me && AttachThreadInput(me, other, true);
        BringWindowToTop(h);
        SetForegroundWindow(h);
        if (joined) AttachThreadInput(me, other, false);
        Thread.Sleep(150);
    }

    public Task MouseAsync(long window, IReadOnlyList<(int X, int Y)> points, bool right, int clicks, double seconds, Func<DesktopWindow, bool> allowed, CancellationToken ct) => BorrowAsync(() =>
    {
        var h = (nint)window;
        var b = Bounds(h);
        var s = Scale(b);
        var path = points.Select(p => new Point(b.X + (int)Math.Round(p.X / s), b.Y + (int)Math.Round(p.Y / s))).ToList();
        // A window without a taskbar button, such as a character on the screen, often takes the mouse without ever being the one in use.
        if (Under(path[0]) is not { } u || u.Id != window) Front(h);
        Guard(ct);
        Move(path[0]);
        Thread.Sleep(60);
        Guard(ct);
        if (Under(path[0]) is not { } under || !allowed(under)) throw new McpException("Another window lies over this point, or the window is transparent there. Nothing was clicked.");
        var (down, up) = right ? (0x0008u, 0x0010u) : (0x0002u, 0x0004u);
        for (var c = 0; c < clicks; c++)
        {
            Send(Mouse(down));
            try
            {
                Thread.Sleep(40);
                if (path.Count > 1)
                {
                    // Even speed along the whole way, one step per picture of the screen.
                    var lengths = path.Zip(path.Skip(1), (p, q) => Math.Max(0.01, Math.Sqrt(Math.Pow(q.X - p.X, 2) + Math.Pow(q.Y - p.Y, 2)))).ToList();
                    var total = lengths.Sum();
                    var clock = Stopwatch.StartNew();
                    for (var t = 0.0; t < 1;)
                    {
                        Guard(ct);
                        t = Math.Min(1, clock.Elapsed.TotalSeconds / seconds);
                        var (i, way) = (0, t * total);
                        while (i < lengths.Count - 1 && way > lengths[i]) way -= lengths[i++];
                        var f = Math.Min(1, way / lengths[i]);
                        Move(new((int)(path[i].X + (path[i + 1].X - path[i].X) * f), (int)(path[i].Y + (path[i + 1].Y - path[i].Y) * f)));
                        Thread.Sleep(8);
                    }
                }
            }
            finally { Send(Mouse(up)); }
            Thread.Sleep(60);
        }
        return true;
    }, ct);

    void Focus(nint h, Func<DesktopWindow, bool> allowed)
    {
        var now = GetForegroundWindow();
        // A dialog of the same program may be in front of the window.
        if (now == h) return;
        Front(h);
        if (GetForegroundWindow() is var f && (f == 0 || Describe(f) is not { } w || !allowed(w))) throw new McpException("The window could not be brought to the front, so nothing was typed.");
    }

    void Typing(nint h, Func<DesktopWindow, bool> allowed, CancellationToken ct)
    {
        Guard(ct);
        if (GetForegroundWindow() is var f && f != h && (Describe(f) is not { } w || !allowed(w))) throw new McpException("Another window came to the front, so typing was stopped.");
    }

    static void NoSecret()
    {
        try { if (AutomationElement.FocusedElement?.Current.IsPassword == true) throw new McpException("The cursor is in a password field. Only the user can fill that in."); }
        catch (Exception e) when (e is ElementNotAvailableException or COMException or InvalidOperationException) { }
    }

    public Task TypeAsync(long window, string text, Func<DesktopWindow, bool> allowed, CancellationToken ct) => BorrowAsync(() =>
    {
        Focus((nint)window, allowed);
        NoSecret();
        foreach (var c in text.Replace("\r\n", "\n"))
        {
            Typing((nint)window, allowed, ct);
            if (c is '\n' or '\t') { var vk = (ushort)(c == '\n' ? 13 : 9); Send(KeyInput(vk, 0, 0), KeyInput(vk, 0, 2)); if (c == '\t') NoSecret(); }
            else Send(KeyInput(0, c, 4), KeyInput(0, c, 4 | 2));
            Thread.Sleep(3);
        }
        return true;
    }, ct);

    static readonly Dictionary<string, ushort> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ctrl"] = 17, ["shift"] = 16, ["alt"] = 18, ["enter"] = 13, ["tab"] = 9, ["escape"] = 27, ["esc"] = 27, ["backspace"] = 8, ["delete"] = 46, ["insert"] = 45, ["space"] = 32,
        ["up"] = 38, ["down"] = 40, ["left"] = 37, ["right"] = 39, ["home"] = 36, ["end"] = 35, ["pageup"] = 33, ["pagedown"] = 34, ["plus"] = 107, ["minus"] = 109,
    };

    /// <summary>The key codes of a combination. Null for unknown keys and for combinations that belong to Windows, not to a program.</summary>
    internal static ushort[]? Codes(string keys)
    {
        var list = new List<ushort>();
        foreach (var k in keys.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            if (Names.TryGetValue(k, out var v)) list.Add(v);
            else if (k.Length == 1 && char.IsAsciiLetterOrDigit(k[0])) list.Add(char.ToUpperInvariant(k[0]));
            else if (k.Length is 2 or 3 && k[0] is 'f' or 'F' && int.TryParse(k[1..], out var n) && n is >= 1 and <= 12) list.Add((ushort)(111 + n));
            else return null;
        }
        if (list.Count is 0 or > 4 || list.Take(list.Count - 1).Any(c => c is not (16 or 17 or 18)) || list[^1] is 16 or 17 or 18) return null;
        bool ctrl = list.Contains(17), alt = list.Contains(18);
        return alt && list[^1] is 9 or 27 or 32 || ctrl && list[^1] == 27 || ctrl && alt && list[^1] == 46 ? null : [.. list];
    }

    public Task KeyAsync(long window, string keys, Func<DesktopWindow, bool> allowed, CancellationToken ct)
    {
        var codes = Codes(keys) ?? throw new McpException("Give one key, with ctrl, shift or alt before it: letters, digits, F1 to F12, " + string.Join(", ", Names.Keys.Skip(3)) + ". Combinations of Windows itself are not available.");
        return BorrowAsync(() =>
        {
            Focus((nint)window, allowed);
            Typing((nint)window, allowed, ct);
            uint Extended(ushort c) => c is >= 33 and <= 46 ? 1u : 0u;
            Send([.. codes.Select(c => KeyInput(c, 0, Extended(c))), .. codes.Reverse().Select(c => KeyInput(c, 0, Extended(c) | 2))]);
            return true;
        }, ct);
    }

    /// <summary>A line at the top of the screen while an agent has the mouse. It never takes a click or the focus.</summary>
    sealed class Notice : IDisposable
    {
        readonly Banner _form;
        public Notice(string text)
        {
            using var ready = new ManualResetEventSlim();
            Banner? form = null;
            var t = new Thread(() =>
            {
                form = new Banner(text);
                form.Shown += (_, _) => ready.Set();
                Application.Run(form);
            }) { IsBackground = true };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            ready.Wait(2000);
            _form = form!;
        }
        public void Dispose() { try { _form.BeginInvoke(_form.Close); } catch (InvalidOperationException) { } }

        sealed class Banner : Form
        {
            protected override bool ShowWithoutActivation => true;
            protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 | 0x20 | 0x80 | 0x80000 | 0x8; return p; } } // No activation, click-through, no taskbar button, layered, topmost.
            public Banner(string text)
            {
                (FormBorderStyle, StartPosition, ShowInTaskbar, BackColor, ForeColor, Opacity, AutoSize, AutoSizeMode) = (FormBorderStyle.None, FormStartPosition.Manual, false, Color.FromArgb(32, 32, 32), Color.White, 0.94, true, AutoSizeMode.GrowAndShrink);
                Controls.Add(new Label { Text = text, AutoSize = true, Padding = new Padding(16, 9, 16, 9), Font = new Font("Segoe UI", 10) });
                var area = (Screen.PrimaryScreen ?? Screen.AllScreens[0]).WorkingArea;
                Location = new(area.X + (area.Width - PreferredSize.Width) / 2, area.Y + 10);
            }
        }
    }

    // ---- Windows ----

#pragma warning disable CS0649 // Fields that Windows expects and that stay empty.

    delegate bool EnumProc(nint h, nint l);
    struct RECT { public int Left, Top, Right, Bottom; }
    struct LASTINPUTINFO { public uint Size, Time; }
    struct MOUSEINPUT { public int X, Y; public uint Data, Flags, Time; public nint Extra; }
    struct KEYBDINPUT { public ushort Vk, Scan; public uint Flags, Time; public nint Extra; }
    [StructLayout(LayoutKind.Explicit)] struct UNION { [FieldOffset(0)] public MOUSEINPUT M; [FieldOffset(0)] public KEYBDINPUT K; }
    struct INPUT { public uint Type; public UNION U; }
#pragma warning restore CS0649

    [DllImport("user32.dll")] static extern nint SetThreadDpiAwarenessContext(nint c);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc p, nint l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(nint h, EnumProc p, nint l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint h);
    [DllImport("user32.dll")] static extern bool IsWindow(nint h);
    [DllImport("user32.dll")] static extern bool IsIconic(nint h);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint h, int c);
    [DllImport("user32.dll")] static extern bool GetWindowRect(nint h, out RECT r);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(nint h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32.dll")] static extern int GetWindowLongW(nint h, int i);
    [DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(nint h, out uint key, out byte alpha, out uint flags);
    [DllImport("user32.dll")] static extern bool PrintWindow(nint h, nint dc, uint flags);
    [DllImport("user32.dll")] static extern bool PostMessageW(nint h, uint m, nint w, nint l);
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Point p);
    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern nint GetAncestor(nint h, uint f);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] i, int size);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint h);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(nint h);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool on);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h, int a, out int v, int size);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(nint h, uint f, StringBuilder s, ref int n);
    [DllImport("kernel32.dll")] static extern bool GetProcessTimes(nint h, out long created, out long exit, out long kernel, out long user);
}
