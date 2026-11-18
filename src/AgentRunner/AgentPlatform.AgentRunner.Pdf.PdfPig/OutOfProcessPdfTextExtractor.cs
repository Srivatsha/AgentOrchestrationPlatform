// File: OutOfProcessPdfTextExtractor.cs
// The Runner's implementation of IPdfTextExtractor (build-pdf-document-reading): it never parses a PDF itself. It starts a WORKER PROCESS
// (AgentPlatform.AgentRunner.Pdf.Worker, the only executable that loads the PDF parser), sends it the document and reads back one JSON verdict. The reason is
// containment: a hostile PDF can overflow the parser's stack (no exception can catch that: the process dies), pin CPU cores in a loop (a thread cannot be
// killed) or make the parser allocate gigabytes. Inside the Runner any of those is an outage of every workflow; in a worker process it is one failed read.
//
// WHAT IS ISOLATED, concretely:
//   * the document goes to the worker's STANDARD INPUT; no file is written anywhere (the worker's own working directory is a fresh, random-named, empty
//     directory that is deleted afterwards);
//   * the worker starts with a CLEARED ENVIRONMENT: only a few DOTNET_ runtime settings (workstation GC, no PGO, a managed heap hard limit, the dotnet root)
//     and, on Windows, SystemRoot. No connection string, token or key is ever visible to it, and it is given none;
//   * at the TOTAL DEADLINE the whole process tree is killed, and the parse slot is released only after the process is CONFIRMED DEAD (if the operating system
//     is slow to finish it, the slot stays held in the background until it is dead; the caller is not kept waiting more than 10 seconds);
//   * on WINDOWS the worker runs inside a Job object (PdfWorkerJob): an enforced memory limit (default 1 GiB, maximum 2 GiB, lowered only), no child
//     processes, killed when the Runner dies. If the job cannot be set up the read fails closed (DOCUMENT_RUNTIME_UNAVAILABLE);
//   * on LINUX AND MACOS there is NO operating-system memory or process limit from this code (see PdfWorkerJob): only the managed-heap hard limit, the kill
//     at the deadline and the cleared environment apply; this is logged once at first use. Use a container memory limit there.
//
// CONCURRENCY: at most MaxConcurrent workers live at once (default 2, platform maximum 4). Waiting for a free slot is bounded (5 seconds): when every slot is
// held for longer than that the call fails fast with PARSE_TIMEOUT instead of queueing behind hostile files. The total deadline starts when the worker starts.
//
// FAILURE CODES (fixed text only; the worker's standard error, exception text and stack traces are never read into a result or a log, only the exit code and
// byte counts are logged): a deadline is PARSE_TIMEOUT; a crash, a non-zero exit, a malformed, oversized or implausible reply is PARSE_FAILED; a worker that
// died at its memory limit is DOCUMENT_TOO_LARGE (Windows, when the job's measured peak was within 10 percent of the limit) or PARSE_FAILED; a worker that
// cannot be started, or whose files are missing, is DOCUMENT_RUNTIME_UNAVAILABLE (logged once for a missing file). The caller's own cancellation kills the
// worker and is rethrown as OperationCanceledException, never turned into PARSE_TIMEOUT.
// RESIDUAL RISKS: the worker is not a security sandbox (no seccomp, no AppContainer): a parser exploit that executes code would run with the Runner's
// operating-system identity minus its environment, inside the job limits on Windows. The mitigation is the small surface (no secrets, no network use, killed
// at the deadline), not a promise of containment.

using System.ComponentModel;
using System.Diagnostics;
using AgentPlatform.AgentRunner.Application.Documents;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentPlatform.AgentRunner.Pdf.PdfPig;

/// <summary>Settings of the out-of-process extractor.</summary>
public sealed class OutOfProcessPdfOptions
{
    /// <summary>Workers alive at once (clamped to 1..4).</summary>
    public int MaxConcurrent { get; init; } = DocumentReadingLimits.DefaultConcurrentParses;

    /// <summary>Memory limit of one worker in bytes (clamped to 128 MiB..2 GiB).</summary>
    public long MemoryLimitBytes { get; init; } = DocumentReadingLimits.DefaultWorkerMemoryMiB * 1024L * 1024L;

