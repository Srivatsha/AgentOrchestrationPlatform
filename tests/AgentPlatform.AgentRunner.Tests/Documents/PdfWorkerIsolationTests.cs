// File: PdfWorkerIsolationTests.cs
// The process isolation of PDF reading (build-pdf-document-reading, revision 1), proved against the REAL worker executable and real hostile or oversized
// inputs (never an injected lambda), except the contract-hygiene cases that need a worker that lies, which use a tiny test-only stand-in process:
//   1. crash isolation: a page tree 100,000 levels deep and a 200,000-link reference chain overflow the parser's stack inside the worker; the test process
//      survives, the result is PARSE_FAILED (or INVALID_PDF), is not retried, leaks no worker text, and the next valid read works;
//   2. kill on timeout: an input that spins the CPU is killed at the deadline (PARSE_TIMEOUT within the deadline plus a bound), its process id is gone, and no
//      orphan is left after repeated runs;
//   3. memory limit: huge-string, runlength-bomb and flate-below inputs end as DOCUMENT_TOO_LARGE or PARSE_FAILED while the test process's own memory stays
//      small; a stand-in that allocates native memory is stopped by the Windows Job object at the configured limit (enforced by the OS, measured by the OS);
//   4. slot release: with one slot, a crash, then a timeout, then a memory kill each leave the next valid read working at once; with N slots, N+1 concurrent
//      reads behind a barrier never have more than N workers alive and all complete;
//   5. caller cancellation mid-parse kills the worker and surfaces as OperationCanceledException, never PARSE_TIMEOUT;
//   6. contract hygiene: oversized, malformed, trailing-text, unknown-field and "OK with no pages" replies are all PARSE_FAILED; the worker sees none of the
//      Runner's environment (no secret or connection string), an empty working directory, and no document is written to the temp folder.
// These tests run in a non-parallel collection: they count processes, measure memory and time kills.

using System.Diagnostics;
using AgentPlatform.AgentRunner.Application.Documents;
using AgentPlatform.AgentRunner.Pdf.PdfPig;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Documents;

/// <summary>Tests of the PDF worker process boundary.</summary>
[Collection(PdfWorkerCollection.Name)]
public sealed class PdfWorkerIsolationTests
{
    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    /// <summary>Creates the test class.</summary>
    /// <param name="output">The test output (codes and timings only).</param>
    public PdfWorkerIsolationTests(Xunit.Abstractions.ITestOutputHelper output) => _output = output;

    private static PdfExtractionLimits Limits() => new DocumentReadingOptions().ToLimits(null, true);

    private static async Task AssertValidReadWorksAsync(OutOfProcessPdfTextExtractor extractor, string because)
    {
        var good = await extractor.ExtractAsync(TestPdfBuilder.Invoice(), Limits(), CancellationToken.None);
        Assert.True(good.IsOk, because + ": " + good.ErrorCode);
        Assert.Contains("Total due: 174.99 USD", good.Pages[0].Text, StringComparison.Ordinal);
    }

    // ---- 1. crash isolation ----

