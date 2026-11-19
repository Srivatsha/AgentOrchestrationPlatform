// File: PdfWorkerJob.cs
// The operating-system resource limit of the PDF worker process, on WINDOWS: a Job object (kernel32, called through P/Invoke; no extra library). One job holds
// exactly one worker and sets:
//   * JOB_OBJECT_LIMIT_PROCESS_MEMORY: the most memory (committed bytes) the worker may use. When the worker asks for more, the allocation FAILS in the OS and
//     the parser dies or throws out-of-memory; the Runner sees a failed parse (PARSE_FAILED or DOCUMENT_TOO_LARGE). The limit is enforced by Windows, not by
//     any code inside the worker. Default 1 GiB, platform maximum 2 GiB, lowered only by configuration;
//   * JOB_OBJECT_LIMIT_ACTIVE_PROCESS = 1: the worker cannot start another process;
//   * JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE: when the job handle is closed (including when the Runner itself dies), the worker is killed by the OS;
//   * JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION: no crash-report dialog is ever shown on a server.
// The worker is put in the job right after it starts and before the Runner sends it a single byte of the document, so the document is never parsed outside it.
// If the job cannot be created or the process cannot be assigned on Windows, the caller fails closed (DOCUMENT_RUNTIME_UNAVAILABLE) instead of running the
// worker without its limits.
//
// LINUX AND MACOS: there is NO equivalent here, and nothing pretends there is. On those systems the worker gets only the managed-heap limit
// (DOTNET_GCHeapHardLimit, set by the caller, which makes an over-large heap throw out-of-memory inside the worker), the process-tree kill at the deadline and
// the cleared environment. Native allocations and child processes are NOT limited by this code there; a container memory limit (cgroup) is the control for
// that and belongs to the deployment. IsSupported tells the caller which case it is in, and it logs it once.

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AgentPlatform.AgentRunner.Pdf.PdfPig;

/// <summary>A Windows Job object that limits one worker process (see the file header).</summary>
internal sealed class PdfWorkerJob : IDisposable
{
    private const int JobObjectExtendedLimitInformation = 9;
    private const uint LimitActiveProcess = 0x8;
    private const uint LimitProcessMemory = 0x100;
    private const uint LimitDieOnUnhandledException = 0x400;
    private const uint LimitKillOnJobClose = 0x2000;

    private IntPtr _handle;

    private PdfWorkerJob(IntPtr handle) => _handle = handle;

    /// <summary>True when this platform has Job objects (Windows).</summary>
    public static bool IsSupported => OperatingSystem.IsWindows();

    /// <summary>Creates a job with the limits and puts the (just started) process in it.</summary>
    /// <param name="process">The worker process, started and not yet sent any input.</param>
    /// <param name="memoryLimitBytes">The per-process memory limit.</param>
    /// <returns>The job, or null when it could not be created or the process could not be assigned (the caller must then kill the process).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Create an unnamed job object.
    /// 2. Set the extended limits: process memory, one active process, kill on close, die on unhandled exception.
    /// 3. Assign the process to the job.
    /// </remarks>
    public static PdfWorkerJob? TryCreateAndAssign(Process process, long memoryLimitBytes)
    {
        if (!IsSupported)
        {
            return null;
        }

        var handle = CreateJobObjectW(IntPtr.Zero, null);
        if (handle == IntPtr.Zero)
        {
            return null;
        }

        var job = new PdfWorkerJob(handle);
        var info = new ExtendedLimitInformation();
        info.Basic.LimitFlags = LimitActiveProcess | LimitProcessMemory | LimitKillOnJobClose | LimitDieOnUnhandledException;
        info.Basic.ActiveProcessLimit = 1;
        info.ProcessMemoryLimit = (UIntPtr)(ulong)memoryLimitBytes;
        var size = Marshal.SizeOf<ExtendedLimitInformation>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(info, buffer, false);
            if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, buffer, (uint)size) || !AssignProcessToJobObject(handle, process.Handle))
            {
                job.Dispose();
                return null;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return job;
    }

    /// <summary>Reads the largest memory (committed bytes) the worker ever used, as the operating system counted it.</summary>
    /// <returns>The peak in bytes, or 0 when it cannot be read.</returns>
    public long PeakProcessMemoryBytes()
    {
        if (_handle == IntPtr.Zero)
        {
            return 0;
        }

        var size = Marshal.SizeOf<ExtendedLimitInformation>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            return QueryInformationJobObject(_handle, JobObjectExtendedLimitInformation, buffer, (uint)size, IntPtr.Zero)
                ? (long)Marshal.PtrToStructure<ExtendedLimitInformation>(buffer).PeakProcessMemoryUsed
                : 0;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    /// <summary>Closes the job handle; the worker, if it is still alive, is killed by the operating system.</summary>
    public void Dispose()
    {
        var handle = Interlocked.Exchange(ref _handle, IntPtr.Zero);
        if (handle != IntPtr.Zero)
        {
            CloseHandle(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimitInformation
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
    private struct ExtendedLimitInformation
    {
        public BasicLimitInformation Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(IntPtr job, int informationClass, IntPtr information, uint informationLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(IntPtr job, int informationClass, IntPtr information, uint informationLength, IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
