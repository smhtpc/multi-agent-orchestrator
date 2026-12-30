using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace Orchestrator.Core;

public record TerminalView(string Id, string ProjectId, string Title, bool Agent, bool Running, int? Code, bool Ended, string? Ask);

/// <summary>The terminals of the app. The user types into them, and agents can open them. What is typed is passed on and never kept.</summary>
public sealed class Terminals(Hub ui)
{
    const int Most = 12;
    readonly List<Terminal> _all = [];

    public List<TerminalView> All { get { lock (_all) return [.. _all.Select(t => t.View)]; } }
    public Terminal? Find(string id) { lock (_all) return _all.Find(t => t.Id == id); }
    void Changed() => ui.Publish(new { type = "terminals", terminals = All });

    /// <param name="command">Runs at once. The shell stays open afterwards.</param>
    public Terminal Open(string projectId, string folder, string? command = null, string? title = null)
    {
        lock (_all)
        {
            if (_all.Count >= Most && _all.Find(t => t.Ended) is { } old) _all.Remove(old);
            if (_all.Count >= Most) throw new UserError(I18n.T("Çok fazla terminal açık. Birini kapatın."));
        }
        var t = new Terminal(projectId, title ?? "PowerShell", command != null);
        t.Output += (at, text) => ui.Publish(new { type = "terminal", id = t.Id, at, text });
        t.Changed += Changed;
        t.Start(folder, command);
        lock (_all) _all.Add(t);
        Changed();
        return t;
    }

    public void Close(string id)
    {
        Terminal? t;
        lock (_all) { t = _all.Find(x => x.Id == id); if (t != null) _all.Remove(t); }
        if (t is null) return;
        t.Close();
        Changed();
    }

    public void CloseAll(string projectId) { foreach (var t in All.Where(t => t.ProjectId == projectId)) Close(t.Id); }

    /// <summary>Shows a terminal to the user together with what they are to do in it. Null ends that.</summary>
    public void Ask(Terminal t, string? what)
    {
        t.Request = what;
        Changed();
        if (what != null) ui.Publish(new { type = "terminal.ask", id = t.Id, projectId = t.ProjectId });
    }
}

/// <summary>PowerShell in a pseudo console of Windows, so that programs behave in it as in a real terminal window.</summary>
public sealed partial class Terminal(string projectId, string title, bool agent)
{
    const int Kept = 400_000;
    readonly object _gate = new();
    readonly StringBuilder _text = new();
    readonly string _mark = "mao-" + Guid.NewGuid().ToString("N");
    long _total;
    DateTime _last = DateTime.UtcNow;
    string _tail = "";
    IntPtr _console;
    FileStream? _in;
    Process? _process;
    TaskCompletionSource? _entered;

    public string Id { get; } = Guid.NewGuid().ToString("N")[..12];
    public string ProjectId => projectId;
    public string? Request { get; set; }
    /// <summary>True while the command it was opened with has not finished.</summary>
    public bool Running { get; private set; }
    public int? Code { get; private set; }
    public bool Ended { get; private set; }
    public TerminalView View => new(Id, projectId, title, agent, Running && !Ended, Code, Ended, Request);
    public event Action<long, string>? Output;
    public event Action? Changed;

    /// <summary>What was shown so far, and how much was shown in total, so that a view can go on from there.</summary>
    public (string Text, long At) Shown { get { lock (_gate) return (_text.ToString(), _total); } }

