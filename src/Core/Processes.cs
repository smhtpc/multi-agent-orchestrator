using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Orchestrator.Core;

/// <summary>Starts CLI processes. All of them belong to one job object, so none outlives the app.</summary>
public static class Processes
{
    // Variables that would override the chosen account's login, or make the CLI believe it runs inside another agent.
    static readonly string[] Drop =
        ["ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "CLAUDECODE", "CLAUDE_CONFIG_DIR", "CLAUDE_PID", "CLAUDE_EFFORT",
         "OPENAI_API_KEY", "OPENAI_BASE_URL", "GIT_DIR", "GIT_WORK_TREE", "GIT_INDEX_FILE"];
    static readonly string[] DropPrefixes = ["CLAUDE_CODE_", "CLAUDE_AGENT_SDK_", "CODEX_"];
    static readonly string[] Keep = ["CLAUDE_CODE_GIT_BASH_PATH"];

    public static ProcessStartInfo Info(string exe, IEnumerable<string> args, string cwd, IDictionary<string, string>? env = null, bool window = false)
    {
        var psi = new ProcessStartInfo(exe) { WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = !window };
        foreach (var a in args) psi.ArgumentList.Add(a);
        if (!window)
        {
            psi.RedirectStandardInput = psi.RedirectStandardOutput = psi.RedirectStandardError = true;
            psi.StandardInputEncoding = new UTF8Encoding(false);
            psi.StandardOutputEncoding = psi.StandardErrorEncoding = Encoding.UTF8;
        }
        foreach (var k in psi.Environment.Keys.ToList())
            if (!Keep.Contains(k, StringComparer.OrdinalIgnoreCase) &&
                (Drop.Contains(k, StringComparer.OrdinalIgnoreCase) || DropPrefixes.Any(p => k.StartsWith(p, StringComparison.OrdinalIgnoreCase))))
                psi.Environment.Remove(k);
        foreach (var (k, v) in env ?? new Dictionary<string, string>()) psi.Environment[k] = v;
        return psi;
    }

    /// <summary>A new process inherits every inheritable handle, so one that is meant for a single process is created and passed on under this lock.</summary>
    public static readonly object StartLock = new();

    public static Process Start(ProcessStartInfo psi)
    {
        Process p;
        lock (StartLock) p = Process.Start(psi) ?? throw new InvalidOperationException(I18n.T("İşlem başlatılamadı:") + " " + psi.FileName);
        Job.Add(p);
        return p;
    }

    /// <summary>Takes in a process that was started another way.</summary>
    internal static void Adopt(Process p) => Job.Add(p);

    public static void Kill(Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or AggregateException) { }
    }

    /// <summary>Runs to completion, handing over each stdout line. Cancellation kills the process tree.
    /// With <paramref name="keepOpen"/>, stdin stays open after the input and the caller closes it.</summary>
    public static async Task<(int Code, string Error)> RunAsync(ProcessStartInfo psi, string? input, Action<string> onLine, CancellationToken ct, Action<StreamWriter>? keepOpen = null, Action<Process>? started = null)
    {
        ct.ThrowIfCancellationRequested();
        using var p = Start(psi);
        started?.Invoke(p);
        using var reg = ct.Register(() => Kill(p));
        var err = new StringBuilder();
        var errTask = Task.Run(async () =>
        {
            while (await p.StandardError.ReadLineAsync() is { } l) if (err.Length < 8000) err.AppendLine(l);
        }, CancellationToken.None);
        var inTask = Task.Run(async () =>
        {
            try { if (input != null) await p.StandardInput.WriteAsync(input); if (keepOpen is null) p.StandardInput.Close(); else { await p.StandardInput.FlushAsync(); keepOpen(p.StandardInput); } }
            catch (IOException) { } // The process ended before reading its input; its exit code tells why.
        }, CancellationToken.None);
        while (await p.StandardOutput.ReadLineAsync(CancellationToken.None) is { } line) onLine(line);
        await Task.WhenAll(errTask, inTask);
        await p.WaitForExitAsync(CancellationToken.None);
        ct.ThrowIfCancellationRequested();
        return (p.ExitCode, err.ToString().Trim());
    }

    public static async Task<(int Code, string Output, string Error)> CaptureAsync(ProcessStartInfo psi, string? input, TimeSpan timeout, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var sb = new StringBuilder();
        try
        {
            var (code, err) = await RunAsync(psi, input, l => sb.AppendLine(l), cts.Token);
            return (code, sb.ToString(), err);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException(Path.GetFileName(psi.FileName) + " " + I18n.T("zamanında yanıt vermedi."));
        }
    }

    static class Job
    {
        static readonly IntPtr Handle = Create();

        static IntPtr Create()
        {
            var h = CreateJobObject(IntPtr.Zero, null);
            var info = new ExtendedLimit { Basic = new BasicLimit { LimitFlags = 0x2000 } }; // KILL_ON_JOB_CLOSE
            SetInformationJobObject(h, 9, ref info, (uint)Marshal.SizeOf<ExtendedLimit>());
            return h;
        }
        public static void Add(Process p) { try { AssignProcessToJobObject(Handle, p.Handle); } catch (InvalidOperationException) { } }

        [StructLayout(LayoutKind.Sequential)]
        struct BasicLimit
        {
            public long PerProcessUserTime, PerJobUserTime; public uint LimitFlags; public UIntPtr MinWorkingSet, MaxWorkingSet;
            public uint ActiveProcessLimit; public UIntPtr Affinity; public uint PriorityClass, SchedulingClass;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct ExtendedLimit
        {
            public BasicLimit Basic; public ulong R1, R2, R3, R4, R5, R6; public UIntPtr ProcessMemory, JobMemory, PeakProcess, PeakJob;
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string? name);
        [DllImport("kernel32.dll")] static extern bool SetInformationJobObject(IntPtr h, int cls, ref ExtendedLimit info, uint len);
        [DllImport("kernel32.dll")] static extern bool AssignProcessToJobObject(IntPtr h, IntPtr p);
    }
}