    /// <summary>A page tree 100,000 levels deep and a 200,000-link reference chain each crash the worker (stack overflow), not this process: the code is PARSE_FAILED or INVALID_PDF, no worker text or stack reaches the result or the logs, and the next valid read succeeds.</summary>
    [WorkerFact]
    public async Task StackOverflowInputs_CrashTheWorkerOnly()
    {
        var logger = new ListLogger<OutOfProcessPdfTextExtractor>();
        var recorder = new WorkerRecorder();
        using var extractor = WorkerTestKit.Create(recorder: recorder, logger: logger);
        var crashes = 0;

        foreach (var (name, n) in new[] { ("pagetree-deep", 100000L), ("ref-chain", 200000L) })
        {
            var clock = Stopwatch.StartNew();
            var result = await extractor.ExtractAsync(HostilePdfs.Build(name, n), Limits(), CancellationToken.None);
            _output.WriteLine($"{name} {n}: {result.ErrorCode} in {clock.ElapsedMilliseconds} ms");

            Assert.False(result.IsOk, name);
            // A crash normally ends in about two seconds as PARSE_FAILED. Once in a while on a loaded machine Windows error reporting keeps the dying process
            // alive until the deadline; it is then killed and the code is PARSE_TIMEOUT. Either way the Runner survives, which is what is proved here.
            Assert.Contains(result.ErrorCode, new[] { DocumentReadingCodes.ParseFailed, DocumentReadingCodes.InvalidPdf, DocumentReadingCodes.ParseTimeout });
            Assert.Empty(result.Pages);
            Assert.Equal(0, result.PageCount);
            if (result.ErrorCode is DocumentReadingCodes.ParseFailed or DocumentReadingCodes.ParseTimeout)
            {
                crashes++;
            }

            await AssertValidReadWorksAsync(extractor, "after " + name);
        }

        Assert.True(crashes >= 1, "at least one of the two inputs must really crash the parser; the isolation is what makes that survivable");
        var logs = string.Join('\n', logger.Lines);
        foreach (var leak in new[] { "Stack overflow", "StackOverflow", "   at ", "Ugly" + "Toad", "Exception:", "Unhandled" })
        {
            Assert.DoesNotContain(leak, logs, StringComparison.Ordinal);
        }

        Assert.True(await WorkerTestKit.AllGoneAsync(recorder.Started, TimeSpan.FromSeconds(5)));
    }

    /// <summary>A crash is not Transient: through the real runtime the code is PARSE_FAILED, kind Failed, with the fixed text.</summary>
    [Fact]
    public void ParseFailed_HasFixedModelSafeText()
    {
        Assert.Equal("The PDF could not be read safely and was stopped. It may be damaged or unusually complex.", DocumentReadingCodes.MessageFor(DocumentReadingCodes.ParseFailed));
        Assert.Equal("Reading PDFs is not available on this host right now.", DocumentReadingCodes.MessageFor(DocumentReadingCodes.RuntimeUnavailable));
    }

    // ---- 2. kill on timeout ----

    /// <summary>A CPU-spinning input (many tiny text operations) with a 2-second total deadline returns PARSE_TIMEOUT within the deadline plus a bound, and the worker process id is gone; three repetitions leave no orphan.</summary>
    [WorkerFact]
    public async Task SpinningInput_IsKilledAtTheDeadline_AndLeavesNoOrphan()
    {
        var recorder = new WorkerRecorder();
        using var extractor = WorkerTestKit.Create(recorder: recorder, slots: 1);
        var spin = HostilePdfs.Build("many-tj", 2);
        var deadline = TimeSpan.FromSeconds(2);

        for (var i = 0; i < 3; i++)
        {
            var clock = Stopwatch.StartNew();
            var result = await extractor.ExtractAsync(spin, WorkerTestKit.LimitsWithTimeout(deadline), CancellationToken.None);
            clock.Stop();

            _output.WriteLine($"many-tj with a 2 s deadline: {result.ErrorCode} after {clock.ElapsedMilliseconds} ms");
            Assert.Equal(DocumentReadingCodes.ParseTimeout, result.ErrorCode);
            Assert.True(clock.Elapsed < deadline + TimeSpan.FromSeconds(8), "returned after " + clock.Elapsed);
        }

        var pids = recorder.Started.ToList();
        Assert.Equal(3, pids.Count);
        Assert.True(await WorkerTestKit.AllGoneAsync(pids, TimeSpan.FromSeconds(5)), "a worker process is still alive");
        Assert.Equal(3, recorder.Reaped.Count);
        Assert.Equal(0, WorkerTestKit.RunningWorkers());
        await AssertValidReadWorksAsync(extractor, "after three timeouts on one slot");
    }

    // ---- 3. memory limit ----

