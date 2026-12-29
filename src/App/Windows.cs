using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Orchestrator.App;

/// <summary>Brings windows to the front. The interface runs in a browser process, so Windows treats this app as a background
/// program and opens everything it starts behind the window in use.</summary>
static class Windows
{
    record Window(IntPtr Handle, string Title);

    /// <summary>The app's own window, or zero.</summary>
    public static IntPtr App()
    {
        var front = GetForegroundWindow();
        if (IsApp(Title(front))) return front;
        return List(_ => true).Find(w => IsApp(w.Title))?.Handle ?? IntPtr.Zero;
    }

    static bool IsApp(string title) => title is "Multi-Agent Orchestrator" or "Multi-Agent Orchestrator (demo)";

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

    /// <summary>The browser that runs with this profile folder, whoever started it. Chromium names a hidden window after the folder to find it again.</summary>
    static Process? ProfileBrowser(string profile)
    {
        var h = FindWindowEx(new IntPtr(-3), IntPtr.Zero, "Chrome_MessageWindow", profile); // -3: message-only windows.
        if (h == IntPtr.Zero || GetWindowThreadProcessId(h, out var pid) == 0) return null;
        try { return Process.GetProcessById((int)pid); }
        catch (ArgumentException) { return null; }
    }

    /// <summary>Closes every window of the browser with this profile and waits until it has ended.</summary>
    public static void CloseProfile(string profile)
    {
        using var p = ProfileBrowser(profile);
        if (p is null) return;
        EnumWindows((h, _) => { if (IsWindowVisible(h) && GetWindowThreadProcessId(h, out var pid) != 0 && pid == p.Id) PostMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero); return true; }, IntPtr.Zero); // WM_CLOSE
        // A closed browser still saves its profile for a moment.
        if (!p.WaitForExit(4000)) Core.Processes.Kill(p);
    }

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
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int AssocQueryString(int flags, int str, string assoc, string? extra, StringBuilder o, ref uint size);
}