    /// <summary>The worker executable; null finds the standard worker next to the running application. Tests use this to start a stand-in worker.</summary>
    internal string? WorkerPath { get; init; }

    /// <summary>Longest wait for a free worker slot.</summary>
    internal TimeSpan SlotWait { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Extra command-line arguments after the limits (tests only, for the stand-in worker).</summary>
    internal IReadOnlyList<string> ExtraArguments { get; init; } = Array.Empty<string>();

    /// <summary>Called with the process id of every worker right after it started (tests only).</summary>
    internal Action<int>? OnWorkerStarted { get; init; }

    /// <summary>Called with the process id and the measured peak memory (0 when unknown) of every worker once it is confirmed dead, before its slot is freed (tests only).</summary>
    internal Action<int, long>? OnWorkerReaped { get; init; }
}

/// <summary>Parses PDFs in a separate, killable, memory-limited worker process.</summary>
public sealed class OutOfProcessPdfTextExtractor : IPdfTextExtractor, IDisposable
{
    private const string WorkerName = "AgentPlatform.AgentRunner.Pdf.Worker";
    private static readonly byte[] Signature = "%PDF-"u8.ToArray();
    private static int _platformWarningLogged;

    private readonly SemaphoreSlim _slots;
    private readonly ILogger _logger;
    private readonly OutOfProcessPdfOptions _options;
    private readonly long _memoryLimit;
    private readonly (string FileName, string[] Prefix)? _launch;
    private int _missingLogged;

