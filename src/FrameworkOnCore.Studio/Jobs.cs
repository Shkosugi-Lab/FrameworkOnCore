using System.Collections.Concurrent;
using System.Diagnostics;
using FrameworkOnCore.Analysis;

namespace FrameworkOnCore.Studio;

/// <summary>
/// The background jobs of one kind (analyses, conversions, the runs of the original or the converted application,
/// containers), by analysis id: at most one per id, each with its own cancellation, run on the thread pool. The job
/// itself sets its states and writes its log; this only knows whether it runs and stops it. A job is "running" from
/// Start until its work has returned (its own finally blocks included), so a second one of the same id is refused
/// until then.
/// </summary>
public sealed class BackgroundJobs
{
    readonly ConcurrentDictionary<string, CancellationTokenSource> running = new(StringComparer.Ordinal);

    public bool IsRunning(string id) => running.ContainsKey(id);

    /// <summary>No job of this kind runs.</summary>
    public bool IsEmpty => running.IsEmpty;

    /// <summary>The job of the id runs and was asked to stop (it is still ending).</summary>
    public bool IsCancelled(string id) => running.TryGetValue(id, out var cancel) && cancel.IsCancellationRequested;

    /// <summary>
    /// Runs <paramref name="work"/> in the background with a cancellation of its own. One of the id that still runs:
    /// InvalidOperationException with <paramref name="busy"/>, nothing started (callers check IsRunning first, to refuse
    /// before they prepare anything; this catches two requests at once).
    /// </summary>
    public void Start(string id, Func<CancellationToken, Task> work, string busy)
    {
        var cancel = new CancellationTokenSource();
        if (!running.TryAdd(id, cancel)) throw new InvalidOperationException(busy);
        _ = Task.Run(async () =>
        {
            try { await work(cancel.Token); }
            finally { running.TryRemove(id, out _); }
        });
    }

    /// <summary>Asks the job of the id to stop; false when none runs.</summary>
    public bool Cancel(string id)
    {
        if (!running.TryGetValue(id, out var cancel)) return false;
        cancel.Cancel();
        return true;
    }

    /// <summary>Asks the job of the id to stop and waits (10 seconds at most) for it to end.</summary>
    public void CancelAndWait(string id)
    {
        Cancel(id);
        for (var i = 0; i < 100 && running.ContainsKey(id); i++) Thread.Sleep(100);
    }

    /// <summary>Waits (10 seconds at most) for every job of this kind to end (Studio stops).</summary>
    public void WaitAll()
    {
        for (var i = 0; i < 100 && !running.IsEmpty; i++) Thread.Sleep(100);
    }
}

/// <summary>
/// The processes Studio starts (the converter, IIS Express, appcmd, the converted application, docker): their output
/// and errors read together, line by line, as they come (ProcessOutput: read one after the other, a process that
/// fills the other pipe waits for ever), and the long-running ones end with Studio.
/// </summary>
public static class ChildProcess
{
    /// <summary>The command as the log shows it ("&gt; dotnet a b"): the file's name, an argument with a space quoted.</summary>
    public static string Describe(ProcessStartInfo start) =>
        "> " + Path.GetFileName(start.FileName) + " " + string.Join(' ', start.ArgumentList.Select(a => a.Contains(' ') ? $"\"{a}\"" : a)) + start.Arguments;

    /// <summary>
    /// Starts the process with its output and errors redirected, each line to <paramref name="line"/>;
    /// <paramref name="reading"/> ends when both have ended. It ends with Studio (EndWithStudio).
    /// </summary>
    public static Process Start(ProcessStartInfo start, Action<string> line, out Task reading)
    {
        start.UseShellExecute = false;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        var process = new Process { StartInfo = start };
        process.Start();
        EndWithStudio(process);
        reading = ProcessOutput.ReadLines(process, line);
        return process;
    }

    /// <summary>
    /// Runs the process to its end, each line of its output and errors to <paramref name="line"/>: its exit code. When
    /// cancelled, it is killed with what it started (the builds the converter runs), waited for, and the cancellation
    /// thrown.
    /// </summary>
    public static async Task<int> RunAsync(ProcessStartInfo start, Action<string> line, CancellationToken cancel)
    {
        using var process = Start(start, line, out var reading);
        try { await process.WaitForExitAsync(cancel); }
        catch (OperationCanceledException)
        {
            Kill(process);
            await process.WaitForExitAsync();
            throw;
        }
        finally { await reading; }
        return process.ExitCode;
    }

    /// <summary>Runs a short command to its end: its exit code, output and errors, whole (not tied to Studio's end).</summary>
    public static (int Exit, string Output, string Error) Capture(ProcessStartInfo start)
    {
        start.UseShellExecute = false;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        using var process = Process.Start(start)!;
        var (output, error) = ProcessOutput.ReadAll(process);
        process.WaitForExit();
        return (process.ExitCode, output, error);
    }

    /// <summary>Kills the process and what it started, if it still runs.</summary>
    public static void Kill(Process? process)
    {
        try { if (process is { HasExited: false }) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
    }

    /// <summary>
    /// The process ends with Studio, however Studio ends (killed too: its stopping is not run then): on Windows it is put
    /// in a job that kills what is in it when Studio's handle closes (the processes it starts then, the worker of a
    /// converted application, are in it too).
    /// </summary>
    internal static void EndWithStudio(Process process)
    {
        if (!OperatingSystem.IsWindows()) return;
        try { Job.Value?.Add(process); }
        catch (InvalidOperationException) { }  // ended already
    }

    static readonly Lazy<KillOnCloseJob?> Job = new(KillOnCloseJob.Create);

    sealed class KillOnCloseJob(IntPtr handle)
    {
        public static KillOnCloseJob? Create()
        {
            var job = CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero) return null;
            var limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION { BasicLimitInformation = { LimitFlags = 0x2000 } };  // KILL_ON_JOB_CLOSE
            var size = System.Runtime.InteropServices.Marshal.SizeOf(limits);
            var memory = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
            try
            {
                System.Runtime.InteropServices.Marshal.StructureToPtr(limits, memory, false);
                return SetInformationJobObject(job, 9, memory, (uint)size) ? new KillOnCloseJob(job) : null;  // ExtendedLimitInformation
            }
            finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(memory); }
        }

        public void Add(Process process) => AssignProcessToJobObject(handle, process.Handle);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    }
}
