// File: BrowserProcessJob.cs
// Process containment (BE-C41, threat T36): the driver and every browser process must die with the Runner, so an orphaned, logged-in browser never outlives it. On
// Windows the Runner process is placed in a Job Object with KILL_ON_JOB_CLOSE the first time the engine starts a driver; every child (the Playwright driver, each
// Chromium and its helpers) is born inside the job, and when the Runner process ends for ANY reason (including Process.Kill) the last handle to the job closes and the
// operating system kills the whole tree. The handle is held for the life of the process and never closed by code. Nested jobs are supported from Windows 8, so a test
// host or a service wrapper that already has a job is fine. Per-session memory limits (BE-C44) are part 2. On Linux the container (and a reaper init) is the containment
// mechanism; this class does nothing there and says so in IsActive.

using System.Runtime.InteropServices;

namespace AgentPlatform.BrowserEngine.Playwright;

/// <summary>Keeps the driver and browser processes inside a kill-on-close job object.</summary>
public static class BrowserProcessJob
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x2000;
    private static readonly object Gate = new();
    private static IntPtr _job;
    private static bool _attempted;

    /// <summary>True when the current process is inside the kill-on-close job.</summary>
    public static bool IsActive => _job != IntPtr.Zero;

    /// <summary>Creates the job and assigns the current process to it, once. Never throws; failure leaves containment inactive (the caller reads <see cref="IsActive"/>).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Do nothing off Windows, and only try once per process.
    /// 2. Create an unnamed job object and set KILL_ON_JOB_CLOSE on it.
    /// 3. Assign the current process to the job; if that fails (a job that forbids nesting) close the handle and stay inactive.
    /// </remarks>
    public static void EnsureStarted()
    {
        lock (Gate)
        {
            if (_attempted)
            {
                return;
            }

            _attempted = true;
            if (!OperatingSystem.IsWindows())
            {
                return;
            }

            try
            {
                var job = CreateJobObject(IntPtr.Zero, null);
                if (job == IntPtr.Zero)
                {
                    return;
                }

                var info = new JobObjectExtendedLimitInformationStruct();
                info.BasicLimitInformation.LimitFlags = JobObjectLimitKillOnJobClose;
                var length = Marshal.SizeOf<JobObjectExtendedLimitInformationStruct>();
                var pointer = Marshal.AllocHGlobal(length);
                try
                {
                    Marshal.StructureToPtr(info, pointer, false);
                    if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, pointer, (uint)length) || !AssignProcessToJobObject(job, GetCurrentProcess()))
                    {
                        CloseHandle(job);
                        return;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(pointer);
                }

                _job = job;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or MarshalDirectiveException)
            {
                _job = IntPtr.Zero;
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformationStruct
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
    private struct IoCountersStruct
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformationStruct
    {
        public JobObjectBasicLimitInformationStruct BasicLimitInformation;
        public IoCountersStruct IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateJobObject(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