    /// <summary>Creates the extractor.</summary>
    /// <param name="options">Settings; values are clamped to the platform maxima.</param>
    /// <param name="logger">Logger (codes, exit codes and counts only).</param>
    public OutOfProcessPdfTextExtractor(OutOfProcessPdfOptions options, ILogger<OutOfProcessPdfTextExtractor>? logger = null)
    {
        _options = options;
        _logger = logger ?? NullLogger<OutOfProcessPdfTextExtractor>.Instance;
        var slots = Math.Clamp(options.MaxConcurrent, 1, DocumentReadingLimits.MaxConcurrentParses);
        _slots = new SemaphoreSlim(slots, slots);
        _memoryLimit = Math.Clamp(options.MemoryLimitBytes, 128L * 1024 * 1024, DocumentReadingLimits.MaxWorkerMemoryMiB * 1024L * 1024L);
        _launch = ResolveLaunch(options.WorkerPath);
        if (!PdfWorkerJob.IsSupported && Interlocked.Exchange(ref _platformWarningLogged, 1) == 0)
        {
            _logger.LogWarning("PDF worker: this platform has no Job objects, so the worker has no operating-system memory or process limit (managed heap limit, kill at the deadline and a cleared environment only).");
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse input over the size cap (DOCUMENT_TOO_LARGE) and input without the "%PDF-" signature (NOT_A_PDF) without starting anything.
    /// 2. Fail with DOCUMENT_RUNTIME_UNAVAILABLE when the worker files are missing.
    /// 3. Wait a bounded time for a slot (no slot: PARSE_TIMEOUT); the caller's cancellation here is rethrown.
    /// 4. Run the worker (RunAsync), which frees the slot only when the process is dead.
    /// </remarks>
    public async Task<PdfExtractionResult> ExtractAsync(ReadOnlyMemory<byte> content, PdfExtractionLimits limits, CancellationToken cancellationToken)
    {
        if (content.Length > limits.MaxInputBytes)
        {
            return PdfExtractionResult.Fail(DocumentReadingCodes.DocumentTooLarge);
        }

        if (content.Length < Signature.Length || !content.Span[..Signature.Length].SequenceEqual(Signature))
        {
            return PdfExtractionResult.Fail(DocumentReadingCodes.NotAPdf);
        }

        if (_launch is null)
        {
            if (Interlocked.Exchange(ref _missingLogged, 1) == 0)
            {
                _logger.LogError("PDF worker executable {Worker} was not found next to the application; document reading is unavailable.", WorkerName);
            }

            return PdfExtractionResult.Fail(DocumentReadingCodes.RuntimeUnavailable);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (!await _slots.WaitAsync(_options.SlotWait, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogWarning("PDF extraction found every worker slot busy for {Seconds} s; failing fast.", _options.SlotWait.TotalSeconds);
            return PdfExtractionResult.Fail(DocumentReadingCodes.ParseTimeout);
        }

        return await RunAsync(_launch.Value, content, limits, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Frees the slot semaphore (workers still running are killed by their own deadline, or by the operating system when the Runner ends).</summary>
    public void Dispose() => _slots.Dispose();

    /// <summary>Starts a worker, runs one exchange and releases the slot once the process is confirmed dead.</summary>
    /// <param name="launch">The worker command.</param>
    /// <param name="content">The PDF bytes.</param>
    /// <param name="limits">The limits.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The result or a failure code; rethrows the caller's cancellation.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Make a random empty working directory and start the worker with redirected streams and a cleared environment.
    /// 2. On Windows put it in the Job object before sending anything; failing that, kill it and fail closed.
    /// 3. Exchange (send the bytes, read the bounded reply) under the total deadline; the deadline or the caller's cancellation kills the process tree.
    /// 4. Always: make sure the process is dead (kill, then wait), read the job's peak memory, report the reaping, then free the directory, the job and the slot.
    /// </remarks>
    private async Task<PdfExtractionResult> RunAsync((string FileName, string[] Prefix) launch, ReadOnlyMemory<byte> content, PdfExtractionLimits limits, CancellationToken cancellationToken)
    {
        Process? process = null;
        PdfWorkerJob? job = null;
        string? workDirectory = null;
        var peak = 0L;
        try
        {
            workDirectory = Directory.CreateTempSubdirectory("pdfw-").FullName;
            try
            {
                process = Process.Start(BuildStartInfo(launch, limits, workDirectory));
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
            {
                _logger.LogError("PDF worker could not be started ({ExceptionType}).", ex.GetType().Name);
                return PdfExtractionResult.Fail(DocumentReadingCodes.RuntimeUnavailable);
            }

            if (process is null)
            {
                return PdfExtractionResult.Fail(DocumentReadingCodes.RuntimeUnavailable);
            }

            if (PdfWorkerJob.IsSupported)
            {
                job = PdfWorkerJob.TryCreateAndAssign(process, _memoryLimit);
                if (job is null)
                {
                    _logger.LogError("PDF worker could not be placed in its job object; failing closed.");
                    return PdfExtractionResult.Fail(DocumentReadingCodes.RuntimeUnavailable);
                }
            }

            _options.OnWorkerStarted?.Invoke(process.Id);
            return await ExchangeAsync(process, job, content, limits, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            var dead = process is null || await EnsureDeadAsync(process).ConfigureAwait(false);
            if (dead)
            {
                peak = job?.PeakProcessMemoryBytes() ?? 0;
                Reap(process, job, workDirectory, peak);
            }
            else
            {
                // Not confirmed dead in time: the slot stays held until it is.
                var held = process!;
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await held.WaitForExitAsync().ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // nothing more can be done for this process
                    }

                    Reap(held, job, workDirectory, job?.PeakProcessMemoryBytes() ?? 0);
                });
            }
        }
    }

    /// <summary>Sends the document, reads the reply under the deadline and turns it into a result.</summary>
    /// <param name="process">The started worker.</param>
    /// <param name="job">The worker's job (Windows) or null.</param>
    /// <param name="content">The PDF bytes.</param>
    /// <param name="limits">The limits.</param>
    /// <param name="cancellationToken">The caller's cancellation.</param>
    /// <returns>The result, PARSE_TIMEOUT at the deadline; rethrows the caller's cancellation after killing the worker.</returns>
    private async Task<PdfExtractionResult> ExchangeAsync(Process process, PdfWorkerJob? job, ReadOnlyMemory<byte> content, PdfExtractionLimits limits, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(limits.TotalTimeout);
        var work = ExchangeCoreAsync(process, job, content, limits);
        var finished = await Task.WhenAny(work, Task.Delay(Timeout.Infinite, deadline.Token)).ConfigureAwait(false);
        if (!ReferenceEquals(finished, work))
        {
            Kill(process);
            try
            {
                await work.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // the exchange ended by the kill; its outcome is not used
            }

            cancellationToken.ThrowIfCancellationRequested();
            _logger.LogWarning("PDF worker passed its deadline ({Bytes} bytes in) and was killed.", content.Length);
            return PdfExtractionResult.Fail(DocumentReadingCodes.ParseTimeout);
        }

        deadline.Cancel();
        return await work.ConfigureAwait(false);
    }

    /// <summary>The exchange itself: write stdin, read stdout (bounded), wait for exit, validate.</summary>
    /// <param name="process">The worker.</param>
    /// <param name="job">The worker's job or null.</param>
    /// <param name="content">The PDF bytes.</param>
    /// <param name="limits">The limits.</param>
    /// <returns>The validated result or a failure code; never throws for a worker problem.</returns>
    private async Task<PdfExtractionResult> ExchangeCoreAsync(Process process, PdfWorkerJob? job, ReadOnlyMemory<byte> content, PdfExtractionLimits limits)
    {
        try
        {
            var errors = DrainAsync(process.StandardError.BaseStream);
            var reply = ReadReplyAsync(process.StandardOutput.BaseStream, process);
            try
            {
                await process.StandardInput.BaseStream.WriteAsync(content).ConfigureAwait(false);
                await process.StandardInput.BaseStream.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                // the worker ended before reading everything; its exit code decides below
            }
            finally
            {
                try
                {
                    process.StandardInput.Close();
                }
                catch (Exception ex) when (ex is IOException or ObjectDisposedException)
                {
                    // already closed by the dying worker
                }
            }

            var bytes = await reply.ConfigureAwait(false);
            await process.WaitForExitAsync().ConfigureAwait(false);
            await errors.ConfigureAwait(false);
            var exit = process.ExitCode;
            if (exit == 0 && bytes is not null)
            {
                var result = PdfWorkerProtocol.TryDeserialize(bytes, limits);
                if (result is not null)
                {
                    return result;
                }

                _logger.LogWarning("PDF worker returned an unusable reply ({Bytes} bytes).", bytes.Length);
                return PdfExtractionResult.Fail(DocumentReadingCodes.ParseFailed);
            }

            var peak = job?.PeakProcessMemoryBytes() ?? 0;
            var atLimit = peak > 0 && peak >= _memoryLimit / 10 * 9;
            _logger.LogWarning("PDF worker failed: exit code {ExitCode}, reply {Bytes} byte(s), input {Input} byte(s), atMemoryLimit={AtLimit}.", exit, bytes?.Length ?? -1, content.Length, atLimit);
            return PdfExtractionResult.Fail(atLimit ? DocumentReadingCodes.DocumentTooLarge : DocumentReadingCodes.ParseFailed);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException or Win32Exception)
        {
            _logger.LogWarning("PDF worker exchange failed ({ExceptionType}).", ex.GetType().Name);
            return PdfExtractionResult.Fail(DocumentReadingCodes.ParseFailed);
        }
    }

    /// <summary>Reads standard output to its end, stopping (and killing the worker) as soon as it is larger than the protocol allows.</summary>
    /// <param name="stream">The worker's standard output.</param>
    /// <param name="process">The worker (killed on an oversized reply).</param>
    /// <returns>The reply bytes, or null when it was too large or the pipe failed.</returns>
    private static async Task<byte[]?> ReadReplyAsync(Stream stream, Process process)
    {
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[64 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk).ConfigureAwait(false)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > PdfWorkerProtocol.MaxReplyBytes)
                {
                    Kill(process);
                    return null;
                }
            }

            return buffer.ToArray();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            return null;
        }
    }

    /// <summary>Reads and discards standard error (it is never logged or returned).</summary>
    /// <param name="stream">The worker's standard error.</param>
    /// <returns>A task that ends when the stream ends.</returns>
    private static async Task DrainAsync(Stream stream)
    {
        try
        {
            await stream.CopyToAsync(Stream.Null).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // the pipe closed
        }
    }

    /// <summary>Kills the worker and everything it started; a process that is already gone is not an error.</summary>
    /// <param name="process">The worker.</param>
    private static void Kill(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // already exited, or not killable right now: EnsureDeadAsync checks
        }
    }

    /// <summary>Kills the worker if it is alive and waits until it is dead (at most 10 seconds).</summary>
    /// <param name="process">The worker.</param>
    /// <returns>True when the process is confirmed dead.</returns>
    private static async Task<bool> EnsureDeadAsync(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                Kill(process);
            }

            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            return process.HasExited;
        }
    }