    internal void Start(string folder, string? command)
    {
        Running = command != null;
        List<string> args = ["-NoLogo"];
        if (command != null)
        {
            // The command comes as data, so that a mistake in it is reported like any other. The title tells when it has ended.
            var script = $$"""
                $mao = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('{{Convert.ToBase64String(Encoding.UTF8.GetBytes(command))}}'))
                Write-Host "> $mao" -ForegroundColor DarkGray
                $global:LASTEXITCODE = 0; $maoCode = 1
                try { . ([scriptblock]::Create($mao)); $maoCode = if ($?) { 0 } elseif ($LASTEXITCODE) { $LASTEXITCODE } else { 1 }; if ($LASTEXITCODE) { $maoCode = $LASTEXITCODE } }
                catch { Write-Host $_ -ForegroundColor Red }
                finally { $Host.UI.RawUI.WindowTitle = "{{_mark}}:$maoCode;" }
                """;
            args.AddRange(["-NoExit", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(script))]);
        }
        var shell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        var info = Processes.Info(shell, args, folder);
        // The user's own terminal has all their variables. An agent's has none that belong to another account.
        var env = command is null ? null : string.Concat(info.Environment.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase).Select(e => $"{e.Key}={e.Value}\0")) + "\0";

        SafeFileHandle? inRead = null, inWrite = null, outRead = null, outWrite = null;
        var list = IntPtr.Zero;
        try
        {
            if (!CreatePipe(out inRead, out inWrite, IntPtr.Zero, 0) || !CreatePipe(out outRead, out outWrite, IntPtr.Zero, 0)) throw new Win32Exception();
            Marshal.ThrowExceptionForHR(CreatePseudoConsole(new() { X = 100, Y = 30 }, inRead, outWrite, 0, out _console));
            nint size = 0;
            InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size);
            list = Marshal.AllocHGlobal(size);
            if (!InitializeProcThreadAttributeList(list, 1, 0, ref size) || !UpdateProcThreadAttribute(list, 0, 0x20016, _console, IntPtr.Size, IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();
            var start = new StartupInfoEx { Info = new() { cb = Marshal.SizeOf<StartupInfoEx>(), dwFlags = 0x100 }, Attributes = list }; // USESTDHANDLES without handles: only the console counts.
            var line = new StringBuilder($"\"{shell}\" {string.Join(' ', args)}");
            // Suspended, until it belongs to the job that ends with the app.
            if (!CreateProcess(null, line, IntPtr.Zero, IntPtr.Zero, false, 0x80000 | 0x400 | 0x4, env, folder, ref start, out var made)) throw new Win32Exception();
            try { _process = Process.GetProcessById(made.Id); Processes.Adopt(_process); ResumeThread(made.Thread); }
            finally { CloseHandle(made.Thread); CloseHandle(made.Process); }
            _in = new FileStream(inWrite, FileAccess.Write, 1); inWrite = null;
            var output = new FileStream(outRead, FileAccess.Read, 1); outRead = null;
            _ = Task.Factory.StartNew(() => Read(output), TaskCreationOptions.LongRunning);
            _ = _process.WaitForExitAsync().ContinueWith(_ => CloseConsole());
        }
        catch { CloseConsole(); throw; }
        finally
        {
            foreach (var h in new[] { inRead, inWrite, outRead, outWrite }) h?.Dispose();
            if (list != IntPtr.Zero) { DeleteProcThreadAttributeList(list); Marshal.FreeHGlobal(list); }
        }
    }

    void Read(FileStream from)
    {
        var decoder = Encoding.UTF8.GetDecoder();
        var (bytes, chars) = (new byte[32768], new char[32768]);
        try
        {
            using (from)
                while (from.Read(bytes, 0, bytes.Length) is > 0 and var n)
                {
                    if (decoder.GetChars(bytes, 0, n, chars, 0) is > 0 and var c) Add(new string(chars, 0, c));
                    // A program that floods the terminal must not flood the window.
                    if (n > 4000) Thread.Sleep(15);
                }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        Ended = true; Running = false;
        Changed?.Invoke();
    }

    void Add(string text)
    {
        lock (_gate)
        {
            _text.Append(text);
            if (_text.Length > Kept)
            {
                // Begin at a line, so that no control sequence is cut in two.
                var cut = _text.Length - Kept / 2;
                while (cut < _text.Length && _text[cut] != '\n') cut++;
                _text.Remove(0, Math.Min(cut + 1, _text.Length));
            }
            _total += text.Length;
            _last = DateTime.UtcNow;
            Output?.Invoke(_total, text);
        }
        if (!Running) return;
        _tail += text;
        var at = _tail.IndexOf(_mark + ":", StringComparison.Ordinal);
        if (at < 0 || _tail.IndexOf(';', at) is not (>= 0 and var end)) { if (at < 0 && _tail.Length > 100) _tail = _tail[^100..]; return; }
        Code = int.TryParse(_tail[(at + _mark.Length + 1)..end], out var code) ? code : 1;
        Running = false;
        Changed?.Invoke();
    }

    /// <summary>Passes keys on. They are neither kept nor logged: they may be a password.</summary>
    public void Type(string keys, bool user)
    {
        if (_in is not { } to || Ended) return;
        lock (to) { try { to.Write(Encoding.UTF8.GetBytes(keys)); to.Flush(); } catch (Exception e) when (e is IOException or ObjectDisposedException) { return; } }
        if (user && keys.Contains('\r')) _entered?.TrySetResult();
    }

    /// <summary>Ends when the user next presses Enter in this terminal.</summary>
    public Task EnteredAsync() => (_entered = new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;

    public void Resize(int columns, int rows)
    {
        lock (_gate) if (_console != IntPtr.Zero) ResizePseudoConsole(_console, new() { X = (short)Math.Clamp(columns, 20, 500), Y = (short)Math.Clamp(rows, 5, 300) });
    }

    /// <summary>Waits until the command has ended or asks something, but not longer than the given time.</summary>
    public async Task SettleAsync(TimeSpan most, CancellationToken ct)
    {
        var until = DateTime.UtcNow + most;
        bool Still(double seconds) { lock (_gate) return DateTime.UtcNow - _last > TimeSpan.FromSeconds(seconds); }
        while (DateTime.UtcNow < until && !Ended && !(Running ? Still(1.5) && Waits() : Still(0.5))) await Task.Delay(100, ct);
    }

    /// <summary>True when the last line looks like a question to whoever sits at the terminal.</summary>
    bool Waits()
    {
        var text = Shown.Text;
        return Question().IsMatch(Plain(text[^Math.Min(text.Length, 4000)..]).TrimEnd('\n'));
    }

    public void Close()
    {
        if (_process is { } p) Processes.Kill(p);
        CloseConsole();
    }

    void CloseConsole()
    {
        IntPtr c;
        lock (_gate) (c, _console) = (_console, IntPtr.Zero);
        // On older Windows this waits until everything has been read.
        if (c != IntPtr.Zero) Task.Run(() => { ClosePseudoConsole(c); _in?.Dispose(); });
    }

    /// <summary>The output as an agent reads it: without colours, and with moves of the cursor turned into lines and spaces.</summary>
    public static string Plain(string raw)
    {
        raw = Titles().Replace(raw, "");
        raw = Forward().Replace(raw, m => new string(' ', Math.Min(200, int.TryParse(m.Groups[1].Value, out var n) ? n : 1)));
        raw = Jump().Replace(raw, "\n");
        raw = Codes().Replace(raw, "").Replace("\r\n", "\n");
        var lines = raw.Split('\n').Select(l =>
        {
            // A progress bar writes over itself: the last state counts.
            l = l.TrimEnd('\r');
            return new string([.. l[(l.LastIndexOf('\r') + 1)..].Where(c => c is '\t' or >= ' ')]).TrimEnd();
        });
        return Blank().Replace(string.Join('\n', lines), "\n\n").TrimStart('\n');
    }

    [GeneratedRegex(@"\x1b\][^\x07\x1b]*(?:\x07|\x1b\\)")] private static partial Regex Titles();
    [GeneratedRegex(@"\x1b\[(\d*)C")] private static partial Regex Forward();
    [GeneratedRegex(@"\x1b\[[\d;]*H")] private static partial Regex Jump();
    [GeneratedRegex(@"\x1b\[[0-?]*[ -/]*[@-~]|\x1b[@-Z\\-_=>]")] private static partial Regex Codes();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex Blank();
    [GeneratedRegex(@"[:?>\])]\s*$")] private static partial Regex Question();

    [StructLayout(LayoutKind.Sequential)] struct Coord { public short X, Y; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct StartupInfo
    {
        public int cb; public IntPtr lpReserved, lpDesktop, lpTitle; public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)] struct StartupInfoEx { public StartupInfo Info; public IntPtr Attributes; }
    [StructLayout(LayoutKind.Sequential)] struct Made { public IntPtr Process, Thread; public int Id, ThreadId; }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);
    [DllImport("kernel32.dll")] static extern int CreatePseudoConsole(Coord size, SafeFileHandle input, SafeFileHandle output, uint flags, out IntPtr console);
    [DllImport("kernel32.dll")] static extern int ResizePseudoConsole(IntPtr console, Coord size);
    [DllImport("kernel32.dll")] static extern void ClosePseudoConsole(IntPtr console);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref nint size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, nint attribute, IntPtr value, nint size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")] static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcess(string? app, StringBuilder line, IntPtr a, IntPtr b, bool inherit, uint flags, string? env, string folder, ref StartupInfoEx start, out Made made);
    [DllImport("kernel32.dll")] static extern uint ResumeThread(IntPtr thread);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
}
