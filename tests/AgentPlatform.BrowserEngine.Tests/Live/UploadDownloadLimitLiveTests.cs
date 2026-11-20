// File: UploadDownloadLimitLiveTests.cs
// build-browser-engine part 2, against a REAL pinned Chromium and the local test website: uploads, downloads and the session limits.
//   BE-C43  UploadTests: files from the artifact store are attached to a file input after the REQUIRED audit; the temp folder is deleted; an unrequested file chooser is cancelled;
//   BE-C36  DownloadTests: downloads are off by default; when on they go to the evidence store as opaque bytes (an HTML file stays bytes), are audited, are refused above 16 MiB with the
//           temp file deleted, and a download from a blocked host never starts;
//   BE-C44  ResourceLimitTests: a memory-bomb page ends the session with BROWSER_RESOURCE_LIMIT while the engine keeps serving other sessions, and the per-session byte budget does too.

using System.Text;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>Uploads, downloads and limits against a real browser.</summary>
[Collection("browser-live")]
public sealed class UploadDownloadLimitLiveTests
{
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the class over the shared browser fixture.</summary>
    /// <param name="fixture">The fixture (site, canaries, engine).</param>
    public UploadDownloadLimitLiveTests(BrowserLiveFixture fixture) => _fixture = fixture;

    /// <summary>Builds session hooks that store artifacts into a list and audit downloads into the recording audit.</summary>
    private static BrowserSessionHooks Hooks(List<(BrowserArtifactKind Kind, byte[] Content)> stored, RecordingAudit audit, bool downloadAudit = true, long byteBudget = 0) => new()
    {
        Evidence = new BrowserEvidenceSettings(false, false, false),
        ByteBudget = byteBudget,
        StoreArtifact = (kind, bytes, ct) =>
        {
            stored.Add((kind, bytes));
            return Task.FromResult(new BrowserEvidenceResult(Guid.NewGuid(), null));
        },
        DownloadAudit = downloadAudit
            ? (id, size, host, reason) => audit.DownloadStoredAsync(new BrowserAuditContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "n", Guid.NewGuid(), Guid.NewGuid()), id, size, host, reason)
            : null,
    };

    // ---------------------------------------------------------------- BE-C43

    /// <summary>BE-C43: files are written to a random folder, set on the file input after the audit, and the folder is gone afterwards; the page sees the files.</summary>
    [LiveFact]
    public async Task UploadFromArtifactStore()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/upload");
        var audited = new List<string>();
        var command = new UploadFilesCommand(
            null, new[] { new UploadFile("..\\..\\evil name.txt", new byte[] { 1, 2, 3 }), new UploadFile("b.bin", new byte[10]) },
            (host, ct) =>
            {
                audited.Add(host);
                return harness.Audit.FileUploadedAsync(new BrowserAuditContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "n", Guid.NewGuid(), Guid.NewGuid()), 2, 13, host, ct);
            },
            10_000, LoadWait.None);

        var result = await harness.RunAsync(session, command);

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(new[] { "allowed.test" }, audited);
        var names = await harness.RunAsync(session, new GetTextCommand(SessionHarness.T("#names"), false, 5_000, LoadWait.None));
        Assert.Contains(":3", names.Data!["text"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain("..", names.Data["text"]!.GetValue<string>(), StringComparison.Ordinal); // a file name is never a path
        Assert.Contains("file.uploaded", harness.Audit.Names);
    }

    /// <summary>BE-C43: when the required audit cannot be written the files are not set (the page sees none) and no temp file is left.</summary>
    [LiveFact]
    public async Task UploadAuditFailureSetsNothing()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/upload");
        var command = new UploadFilesCommand(null, new[] { new UploadFile("a.txt", new byte[3]) }, (host, ct) => throw new InvalidOperationException("injected"), 10_000, LoadWait.None);

        var result = await harness.RunAsync(session, command);

        Assert.Equal(BrowserErrorCodes.AuditFailed, result.ErrorCode);
        var names = await harness.RunAsync(session, new GetTextCommand(SessionHarness.T("#names"), false, 5_000, LoadWait.None));
        Assert.Equal(string.Empty, names.Data!["text"]!.GetValue<string>());
    }

    /// <summary>BE-C43: the temp files of an upload are deleted after the files are set.</summary>
    [LiveFact]
    public async Task TempFileDeletedAfterUpload()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/upload");

        await harness.RunAsync(session, new UploadFilesCommand(null, new[] { new UploadFile("a.txt", new byte[3]) }, (host, ct) => Task.CompletedTask, 10_000, LoadWait.None));

        var uploads = Path.Combine(session.ProfileDirectory, "uploads");
        Assert.True(!Directory.Exists(uploads) || !Directory.EnumerateFileSystemEntries(uploads, "*", SearchOption.AllDirectories).Any(e => File.Exists(e)));
    }

    /// <summary>BE-C43: a page that opens a file chooser on its own (a script calls click on the input) gets no file: the chooser is cancelled.</summary>
    [LiveFact]
    public async Task UnrequestedFileChooserCancelled()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/upload");

        var click = await harness.RunAsync(session, new ClickCommand(SessionHarness.T("#pick"), false, "left", Array.Empty<string>(), 5_000, LoadWait.None));

        Assert.True(click.IsOk, click.ErrorCode);
        var names = await harness.RunAsync(session, new GetTextCommand(SessionHarness.T("#names"), false, 5_000, LoadWait.None));
        Assert.Equal(string.Empty, names.Data!["text"]!.GetValue<string>());
    }

    // ---------------------------------------------------------------- BE-C36

    /// <summary>BE-C36: downloads are off unless the revision turns them on: nothing reaches the store.</summary>
    [LiveFact]
    public async Task DownloadsOffByDefault()
    {
        await using var harness = _fixture.NewHarness();
        var stored = new List<(BrowserArtifactKind Kind, byte[] Content)>();
        var session = await harness.OpenAsync("/downloads", acceptDownloads: false, hooks: Hooks(stored, harness.Audit));

        await harness.RunAsync(session, new ClickCommand(SessionHarness.T("#small"), false, "left", Array.Empty<string>(), 5_000, LoadWait.None));
        await Task.Delay(1000);

        Assert.Empty(stored);
        Assert.DoesNotContain("download.stored", harness.Audit.Names);
    }

    /// <summary>BE-C36: an enabled download is stored as opaque bytes in the run's store (an HTML file stays bytes), audited with the host only, and its temp file is deleted.</summary>
    [LiveFact]
    public async Task DownloadGoesToArtifactStore()
    {
        await using var harness = _fixture.NewHarness();
        var stored = new List<(BrowserArtifactKind Kind, byte[] Content)>();
        var session = await harness.OpenAsync("/downloads", acceptDownloads: true, hooks: Hooks(stored, harness.Audit));

        var click = await harness.RunAsync(session, new ClickCommand(SessionHarness.T("#small"), false, "left", Array.Empty<string>(), 5_000, LoadWait.None));

        Assert.True(click.IsOk, click.ErrorCode);
        var downloads = click.Data!["downloads"]!.AsArray();
        Assert.True(Guid.TryParse(downloads[0]!["artifactId"]!.GetValue<string>(), out _));
        var item = Assert.Single(stored);
        Assert.Equal(BrowserArtifactKind.Download, item.Kind);
        Assert.Equal("<html><script>alert(1)</script></html>", Encoding.UTF8.GetString(item.Content));
        Assert.Contains(harness.Audit.Events, e => e.Event == "download.stored" && e.Detail.StartsWith("artifact|", StringComparison.Ordinal) && e.Detail.Contains("allowed.test", StringComparison.Ordinal));
        Assert.DoesNotContain("evil", harness.Audit.Text, StringComparison.Ordinal); // the site's file name is never recorded
        var folder = Path.Combine(session.ProfileDirectory, "downloads");
        Assert.True(!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*.tmp", SearchOption.AllDirectories).Any());
    }

    /// <summary>BE-C36: a download above 16 MiB is refused (DOWNLOAD_TOO_LARGE), nothing is stored, and the temp folder is empty afterwards.</summary>
    [LiveFact]
    public async Task OversizeDownloadRefusedAndDeleted()
    {
        await using var harness = _fixture.NewHarness();
        var stored = new List<(BrowserArtifactKind Kind, byte[] Content)>();
        var session = await harness.OpenAsync("/downloads", acceptDownloads: true, hooks: Hooks(stored, harness.Audit));

        var click = await harness.RunAsync(session, new ClickCommand(SessionHarness.T("#big"), false, "left", Array.Empty<string>(), 5_000, LoadWait.None));

        Assert.True(click.IsOk, click.ErrorCode);
        var downloads = click.Data?["downloads"]?.AsArray();
        Assert.True(downloads is { Count: 1 }, "the step must report exactly one download outcome (the engine waits for it); data was: " + click.Data?.ToJsonString());
        Assert.Equal(BrowserErrorCodes.DownloadTooLarge, downloads![0]!["error"]!.GetValue<string>());
        Assert.Empty(stored);
        Assert.Contains(harness.Audit.Events, e => e.Event == "download.stored" && e.Detail.EndsWith(BrowserErrorCodes.DownloadTooLarge, StringComparison.Ordinal));
        var folder = Path.Combine(session.ProfileDirectory, "downloads");
        Assert.True(!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*.tmp", SearchOption.AllDirectories).Any());
    }

    /// <summary>BE-C36: a download link to a host that is not allowed never starts: nothing is stored and the egress proxy counted the refusal.</summary>
    [LiveFact]
    public async Task DownloadFromBlockedHostNeverStarts()
    {
        await using var harness = _fixture.NewHarness();
        var stored = new List<(BrowserArtifactKind Kind, byte[] Content)>();
        var session = await harness.OpenAsync("/downloads", acceptDownloads: true, hooks: Hooks(stored, harness.Audit));

        await harness.RunAsync(session, new ClickCommand(SessionHarness.T("#blocked"), false, "left", Array.Empty<string>(), 5_000, LoadWait.None));
        await Task.Delay(800);

        Assert.Empty(stored);
        Assert.True(session.Observer.RefusedTotal > 0);
        Assert.Equal(0, harness.Site.Hits("blocked-download"));
    }

    // ---------------------------------------------------------------- BE-C44

    /// <summary>BE-C44: a page that allocates without limit crashes its renderer; the session answers BROWSER_RESOURCE_LIMIT (non-retryable) and a second session on the same engine keeps working.</summary>
    [LiveMemoryFact]
    public async Task MemoryBombEndsTheSessionAndTheEngineKeepsServing()
    {
        // A hard deadline: the body runs as its own task and the test fails (never hangs) when it does not finish in two minutes. The renderer heap cap is lowered to 128 MB (an engine option that can only be lowered), so the test
        // needs only LiveMemoryFact.RequiredMegabytes of free RAM; short memory fails under AGENTPLATFORM_REQUIRE_LIVE=1 unless AGENTPLATFORM_SKIP_BOMB=1.
        LiveMemoryFactAttribute.FailIfMemoryShort();
        var started = DateTime.UtcNow;
        var body = Task.Run(async () =>
        {
            await using var harness = _fixture.NewHarness(o => new BrowserEngineOptions
            {
                Enabled = o.Enabled, BrowsersPath = o.BrowsersPath, WorkRoot = o.WorkRoot, AllowedPorts = o.AllowedPorts, MaxSessionsPerRunner = o.MaxSessionsPerRunner, MaxSessionsPerTenant = o.MaxSessionsPerTenant,
                MaxSessionsPerRun = o.MaxSessionsPerRun, OperationTimeoutSeconds = o.OperationTimeoutSeconds, ReaperIntervalSeconds = o.ReaperIntervalSeconds, RendererHeapMegabytes = 128, MinFreeMemoryMegabytes = 0,
            });
            var bomb = await harness.OpenAsync("/memory-bomb");

            var result = await harness.RunAsync(bomb, new ClickCommand(SessionHarness.T("#bomb"), false, "left", Array.Empty<string>(), 20_000, LoadWait.None));

            Assert.Equal(BrowserErrorCodes.ResourceLimit, result.ErrorCode);
            Assert.False(BrowserErrorCodes.IsRetryable(result.ErrorCode!));
            Assert.Equal(BrowserErrorCodes.ResourceLimit, (await harness.RunAsync(bomb, new GetPageUrlCommand())).ErrorCode); // the session stays refused until the runtime closes it
            await harness.Service.CloseAsync(bomb.Handle, "resourceLimit");

            var other = await harness.OpenAsync("/blank");
            Assert.True((await harness.RunAsync(other, new GetPageUrlCommand())).IsOk);
        });

        var finished = await Task.WhenAny(body, Task.Delay(TimeSpan.FromMinutes(2)));
        Assert.True(finished == body, "the memory bomb test did not finish within two minutes (renderer cap did not fire in time)");
        await body;
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(90), "the renderer cap should fire within seconds when memory is available");
    }

    /// <summary>BE-C44: a session that moves more bytes through its proxy than its budget is ended with BROWSER_RESOURCE_LIMIT.</summary>
    [LiveFact]
    public async Task ByteBudgetEndsTheSession()
    {
        await using var harness = _fixture.NewHarness();
        var stored = new List<(BrowserArtifactKind Kind, byte[] Content)>();
        var session = await harness.OpenAsync("/blank", hooks: Hooks(stored, harness.Audit, byteBudget: 512 * 1024));

        var result = await harness.RunAsync(session, new NavigateCommand("http://allowed.test:7801/big-page", LoadWait.Complete, 15_000));

        Assert.Equal(BrowserErrorCodes.ResourceLimit, result.ErrorCode);
        Assert.False(BrowserErrorCodes.IsRetryable(BrowserErrorCodes.ResourceLimit));
    }
}
