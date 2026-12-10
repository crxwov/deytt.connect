using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DeyttConnect.Windows.Service;

/// <summary>
/// Owns a Job Object whose close terminates the engine process assigned to it.
/// Call this for a newly started engine process and retain the returned instance
/// for as long as that process is owned by the service.
/// </summary>
internal sealed class EngineProcessLifetime : IDisposable
{
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int JobObjectExtendedLimitInformationClass = 9;
    private const int JobObjectBasicAccountingInformationClass = 1;
    private const uint TerminationExitCode = 1;
    private const int SigTerm = 15;
    private const int GracefulShutdownMilliseconds = 2_000;
    private SafeJobHandle? _job;
    private Process? _process;

    private EngineProcessLifetime(SafeJobHandle? job, Process? process = null)
    {
        _job = job;
        _process = process;
    }

    public static EngineProcessLifetime Attach(Process process)
    {
        ArgumentNullException.ThrowIfNull(process);
        if (!OperatingSystem.IsWindows())
            return new EngineProcessLifetime(null, process);

        SafeJobHandle? job = null;
        try
        {
            job = CreateJobObject(IntPtr.Zero, null);
            if (job.IsInvalid)
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create an engine process job.");

            var limits = new JobObjectExtendedLimitInformation
            {
                BasicLimitInformation = new JobObjectBasicLimitInformation
                {
                    LimitFlags = JobObjectLimitKillOnJobClose,
                },
            };
            if (!SetInformationJobObject(job, JobObjectExtendedLimitInformationClass, ref limits,
                    checked((uint)Marshal.SizeOf<JobObjectExtendedLimitInformation>())))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not configure the engine process job.");

            if (process.HasExited)
                throw new InvalidOperationException("The VPN engine exited before its lifetime was assigned.");
            if (!AssignProcessToJobObject(job, process.SafeHandle))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not attach the VPN engine to its job.");

            return new EngineProcessLifetime(job, process);
        }
        catch
        {
            job?.Dispose();
            throw;
        }
    }

    public bool TerminateAndWait(TimeSpan timeout)
    {
        var process = _process;
        var job = _job;
        var elapsed = Stopwatch.StartNew();
        if (job is null)
        {
            if (process is null) return true;
            // sing-box removes Linux policy routing rules during an orderly shutdown.
            if (OperatingSystem.IsLinux() && !process.HasExited && SendSignal(process.Id, SigTerm) == 0 &&
                process.WaitForExit(Math.Min(GracefulShutdownMilliseconds, RemainingMilliseconds(timeout, elapsed))))
            {
                _process = null;
                return true;
            }
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (process.HasExited) { }
            if (!process.WaitForExit(RemainingMilliseconds(timeout, elapsed))) return false;
            _process = null;
            return true;
        }

        if (GetActiveProcessCount(job) != 0 && !TerminateJobObject(job, TerminationExitCode))
        {
            var error = Marshal.GetLastWin32Error();
            if (GetActiveProcessCount(job) != 0)
                throw new Win32Exception(error, "Could not terminate the local bypass process job.");
        }
        while (GetActiveProcessCount(job) != 0)
        {
            var remaining = timeout - elapsed.Elapsed;
            if (remaining <= TimeSpan.Zero) return false;
            Thread.Sleep((int)Math.Min(10, Math.Max(1, remaining.TotalMilliseconds)));
        }
        if (process is not null && !process.WaitForExit(RemainingMilliseconds(timeout, elapsed)))
            return false;

        _job = null;
        job.Dispose();
        _process = null;
        return true;
    }

    private static int RemainingMilliseconds(TimeSpan timeout, Stopwatch elapsed) =>
        (int)Math.Clamp(Math.Ceiling((timeout - elapsed.Elapsed).TotalMilliseconds), 0, int.MaxValue);

    [DllImport("libc", EntryPoint = "kill")]
    private static extern int SendSignal(int pid, int signal);

    private static uint GetActiveProcessCount(SafeJobHandle job)
    {
        var accounting = new JobObjectBasicAccountingInformation();
        if (!QueryInformationJobObject(job, JobObjectBasicAccountingInformationClass, ref accounting,
                (uint)Marshal.SizeOf<JobObjectBasicAccountingInformation>(), out _))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not query the local bypass process job.");
        return accounting.ActiveProcesses;
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref _job, null)?.Dispose();
        if (_process is { HasExited: false } p)
        {
            try { p.Kill(); } catch { }
        }
        _process = null;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateJobObjectW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeJobHandle CreateJobObject(IntPtr jobAttributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(SafeJobHandle job, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(SafeJobHandle job, int informationClass,
        ref JobObjectBasicAccountingInformation information, uint informationLength, out uint returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(SafeJobHandle job, int informationClass,
        ref JobObjectExtendedLimitInformation information, uint informationLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeJobHandle job, SafeProcessHandle process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicAccountingInformation
    {
        public long TotalUserTime;
        public long TotalKernelTime;
        public long ThisPeriodTotalUserTime;
        public long ThisPeriodTotalKernelTime;
        public uint TotalPageFaultCount;
        public uint TotalProcesses;
        public uint ActiveProcesses;
        public uint TotalTerminatedProcesses;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    private sealed class SafeJobHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }
}