    /// <summary>Finishes a worker that is confirmed dead: report it, free its resources and then its slot.</summary>
    /// <param name="process">The dead worker, or null when none ever started.</param>
    /// <param name="job">Its job, or null.</param>
    /// <param name="workDirectory">Its working directory, or null.</param>
    /// <param name="peak">Its measured peak memory, or 0.</param>
    private void Reap(Process? process, PdfWorkerJob? job, string? workDirectory, long peak)
    {
        try
        {
            if (process is not null)
            {
                _options.OnWorkerReaped?.Invoke(process.Id, peak);
            }
        }
        finally
        {
            job?.Dispose();
            process?.Dispose();
            DeleteDirectory(workDirectory);
            _slots.Release();
        }
    }

    /// <summary>Deletes the worker's throwaway directory; a failure only leaves an empty random-named directory behind.</summary>
    /// <param name="path">The directory or null.</param>
    private static void DeleteDirectory(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // an empty directory with a random name is all that is left
        }
    }

    /// <summary>Builds the process start information: no shell, redirected streams, a cleared environment, the empty working directory.</summary>
    /// <param name="launch">The worker command.</param>
    /// <param name="limits">The limits (passed as one argument).</param>
    /// <param name="workDirectory">The empty working directory.</param>
    /// <returns>The start information.</returns>
    private ProcessStartInfo BuildStartInfo((string FileName, string[] Prefix) launch, PdfExtractionLimits limits, string workDirectory)
    {
        var info = new ProcessStartInfo(launch.FileName)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            WorkingDirectory = workDirectory
        };
        foreach (var argument in launch.Prefix)
        {
            info.ArgumentList.Add(argument);
        }

        info.ArgumentList.Add(PdfWorkerProtocol.ToArgument(limits));
        foreach (var argument in _options.ExtraArguments)
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment.Clear();
        info.Environment["DOTNET_gcServer"] = "0";
        info.Environment["DOTNET_gcConcurrent"] = "0";
        info.Environment["DOTNET_TieredPGO"] = "0";
        info.Environment["DOTNET_GCHeapHardLimit"] = (_memoryLimit / 4 * 3).ToString("X", System.Globalization.CultureInfo.InvariantCulture);
        if (DotnetRoot() is { } root)
        {
            info.Environment["DOTNET_ROOT"] = root;
        }

        if (OperatingSystem.IsWindows() && Environment.GetEnvironmentVariable("SystemRoot") is { Length: > 0 } systemRoot)
        {
            info.Environment["SystemRoot"] = systemRoot;
        }

        return info;
    }

    /// <summary>Finds the .NET installation root that the running application uses (so the worker finds the same runtime with no ambient environment).</summary>
    /// <returns>The root directory, or null when it cannot be worked out.</returns>
    private static string? DotnetRoot()
    {
        try
        {
            var runtimeDirectory = System.Runtime.InteropServices.RuntimeEnvironment.GetRuntimeDirectory();
            var root = Path.GetFullPath(Path.Combine(runtimeDirectory, "..", "..", ".."));
            return Directory.Exists(Path.Combine(root, "shared")) ? root : null;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Finds the worker: the native launcher next to the application, else its library started through the dotnet host.</summary>
    /// <param name="explicitPath">A path given by configuration of tests, or null.</param>
    /// <returns>The file to start and the arguments that come before the limits, or null when nothing was found.</returns>
    private static (string FileName, string[] Prefix)? ResolveLaunch(string? explicitPath)
    {
        var baseName = explicitPath ?? Path.Combine(AppContext.BaseDirectory, WorkerName);
        var launcher = OperatingSystem.IsWindows() && !baseName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? baseName + ".exe" : baseName;
        if (File.Exists(launcher))
        {
            return (launcher, Array.Empty<string>());
        }

        var library = (baseName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? baseName[..^4] : baseName) + ".dll";
        if (File.Exists(library) && Environment.ProcessPath is { } host && Path.GetFileNameWithoutExtension(host).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            return (host, new[] { library });
        }

        return null;
    }
}
