// File: PdfWorkerTestKit.cs
// Shared helpers of the tests that start the REAL PDF worker process (build-pdf-document-reading): the fact attribute that skips only where the platform
// genuinely lacks Job objects, the non-parallel xunit collection (these tests measure process counts, process memory and kill timing, so nothing else may
// start workers at the same moment), a recorder of worker start and reaping, a list logger, and a factory for extractors over the real worker or the stand-in.

using System.Collections.Concurrent;
using System.Diagnostics;
using AgentPlatform.AgentRunner.Application.Documents;
using AgentPlatform.AgentRunner.Pdf.PdfPig;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>A fact that runs everywhere except where Windows Job objects do not exist (the worker's OS-level limits are Job objects).</summary>
public sealed class WorkerFactAttribute : FactAttribute
{
    /// <summary>Creates the attribute; the skip reason is set only on a platform without Job objects.</summary>
    public WorkerFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
        {
            Skip = "The PDF worker's operating-system limits (memory, process count) are Windows Job objects; this platform has none.";
        }
    }
}

/// <summary>The non-parallel collection of the process-spawning tests.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PdfWorkerCollection
{
    /// <summary>The collection name.</summary>
    public const string Name = "PdfWorker";
}

/// <summary>Records the workers an extractor started and reaped, and how many were alive at once.</summary>
internal sealed class WorkerRecorder
{
    private readonly object _gate = new();
    private int _alive;

    /// <summary>Process ids of every worker started.</summary>
    public ConcurrentQueue<int> Started { get; } = new();

    /// <summary>Process id and peak memory of every worker confirmed dead.</summary>
    public ConcurrentQueue<(int Pid, long Peak)> Reaped { get; } = new();

    /// <summary>The largest number of workers alive at the same time (between start and confirmed death).</summary>
    public int MaxAlive { get; private set; }

    /// <summary>Notes a start.</summary>
    /// <param name="pid">The process id.</param>
    public void OnStarted(int pid)
    {
        Started.Enqueue(pid);
        lock (_gate)
        {
            _alive++;
            MaxAlive = Math.Max(MaxAlive, _alive);
        }
    }

    /// <summary>Notes a confirmed death.</summary>
    /// <param name="pid">The process id.</param>
    /// <param name="peak">The measured peak memory.</param>
    public void OnReaped(int pid, long peak)
    {
        Reaped.Enqueue((pid, peak));
        lock (_gate)
        {
            _alive--;
        }
    }
}

/// <summary>A logger that keeps every formatted line (and any exception text) for assertions.</summary>
/// <typeparam name="T">The category.</typeparam>
internal sealed class ListLogger<T> : ILogger<T>
{
    /// <summary>Every line logged.</summary>
    public ConcurrentQueue<string> Lines { get; } = new();

    /// <inheritdoc/>
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    /// <inheritdoc/>
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <inheritdoc/>
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
        Lines.Enqueue(logLevel + ": " + formatter(state, exception) + (exception is null ? string.Empty : " | " + exception));
}

/// <summary>Factories and process helpers for the worker tests.</summary>
internal static class WorkerTestKit
{
    /// <summary>The processes the real worker runs as.</summary>
    public const string WorkerProcessName = "AgentPlatform.AgentRunner.Pdf.Worker";

    /// <summary>Path (without extension) of the test-only stand-in worker.</summary>
    public static string FakeWorkerPath => Path.Combine(AppContext.BaseDirectory, "AgentPlatform.AgentRunner.PdfFakeWorker");

    /// <summary>Creates an extractor over the real worker, or over the stand-in in a given mode.</summary>
    /// <param name="slots">Worker slots.</param>
    /// <param name="memoryMiB">The worker memory limit in MiB.</param>
    /// <param name="recorder">Records starts and deaths, or null.</param>
    /// <param name="logger">Receives the extractor's log lines, or null.</param>
    /// <param name="slotWait">The longest wait for a slot, or null for the default.</param>
    /// <param name="fakeMode">When set, the stand-in worker is started in this mode instead of the real worker.</param>
    /// <returns>The extractor (dispose it when done).</returns>
    public static OutOfProcessPdfTextExtractor Create(int slots = 2, int memoryMiB = 1024, WorkerRecorder? recorder = null, ILogger<OutOfProcessPdfTextExtractor>? logger = null, TimeSpan? slotWait = null, string? fakeMode = null) =>
        new(
            new OutOfProcessPdfOptions
            {
                MaxConcurrent = slots,
                MemoryLimitBytes = memoryMiB * 1024L * 1024L,
                SlotWait = slotWait ?? TimeSpan.FromSeconds(5),
                WorkerPath = fakeMode is null ? null : FakeWorkerPath,
                ExtraArguments = fakeMode is null ? Array.Empty<string>() : new[] { fakeMode },
                OnWorkerStarted = recorder is null ? null : recorder.OnStarted,
                OnWorkerReaped = recorder is null ? null : recorder.OnReaped
            },
            logger);

    /// <summary>Tells whether a worker process with this id is still running.</summary>
    /// <param name="pid">The process id.</param>
    /// <returns>True when a process of that id exists, has not exited and is a worker (guards against id reuse).</returns>
    public static bool IsAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited && process.ProcessName.StartsWith("AgentPlatform.AgentRunner.Pdf", StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>Waits (polling with a deadline) until none of the processes is running.</summary>
    /// <param name="pids">The process ids.</param>
    /// <param name="timeout">The longest wait.</param>
    /// <returns>True when all are gone.</returns>
    public static async Task<bool> AllGoneAsync(IEnumerable<int> pids, TimeSpan timeout)
    {
        var ids = pids.ToList();
        var deadline = Stopwatch.StartNew();
        while (deadline.Elapsed < timeout)
        {
            if (!ids.Any(IsAlive))
            {
                return true;
            }

            await Task.Delay(25);
        }

        return !ids.Any(IsAlive);
    }

    /// <summary>Counts the real worker processes running right now on this machine.</summary>
    /// <returns>The count.</returns>
    public static int RunningWorkers()
    {
        var processes = Process.GetProcessesByName(WorkerProcessName);
        try
        {
            return processes.Count(p =>
            {
                try
                {
                    return !p.HasExited;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            });
        }
        finally
        {
            foreach (var process in processes)
            {
                process.Dispose();
            }
        }
    }

    /// <summary>The default limits with a different total timeout.</summary>
    /// <param name="total">The total timeout.</param>
    /// <returns>The limits.</returns>
    public static PdfExtractionLimits LimitsWithTimeout(TimeSpan total) => new DocumentReadingOptions().ToLimits(null, true) with { TotalTimeout = total };
}