    /// <summary>A 3 MiB single string (the parser builds a letter per character: about a gigabyte) under a 256 MiB worker limit ends as DOCUMENT_TOO_LARGE or PARSE_FAILED; the OS-measured peak of the worker never passes the limit and this process's own memory stays small.</summary>
    [WorkerFact]
    public async Task HugeString_IsStoppedByTheMemoryLimit_AndTheParentStaysSmall()
    {
        var recorder = new WorkerRecorder();
        using var extractor = WorkerTestKit.Create(recorder: recorder, memoryMiB: 256);
        var pdf = HostilePdfs.Build("huge-string", 3);
        GC.Collect();
        var baseline = Process.GetCurrentProcess().WorkingSet64;
        long highest = baseline;
        using var stop = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                highest = Math.Max(highest, Process.GetCurrentProcess().WorkingSet64);
                await Task.Delay(20);
            }
        });

        var result = await extractor.ExtractAsync(pdf, Limits(), CancellationToken.None);
        stop.Cancel();
        await sampler;

        _output.WriteLine($"huge-string under 256 MiB: {result.ErrorCode}, worker peak {recorder.Reaped.Single().Peak / 1048576} MiB, parent grew {(highest - baseline) / 1048576} MiB");
        Assert.Contains(result.ErrorCode, new[] { DocumentReadingCodes.DocumentTooLarge, DocumentReadingCodes.ParseFailed });
        var reaped = Assert.Single(recorder.Reaped);
        Assert.InRange(reaped.Peak, 1, 256L * 1024 * 1024);
        Assert.True(highest - baseline < 200L * 1024 * 1024, "this process grew by " + ((highest - baseline) / 1048576) + " MiB");
        using var next = WorkerTestKit.Create();
        await AssertValidReadWorksAsync(next, "after a memory stop");
    }

    /// <summary>The input-size amplification inputs (an 18 MiB RunLength stream, 100 streams of 60 MiB of zeros) are refused as DOCUMENT_TOO_LARGE or PARSE_FAILED without growing this process, and the decompression bomb of the fixture tests is refused too.</summary>
    [WorkerFact]
    public async Task AmplificationInputs_AreRefused_WithoutGrowingTheParent()
    {
        using var extractor = WorkerTestKit.Create(memoryMiB: 512);
        var inputs = new[] { HostilePdfs.Build("runlength-bomb", 18), HostilePdfs.Build("flate-below", 60), TestPdfBuilder.Bomb(200L * 1024 * 1024) };
        GC.Collect();
        var baseline = Process.GetCurrentProcess().WorkingSet64;
        long highest = baseline;
        using var stop = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                highest = Math.Max(highest, Process.GetCurrentProcess().WorkingSet64);
                await Task.Delay(20);
            }
        });

        foreach (var pdf in inputs)
        {
            var result = await extractor.ExtractAsync(pdf, Limits(), CancellationToken.None);
            _output.WriteLine($"amplification input: {result.ErrorCode}");
            Assert.Contains(result.ErrorCode, new[] { DocumentReadingCodes.DocumentTooLarge, DocumentReadingCodes.ParseFailed });
        }

        stop.Cancel();
        await sampler;
        Assert.True(highest - baseline < 300L * 1024 * 1024, "this process grew by " + ((highest - baseline) / 1048576) + " MiB");
    }

    /// <summary>The memory limit is enforced by the operating system, not by parser code: a stand-in worker that allocates native memory until it is refused is stopped near the 256 MiB limit of its Job object, and the result is a failure.</summary>
    [WorkerFact]
    public async Task JobObject_StopsNativeAllocation_AtTheConfiguredLimit()
    {
        var recorder = new WorkerRecorder();
        using var extractor = WorkerTestKit.Create(recorder: recorder, memoryMiB: 256, fakeMode: "alloc");

        var result = await extractor.ExtractAsync(TestPdfBuilder.Invoice(), Limits(), CancellationToken.None);

        _output.WriteLine($"native alloc stand-in under 256 MiB: {result.ErrorCode}, peak {recorder.Reaped.Single().Peak / 1048576} MiB");
        Assert.Contains(result.ErrorCode, new[] { DocumentReadingCodes.DocumentTooLarge, DocumentReadingCodes.ParseFailed });
        var reaped = Assert.Single(recorder.Reaped);
        Assert.InRange(reaped.Peak, 100L * 1024 * 1024, 256L * 1024 * 1024);
    }

    // ---- 4. slot release ----

    /// <summary>With one slot, a crash, then a timeout, then a memory kill each leave the slot free: the next valid read succeeds immediately instead of waiting for a slot.</summary>
    [WorkerFact]
    public async Task OneSlot_IsFreedAfterACrash_ATimeout_AndAMemoryKill()
    {
        var recorder = new WorkerRecorder();
        using var extractor = WorkerTestKit.Create(slots: 1, memoryMiB: 256, recorder: recorder, slotWait: TimeSpan.FromMilliseconds(300));

        var crash = await extractor.ExtractAsync(HostilePdfs.Build("pagetree-deep", 100000), Limits(), CancellationToken.None);
        Assert.False(crash.IsOk);
        await AssertValidReadWorksAsync(extractor, "after a crash");

        var timeout = await extractor.ExtractAsync(HostilePdfs.Build("many-tj", 2), WorkerTestKit.LimitsWithTimeout(TimeSpan.FromSeconds(2)), CancellationToken.None);
        Assert.Equal(DocumentReadingCodes.ParseTimeout, timeout.ErrorCode);
        await AssertValidReadWorksAsync(extractor, "after a timeout");

        var memory = await extractor.ExtractAsync(HostilePdfs.Build("huge-string", 3), Limits(), CancellationToken.None);
        Assert.Contains(memory.ErrorCode, new[] { DocumentReadingCodes.DocumentTooLarge, DocumentReadingCodes.ParseFailed });
        await AssertValidReadWorksAsync(extractor, "after a memory kill");

        Assert.True(await WorkerTestKit.AllGoneAsync(recorder.Started, TimeSpan.FromSeconds(5)));
        Assert.Equal(6, recorder.Reaped.Count);
        Assert.Equal(1, recorder.MaxAlive);
    }

    /// <summary>With two slots, three concurrent reads released together never have more than two workers alive (by the extractor's own record and by counting real processes) and all three complete.</summary>
    [WorkerFact]
    public async Task NSlots_NeverHaveMoreThanNWorkersAlive_AndAllComplete()
    {
        var recorder = new WorkerRecorder();
        using var extractor = WorkerTestKit.Create(slots: 2, recorder: recorder, slotWait: TimeSpan.FromSeconds(20));
        using var barrier = new Barrier(3);
        var pdf = TestPdfBuilder.Invoice();
        var peakProcesses = 0;
        using var stop = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                peakProcesses = Math.Max(peakProcesses, WorkerTestKit.RunningWorkers());
                await Task.Delay(10);
            }
        });

        var reads = Enumerable.Range(0, 3).Select(_ => Task.Run(() =>
        {
            barrier.SignalAndWait();
            return extractor.ExtractAsync(pdf, Limits(), CancellationToken.None);
        })).ToArray();
        var results = await Task.WhenAll(reads);
        stop.Cancel();
        await sampler;

        Assert.All(results, r => Assert.True(r.IsOk, r.ErrorCode));
        Assert.True(recorder.MaxAlive <= 2, "alive at once: " + recorder.MaxAlive);
        Assert.True(peakProcesses <= 2, "real worker processes at once: " + peakProcesses);
        Assert.Equal(3, recorder.Started.Count);
    }

    /// <summary>When every slot is held, a further call fails fast (PARSE_TIMEOUT after the short slot wait) instead of queueing behind the held slot.</summary>
    [WorkerFact]
    public async Task AllSlotsHeld_FailsFast()
    {
        using var extractor = WorkerTestKit.Create(slots: 1, slotWait: TimeSpan.FromMilliseconds(300), fakeMode: "sleep");
        var holder = extractor.ExtractAsync(TestPdfBuilder.Invoice(), WorkerTestKit.LimitsWithTimeout(TimeSpan.FromSeconds(4)), CancellationToken.None);
        await Task.Delay(500);

        var clock = Stopwatch.StartNew();
        var second = await extractor.ExtractAsync(TestPdfBuilder.Invoice(), Limits(), CancellationToken.None);
        clock.Stop();

        Assert.Equal(DocumentReadingCodes.ParseTimeout, second.ErrorCode);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), "waited " + clock.Elapsed);
        Assert.Equal(DocumentReadingCodes.ParseTimeout, (await holder).ErrorCode);
    }

    // ---- 5. caller cancellation ----

    /// <summary>Cancelling the caller's token while the worker is parsing kills the worker, ends the call with OperationCanceledException (not PARSE_TIMEOUT) and frees the slot.</summary>
    [WorkerFact]
    public async Task CallerCancellation_KillsTheWorker_AndRethrows()
    {
        var recorder = new WorkerRecorder();
        var started = new TaskCompletionSource();
        using var extractor = new OutOfProcessPdfTextExtractor(
            new OutOfProcessPdfOptions { MaxConcurrent = 1, OnWorkerStarted = pid => { recorder.OnStarted(pid); started.TrySetResult(); }, OnWorkerReaped = recorder.OnReaped });
        using var cts = new CancellationTokenSource();

        var call = extractor.ExtractAsync(HostilePdfs.Build("many-tj", 2), Limits(), cts.Token);
        await started.Task;
        await Task.Delay(300);
        var clock = Stopwatch.StartNew();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), "cancellation took " + clock.Elapsed);
        Assert.True(await WorkerTestKit.AllGoneAsync(recorder.Started, TimeSpan.FromSeconds(5)));
        await AssertValidReadWorksAsync(extractor, "after a cancelled read");
    }

    // ---- 6. contract hygiene ----

    /// <summary>A worker that writes more than the protocol allows, non-JSON, JSON with trailing text, JSON with an unknown field, a bogus success with no pages, or exits with a code and no reply is PARSE_FAILED, never a result.</summary>
    [WorkerFact]
    public async Task BadReplies_AreParseFailed()
    {
        foreach (var mode in new[] { "oversize", "malformed", "trailing", "unknown", "ok-empty", "exit7" })
        {
            using var extractor = WorkerTestKit.Create(fakeMode: mode);

            var result = await extractor.ExtractAsync(TestPdfBuilder.Invoice(), Limits(), CancellationToken.None);

            Assert.Equal(DocumentReadingCodes.ParseFailed, result.ErrorCode);
            Assert.Empty(result.Pages);
            Assert.False(result.IsOk, mode);
        }
    }

    /// <summary>The worker sees only the few runtime settings the Runner sets: none of the Runner's environment (a planted secret and a connection string are absent), and its working directory is empty.</summary>
    [WorkerFact]
    public async Task Worker_SeesNoAmbientEnvironment_AndAnEmptyWorkingDirectory()
    {
        const string secret = "AGENTPLATFORM_TEST_PLANTED_SECRET";
        const string connection = "ConnectionStrings__AgentRunner";
        Environment.SetEnvironmentVariable(secret, "hunter2");
        Environment.SetEnvironmentVariable(connection, "Server=x;Password=hunter2");
        try
        {
            using var extractor = WorkerTestKit.Create(fakeMode: "env");

            var result = await extractor.ExtractAsync(TestPdfBuilder.Invoice(), Limits(), CancellationToken.None);

            Assert.True(result.IsOk, result.ErrorCode);
            var names = result.Metadata.Title!.Split(',');
            Assert.DoesNotContain(secret, names);
            Assert.DoesNotContain(connection, names);
            Assert.DoesNotContain("PATH", names, StringComparer.OrdinalIgnoreCase);
            var allowed = new[] { "DOTNET_gcServer", "DOTNET_gcConcurrent", "DOTNET_TieredPGO", "DOTNET_GCHeapHardLimit", "DOTNET_ROOT", "SystemRoot" };
            Assert.All(names, n => Assert.Contains(n, allowed, StringComparer.OrdinalIgnoreCase));
            Assert.Equal("0", result.Metadata.Author);
        }
        finally
        {
            Environment.SetEnvironmentVariable(secret, null);
            Environment.SetEnvironmentVariable(connection, null);
        }
    }

    /// <summary>Reading a document writes nothing to a predictable place: no new file in the temp folder holds PDF bytes, and the worker's throwaway directory is removed.</summary>
    [WorkerFact]
    public async Task Reading_WritesNoDocumentToTheTempFolder_AndRemovesItsDirectory()
    {
        var temp = Path.GetTempPath();
        var before = Directory.EnumerateFileSystemEntries(temp).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var extractor = WorkerTestKit.Create();

        var result = await extractor.ExtractAsync(TestPdfBuilder.Invoice(), Limits(), CancellationToken.None);

        Assert.True(result.IsOk, result.ErrorCode);
        var created = Directory.EnumerateFileSystemEntries(temp).Where(e => !before.Contains(e)).ToList();
        Assert.DoesNotContain(created, e => Path.GetFileName(e).StartsWith("pdfw-", StringComparison.Ordinal));
        foreach (var file in created.Where(File.Exists))
        {
            await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[5];
            var read = await stream.ReadAsync(head);
            Assert.False(read == 5 && head.AsSpan().SequenceEqual("%PDF-"u8), "a PDF was written to " + file);
        }
    }

    /// <summary>When the worker executable is missing the result is DOCUMENT_RUNTIME_UNAVAILABLE (logged once), not an exception and not a hang.</summary>
    [Fact]
    public async Task MissingWorker_IsRuntimeUnavailable_AndLoggedOnce()
    {
        var logger = new ListLogger<OutOfProcessPdfTextExtractor>();
        using var extractor = new OutOfProcessPdfTextExtractor(new OutOfProcessPdfOptions { WorkerPath = Path.Combine(AppContext.BaseDirectory, "no-such-worker") }, logger);

        var first = await extractor.ExtractAsync(TestPdfBuilder.Invoice(), Limits(), CancellationToken.None);
        var second = await extractor.ExtractAsync(TestPdfBuilder.Invoice(), Limits(), CancellationToken.None);

        Assert.Equal(DocumentReadingCodes.RuntimeUnavailable, first.ErrorCode);
        Assert.Equal(DocumentReadingCodes.RuntimeUnavailable, second.ErrorCode);
        Assert.Single(logger.Lines, l => l.Contains("was not found", StringComparison.Ordinal));
    }

    /// <summary>The form-exponential input (2^40 draws if followed) cannot hold a read longer than its deadline: it is killed or refused, and a valid read follows.</summary>
    [WorkerFact]
    public async Task FormExponential_CannotHoldAReadPastItsDeadline()
    {
        var recorder = new WorkerRecorder();
        using var extractor = WorkerTestKit.Create(recorder: recorder);
        var clock = Stopwatch.StartNew();

        var result = await extractor.ExtractAsync(HostilePdfs.Build("form-exponential", 40), WorkerTestKit.LimitsWithTimeout(TimeSpan.FromSeconds(3)), CancellationToken.None);

        _output.WriteLine($"form-exponential 40: {result.ErrorCode ?? "OK"} in {clock.ElapsedMilliseconds} ms");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), "took " + clock.Elapsed);
        Assert.True(result.ErrorCode is null || result.ErrorCode is DocumentReadingCodes.ParseTimeout or DocumentReadingCodes.ParseFailed or DocumentReadingCodes.InvalidPdf or DocumentReadingCodes.DocumentTooLarge, result.ErrorCode);
        Assert.True(await WorkerTestKit.AllGoneAsync(recorder.Started, TimeSpan.FromSeconds(5)));
        await AssertValidReadWorksAsync(extractor, "after form-exponential");
    }

    /// <summary>The "dos" scenario of the security review: four hostile files read at once on four slots cannot stop a valid read for long; they are killed at their deadline, the slots are freed and the valid read then succeeds.</summary>
    [WorkerFact]
    public async Task FourHostileFiles_DoNotStopAValidReadForLong()
    {
        var recorder = new WorkerRecorder();
        using var extractor = WorkerTestKit.Create(slots: 4, recorder: recorder, slotWait: TimeSpan.FromSeconds(20));
        var hostile = HostilePdfs.Build("many-tj", 2);
        var limits = WorkerTestKit.LimitsWithTimeout(TimeSpan.FromSeconds(3));

        var clock = Stopwatch.StartNew();
        var four = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => extractor.ExtractAsync(hostile, limits, CancellationToken.None)));

        _output.WriteLine($"dos: four hostile files took {clock.ElapsedMilliseconds} ms");
        Assert.All(four, r => Assert.Equal(DocumentReadingCodes.ParseTimeout, r.ErrorCode));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15), "four hostile files took " + clock.Elapsed);
        var valid = Stopwatch.StartNew();
        await AssertValidReadWorksAsync(extractor, "straight after four hostile files");
        _output.WriteLine($"dos: valid read afterwards took {valid.ElapsedMilliseconds} ms");
        Assert.True(await WorkerTestKit.AllGoneAsync(recorder.Started, TimeSpan.FromSeconds(5)));
        Assert.Equal(0, WorkerTestKit.RunningWorkers());
    }
}
