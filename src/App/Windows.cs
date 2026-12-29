using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Orchestrator.App;

/// <summary>Brings windows to the front. Windows opens what a program starts behind the window in use when that program is not in front itself.</summary>
static class Windows
{
    record Window(IntPtr Handle, string Title);

    static bool IsApp(string title) => title is "Multi-Agent Orchestrator" or "Multi-Agent Orchestrator (demo)";

    /// <summary>Agents run programs that may crash while they are being written. Programs started from here inherit this, so Windows shows no error window for them; the agent still sees the error.</summary>
    public static void HideCrashDialogs() => SetErrorMode(0x0001 | 0x0002); // SEM_FAILCRITICALERRORS, SEM_NOGPFAULTERRORBOX
    [DllImport("kernel32.dll")] static extern uint SetErrorMode(uint mode);

    static bool _awake;
    /// <summary>Stops Windows from going to sleep by itself; the screen may still turn off. Always call it from the same thread, which holds the request.</summary>
    public static void KeepAwake(bool on)
    {
        if (on == _awake) return;
        _awake = on;
        SetThreadExecutionState(on ? 0x80000001 : 0x80000000); // ES_CONTINUOUS, with ES_SYSTEM_REQUIRED
    }
    [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

    /// <summary>Shows a number on a window's taskbar button, or removes it with 0.</summary>
    public static void Badge(IntPtr window, int count, int size)
    {
        var list = (ITaskbarList3)new TaskbarList();
        list.HrInit();
        if (count <= 0) { list.SetOverlayIcon(window, IntPtr.Zero, null); return; }
        var text = count > 99 ? "99+" : count.ToString();
        using var bitmap = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var red = new SolidBrush(Color.FromArgb(0xD9, 0x2D, 0x20));
            g.FillEllipse(red, 0, 0, size - 1, size - 1);
            using var font = new Font("Segoe UI", size * (text.Length switch { 1 => .72f, 2 => .58f, _ => .42f }), FontStyle.Bold, GraphicsUnit.Pixel);
            using var middle = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            g.DrawString(text, font, Brushes.White, new RectangleF(0, 0, size, size), middle);
        }
        var icon = bitmap.GetHicon();
        try { list.SetOverlayIcon(window, icon, text); }
        finally { DestroyIcon(icon); }
    }
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")] class TaskbarList;
    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList3
    {
        void HrInit(); void AddTab(IntPtr h); void DeleteTab(IntPtr h); void ActivateTab(IntPtr h); void SetActiveAlt(IntPtr h);
        void MarkFullscreenWindow(IntPtr h, bool on);
        void SetProgressValue(IntPtr h, ulong done, ulong total); void SetProgressState(IntPtr h, int state);
        void RegisterTab(IntPtr tab, IntPtr h); void UnregisterTab(IntPtr tab); void SetTabOrder(IntPtr tab, IntPtr before); void SetTabActive(IntPtr tab, IntPtr h, uint reserved);
        void ThumbBarAddButtons(IntPtr h, uint n, IntPtr buttons); void ThumbBarUpdateButtons(IntPtr h, uint n, IntPtr buttons); void ThumbBarSetImageList(IntPtr h, IntPtr images);
        void SetOverlayIcon(IntPtr h, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string? description);
    }

    /// <summary>Hands the right to come to the front, which this just started program has, to the one that is already open.</summary>
    public static void LetOthersRaise() => AllowSetForegroundWindow(-1);

    public static void Raise(IntPtr h)
    {
        if (h == IntPtr.Zero || GetForegroundWindow() == h) return;
        if (IsIconic(h)) ShowWindow(h, 9);
        // Only a thread that shares input with the window in front may hand the front over.
        var me = GetCurrentThreadId();
        var other = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var joined = other != 0 && other != me && AttachThreadInput(me, other, true);
        try { BringWindowToTop(h); SetForegroundWindow(h); }
        finally { if (joined) AttachThreadInput(me, other, false); }
    }

    /// <summary>Remembers the default browser's windows. Call the result when a page is being opened: it raises the window that shows it.</summary>
    public static Action WatchBrowser()
    {
        var exe = DefaultBrowser();
        if (exe is null) return () => { };
        return Watch(w => string.Equals(Exe(w), exe, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The same for File Explorer.</summary>
    public static Action WatchExplorer() => Watch(w => Class(w) == "CabinetWClass");

    static Action Watch(Func<IntPtr, bool> match)
    {
        List<Window> Now() => List(match).Where(w => !IsApp(w.Title)).ToList();
        var before = Now().ToDictionary(w => w.Handle, w => w.Title);
        return () => _ = Task.Run(async () =>
        {
            for (var i = 0; i < 40; i++)
            {
                if (Now().Find(w => !before.TryGetValue(w.Handle, out var t) || t != w.Title) is { } changed) { Raise(changed.Handle); return; }
                await Task.Delay(150);
            }
            if (Now() is [var top, ..]) Raise(top.Handle);
        });
    }

    /// <summary>Raises the first dialog of this process as soon as it is on screen.</summary>
    public static void RaiseDialog() => _ = Task.Run(async () =>
    {
        for (var i = 0; i < 300; i++)
        {
            await Task.Delay(50);
            var mine = List(w => Class(w) == "#32770" && GetWindowThreadProcessId(w, out var pid) != 0 && pid == Environment.ProcessId);
            if (mine is [var d, ..]) { Raise(d.Handle); return; }
        }
    });

    /// <summary>Raises the main window of a program that has just been started or already runs.</summary>
    public static void RaiseProcess(int pid) => _ = Task.Run(async () =>
    {
        for (var i = 0; i < 100; i++)
        {
            if (List(w => GetWindowThreadProcessId(w, out var owner) != 0 && owner == pid) is [var w, ..]) { Raise(w.Handle); return; }
            await Task.Delay(100);
        }
    });

    /// <summary>Visible top-level windows with a title, front to back.</summary>
    static List<Window> List(Func<IntPtr, bool> match)
    {
        var all = new List<Window>();
        EnumWindows((h, _) => { if (IsWindowVisible(h) && Title(h) is { Length: > 0 } t && match(h)) all.Add(new(h, t)); return true; }, IntPtr.Zero);
        return all;
    }

    static string Title(IntPtr h) { var s = new StringBuilder(512); GetWindowText(h, s, s.Capacity); return s.ToString(); }
    static string Class(IntPtr h) { var s = new StringBuilder(128); GetClassName(h, s, s.Capacity); return s.ToString(); }
    static string? Exe(IntPtr h)
    {
        GetWindowThreadProcessId(h, out var pid);
        try { using var p = Process.GetProcessById((int)pid); return p.MainModule?.FileName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }
    static string? DefaultBrowser()
    {
        var size = 1024u;
        var s = new StringBuilder((int)size);
        return AssocQueryString(0, 2, "https", "open", s, ref size) == 0 && s.Length > 0 ? s.ToString() : null;
    }

    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int AssocQueryString(int flags, int str, string assoc, string? extra, StringBuilder o, ref uint size);
}
