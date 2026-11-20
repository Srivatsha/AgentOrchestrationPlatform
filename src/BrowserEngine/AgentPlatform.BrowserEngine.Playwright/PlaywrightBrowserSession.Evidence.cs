// File: PlaywrightBrowserSession.Evidence.cs
// Evidence, downloads and resource limits of PlaywrightBrowserSession (build-browser-engine part 2; BE-C30, BE-C31, BE-C32, BE-C34, BE-C36, BE-C44).
//   * Screenshots: on failure (default on) and per step (off) per the connection revision, masked: after any secure typing every screenshot masks every input of type password
//     and every element marked secure in EVERY frame; when a mask cannot be built the screenshot is SKIPPED (no unmasked fallback) and the result says screenshotSkipped.
//   * Trace (off by default): started with Screenshots and Snapshots and no sources; stopped and stored BEFORE the first secure typing and never restarted in that session (a
//     trace holds request headers and cookies and DOM snapshots; it is credential-bearing and is served to a tenant Admin only). An oversized trace is dropped.
//   * Downloads (off unless the revision enables them): each download is saved to a temp file in the session profile, refused above 16 MiB (file deleted), stored as
//     application/octet-stream through the platform's evidence store, audited, and the temp file deleted; at most 10 per session. The site's file name is never used as a path.
//   * Resource limits: a page crash (a V8 heap or memory bomb) or a spent byte budget ends the session with BROWSER_RESOURCE_LIMIT.
// All evidence goes through the platform store function the runtime supplied; nothing here knows a tenant or a run.

using System.Text.Json.Nodes;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace AgentPlatform.BrowserEngine.Playwright;

internal sealed partial class PlaywrightBrowserSession
{
    private const long MaxDownloadBytes = 16L * 1024 * 1024;
    private const int MaxDownloadsPerSession = 10;

    private readonly List<Task<JsonObject>> _downloadTasks = new();
    private int _downloadCount;
    private readonly DownloadSizeTracker _downloadSizes = new();
    private bool _tracing;
    private Guid? _pendingTraceRef;
    private volatile bool _resourceLimit;

    /// <summary>Gets the session hooks (never null).</summary>
    private BrowserSessionHooks Hooks => _request.Hooks ?? NoHooks;

    private static readonly BrowserSessionHooks NoHooks = new();

    /// <summary>Test switch (internal): called when a mask is built; a test makes it throw a PlaywrightException to prove a screenshot is skipped, never taken unmasked (BE-C31).</summary>
    internal static Action? BeforeMaskForTests { get; set; }

    /// <summary>Starts the trace when the revision enables it and a store exists (BE-C30).</summary>
    private async Task StartTraceAsync()
    {
        if (!Hooks.Evidence.Trace || Hooks.StoreArtifact is null)
        {
            return;
        }

        try
        {
            await _context.Tracing.StartAsync(new TracingStartOptions { Screenshots = true, Snapshots = true, Sources = false }).ConfigureAwait(false);
            _tracing = true;
        }
        catch (PlaywrightException ex)
        {
            _logger.LogWarning("Browser session {Session}: the trace could not be started ({FailureType}).", _request.SessionLabel, ex.GetType().Name);
        }
    }

    /// <summary>Stops the trace, stores it and never restarts it in this session (BE-C30). Called before the first secure typing and at close.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Nothing to do when no trace is running.
    /// 2. Stop to a temp zip under the profile, read it, delete it.
    /// 3. Store it through the evidence store; an oversized or failed trace is dropped (logged by code only).
    /// </remarks>
    private async Task StopTraceChunkAsync()
    {
        if (!_tracing)
        {
            return;
        }

        _tracing = false;
        var path = Path.Combine(_request.ProfileDirectory, "trace-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            await _context.Tracing.StopAsync(new TracingStopOptions { Path = path }).ConfigureAwait(false);
            var bytes = await File.ReadAllBytesAsync(path).ConfigureAwait(false);
            var stored = await Hooks.StoreArtifact!(BrowserArtifactKind.TraceZip, bytes, CancellationToken.None).ConfigureAwait(false);
            if (stored.ArtifactId is null)
            {
                _logger.LogWarning("Browser session {Session}: the trace was dropped ({Code}).", _request.SessionLabel, stored.UnavailableCode);
            }
            else
            {
                _pendingTraceRef = stored.ArtifactId; // the next step result carries it as traceRef (S21)
            }
        }
        catch (Exception ex) when (ex is PlaywrightException or IOException)
        {
            _logger.LogWarning("Browser session {Session}: the trace could not be saved ({FailureType}).", _request.SessionLabel, ex.GetType().Name);
        }
        finally
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug("Browser session {Session}: a trace file could not be deleted ({FailureType}).", _request.SessionLabel, ex.GetType().Name);
            }
        }
    }

    /// <summary>Builds the mask locators of a page: every password input and every secure-marked element in every frame (BE-C31).</summary>
    /// <returns>The locators.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Put the marker back on every element that received a secure value (a page may have removed it).
    /// 2. One locator per frame for password inputs and marked elements.
    /// </remarks>
    private async Task<List<ILocator>> BuildMasksAsync(IPage page)
    {
        BeforeMaskForTests?.Invoke(); // test switch: lets a test make the mask fail so the "no unmasked fallback" rule can be proven
        IElementHandle[] handles;
        lock (_lock)
        {
            handles = _secureHandles.ToArray();
        }

        foreach (var handle in handles)
        {
            try
            {
                await handle.EvaluateAsync("(el, name) => el.setAttribute(name, '1')", SecureMarker).ConfigureAwait(false);
            }
            catch (PlaywrightException)
            {
                // the document of that handle is gone; its field cannot be on the page any more
            }
        }

        var masks = new List<ILocator>();
        foreach (var frame in page.Frames)
        {
            masks.Add(frame.Locator("input[type=password], [" + SecureMarker + "]"));
        }

        return masks;
    }

    /// <summary>Takes a masked screenshot of a page for the evidence (null when it could not be taken safely: no unmasked fallback).</summary>
    /// <param name="page">The page.</param>
    /// <param name="jpeg">The image type.</param>
    /// <param name="timeoutMs">The time budget.</param>
    /// <returns>The image bytes, or null.</returns>
    private async Task<byte[]?> MaskedScreenshotAsync(IPage page, bool jpeg, int timeoutMs)
    {
        try
        {
            var masks = await BuildMasksAsync(page).ConfigureAwait(false);
            var bytes = await page.ScreenshotAsync(new PageScreenshotOptions { Mask = masks, Type = jpeg ? ScreenshotType.Jpeg : ScreenshotType.Png, Timeout = Math.Min(timeoutMs, 15_000) }).ConfigureAwait(false);
            return bytes.Length is > 0 and <= BrowserLimits.MaxScreenshotBytes && HasImageMagic(bytes, jpeg) ? bytes : null;
        }
        catch (Exception ex) when (ex is PlaywrightException or TimeoutException)
        {
            _logger.LogWarning("Browser session {Session}: a screenshot was skipped ({FailureType}).", _request.SessionLabel, ex.GetType().Name);
            return null;
        }
    }

    /// <summary>Adds the evidence of a command to its result: a failure screenshot, a per-step screenshot, finished downloads, and the resource-limit override.</summary>
    /// <param name="command">The command.</param>
    /// <param name="result">Its result.</param>
    /// <returns>The result, possibly with an evidence array, a screenshotSkipped flag and a downloads array in its data.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A spent byte budget or a crashed page overrides the result with BROWSER_RESOURCE_LIMIT.
    /// 2. take_screenshot and a lost session get no extra evidence.
    /// 3. Per the revision: a masked screenshot on failure (default) or after every step; stored in the run's scope; the artifact id goes into the data.
    /// 4. The id of a trace stored by this step (the stop before the first secure typing) goes in as traceRef; finished downloads are attached.
    /// </remarks>
    private async Task<BrowserCommandResult> WithEvidenceAsync(BrowserCommand command, BrowserCommandResult result)
    {
        if (_resourceLimit || _observer.BudgetExceeded)
        {
            return BrowserCommandResult.Fail(BrowserErrorCodes.ResourceLimit);
        }

        var data = result.Data ?? new JsonObject();
        var changed = result.Data is not null;
        var settings = Hooks.Evidence;
        if (command is not TakeScreenshotCommand && result.ErrorCode != BrowserErrorCodes.SessionLost && Hooks.StoreArtifact is not null
            && ((!result.IsOk && settings.ScreenshotOnFailure) || (result.IsOk && settings.ScreenshotPerStep)))
        {
            var page = _current is { IsClosed: false } ? _current : null;
            var evidence = new JsonArray();
            byte[]? bytes = page is null ? null : await MaskedScreenshotAsync(page, false, command.TimeoutMs).ConfigureAwait(false);
            if (bytes is null)
            {
                data["screenshotSkipped"] = true;
            }
            else
            {
                var stored = await Hooks.StoreArtifact(BrowserArtifactKind.Png, bytes, CancellationToken.None).ConfigureAwait(false);
                if (stored.ArtifactId is { } id)
                {
                    evidence.Add(id.ToString("D"));
                }
                else
                {
                    data["screenshotSkipped"] = true;
                }
            }

            if (evidence.Count > 0)
            {
                data["evidence"] = evidence;
            }

            changed = true;
        }

        var traceRef = _pendingTraceRef;
        if (traceRef is { } traceId)
        {
            _pendingTraceRef = null;
            data["traceRef"] = traceId.ToString("D");
            changed = true;
        }

        var downloads = await DrainDownloadsAsync().ConfigureAwait(false);
        if (downloads.Count > 0)
        {
            data["downloads"] = downloads;
            changed = true;
        }

        return changed ? new BrowserCommandResult(result.ErrorCode, data, result.Binary) : result;
    }

    /// <summary>A page crashed (a memory bomb): the session hit its resource limit (BE-C44).</summary>
    private void OnPageCrashed(object? sender, IPage page)
    {
        _resourceLimit = true;
        _logger.LogWarning("Browser session {Session}: a page crashed; the session will be closed with the resource-limit code.", _request.SessionLabel);
    }

    /// <summary>Watches a page's renderer through a CDP session: Playwright's own crash event is not raised when a renderer dies inside an input action (a memory bomb), so the Inspector's targetCrashed event is also listened to (BE-C44).</summary>
    /// <param name="page">The page to watch.</param>
    /// <remarks>
    /// Steps:
    /// 1. Open a CDP session on the page (Playwright's session API; nothing page-controlled is evaluated).
    /// 2. Subscribe to Inspector.targetCrashed and enable the Inspector domain; the event marks the session resource-limited exactly like the page's Crash event.
    /// 3. A failure to attach is logged by type and ignored (the page Crash event and the timeout path still apply).
    /// </remarks>
    private async Task WatchCrashAsync(IPage page)
    {
        try
        {
            var session = await _context.NewCDPSessionAsync(page).ConfigureAwait(false);
            session.Event("Inspector.targetCrashed").OnEvent += (_, _) => OnPageCrashed(this, page);
            await session.SendAsync("Inspector.enable").ConfigureAwait(false);
        }
        catch (PlaywrightException ex)
        {
            _logger.LogDebug("Browser session {Session}: the crash watch could not attach ({FailureType}).", _request.SessionLabel, ex.GetType().Name);
        }
    }

    /// <summary>After an action timeout, tells whether the page's renderer still answers: Playwright does not always raise a crash event when a renderer dies inside an input action, so a page that cannot evaluate a constant within three seconds counts as crashed (BE-C44).</summary>
    /// <returns>True (and the session is marked resource-limited) when the page does not answer; false when it answers or no page is open.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Take the current page; none open means false.
    /// 2. Evaluate the constant "1" in the main frame with a three second bound; an answer means false.
    /// 3. A timeout or a Playwright failure means the renderer is gone or hung: mark the session resource-limited and return true.
    /// </remarks>
    private async Task<bool> IsRendererDeadAsync()
    {
        if (_resourceLimit)
        {
            return true;
        }

        var page = _current;
        if (page is null || page.IsClosed)
        {
            return false;
        }

        try
        {
            await page.MainFrame.EvaluateAsync<int>("() => 1").WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            return false;
        }
        catch (Exception ex) when (ex is TimeoutException or PlaywrightException)
        {
            _resourceLimit = true;
            _logger.LogWarning("Browser session {Session}: the page does not answer after a timeout; the session will be closed with the resource-limit code.", _request.SessionLabel);
            return true;
        }
    }

    /// <summary>A download started: handle it in the background so the page is never blocked.</summary>
    private void OnDownload(object? sender, IDownload download)
    {
        lock (_lock)
        {
            _downloadTasks.Add(HandleDownloadAsync(download, _downloadSizes.Register())); // registered in event order, which is how files are attributed to downloads
        }
    }

    /// <summary>Saves, size-checks, stores and audits one download (BE-C36).</summary>
    /// <param name="download">The download.</param>
    /// <param name="ticket">Its ticket in the session's size tracker.</param>
    /// <remarks>
    /// Steps:
    /// 1. Refuse when downloads are off, no store exists, or the per-session count is spent.
    /// 2. Stream the download into a bounded buffer; past 16 MiB cancel it and report DOWNLOAD_TOO_LARGE (nothing is kept).
    /// 3. Store the bytes as application/octet-stream, audit (host only); the temp path is deleted in finally if it exists.
    /// </remarks>
    private async Task<JsonObject> HandleDownloadAsync(IDownload download, DownloadTicket ticket)
    {
        var host = HostOf(download.Url);
        var temp = Path.Combine(_request.ProfileDirectory, "downloads", Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            if (!_request.AcceptDownloads || Hooks.StoreArtifact is null || Interlocked.Increment(ref _downloadCount) > MaxDownloadsPerSession)
            {
                await download.CancelAsync().ConfigureAwait(false);
                return new JsonObject { ["error"] = BrowserErrorCodes.ActionFailed };
            }

            var content = await ReadDownloadCappedAsync(download, ticket).ConfigureAwait(false);
            if (content is null)
            {
                await AuditDownloadAsync(null, MaxDownloadBytes + 1, host, BrowserErrorCodes.DownloadTooLarge).ConfigureAwait(false);
                return new JsonObject { ["error"] = BrowserErrorCodes.DownloadTooLarge, ["sizeBytes"] = MaxDownloadBytes + 1 };
            }

            var size = (long)content.Length;
            var stored = await Hooks.StoreArtifact(BrowserArtifactKind.Download, content, CancellationToken.None).ConfigureAwait(false);
            await AuditDownloadAsync(stored.ArtifactId, size, host, stored.ArtifactId is null ? stored.UnavailableCode ?? "ARTIFACT_WRITE_FAILED" : null).ConfigureAwait(false);
            return stored.ArtifactId is { } id
                ? new JsonObject { ["artifactId"] = id.ToString("D"), ["sizeBytes"] = size }
                : new JsonObject { ["error"] = stored.UnavailableCode ?? "ARTIFACT_WRITE_FAILED" };
        }
        catch (Exception ex) when (ex is PlaywrightException or IOException)
        {
            _logger.LogWarning("Browser session {Session}: a download failed ({FailureType}).", _request.SessionLabel, ex.GetType().Name);
            return new JsonObject { ["error"] = BrowserErrorCodes.ActionFailed };
        }
        finally
        {
            _downloadSizes.Complete(ticket);
            try
            {
                File.Delete(temp);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogDebug("Browser session {Session}: a download temp file could not be deleted ({FailureType}).", _request.SessionLabel, ex.GetType().Name);
            }
        }
    }

    /// <summary>Reads one download, refusing it as soon as it is known to be over the cap (S5, B4b).</summary>
    /// <param name="download">The download.</param>
    /// <param name="ticket">Its ticket in the session's size tracker.</param>
    /// <returns>The bytes, or null when the download is over the cap (it was cancelled and its partial file removed by the browser).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Downloads run concurrently; each has a ticket, and the size tracker attributes the files of the downloads folder to the tickets by order.
    /// 2. Start a watcher that polls the downloads folder every 100 ms and hands what it sees to the tracker; only when THIS download's own file is over the cap is THIS download cancelled at once (the browser can take a long time to finish and scan a big file, so the cap is enforced WHILE it downloads, not after). Another download's file never cancels this one.
    /// 3. Read the finished download through <see cref="ReadDownloadBoundedAsync"/>, which also enforces the cap while copying; a cancelled download ends the read with an exception that is reported as too large.
    /// </remarks>
    private async Task<byte[]?> ReadDownloadCappedAsync(IDownload download, DownloadTicket ticket)
    {
        using var stopWatching = new CancellationTokenSource();
        var watcher = Task.Run(async () =>
        {
            var folder = Path.Combine(_request.ProfileDirectory, "downloads");
            try
            {
                while (!stopWatching.IsCancellationRequested)
                {
                    if (Directory.Exists(folder))
                    {
                        _downloadSizes.Scan(Directory.EnumerateFiles(folder).Select(f => (f, TryLength(f), TryCreated(f))).ToList(), MaxDownloadBytes);
                    }

                    if (ticket.Oversize)
                    {
                        await download.CancelAsync().ConfigureAwait(false);
                        return;
                    }

                    await Task.Delay(100, stopWatching.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or PlaywrightException or IOException)
            {
                // the watcher is best effort; the bounded read below is the second check
            }
        });
        try
        {
            return await ReadDownloadBoundedAsync(download).ConfigureAwait(false);
        }
        catch (PlaywrightException) when (ticket.Oversize)
        {
            return null;
        }
        finally
        {
            stopWatching.Cancel();
            await watcher.ConfigureAwait(false);
        }
    }

    /// <summary>Gets the creation time of a file in UTC ticks, or 0 when it vanished.</summary>
    private static long TryCreated(string path)
    {
        try
        {
            return new FileInfo(path).CreationTimeUtc.Ticks;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    /// <summary>Gets the length of a file, or 0 when it vanished.</summary>
    private static long TryLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    /// <summary>Reads a download into memory while enforcing the size cap during the read (S5).</summary>
    /// <param name="download">The download.</param>
    /// <returns>The bytes, or null when the download is larger than the cap (it was cancelled; nothing else was kept).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Open the download's read stream.
    /// 2. Copy into a bounded buffer; once more than the cap has been read, cancel the download and return null.
    /// </remarks>
    private static async Task<byte[]?> ReadDownloadBoundedAsync(IDownload download)
    {
        await using var stream = await download.CreateReadStreamAsync().ConfigureAwait(false) ?? throw new IOException("The download has no stream.");
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > MaxDownloadBytes)
            {
                await download.CancelAsync().ConfigureAwait(false);
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>Calls the download audit hook; a failure is logged by type and never changes the outcome.</summary>
    private async Task AuditDownloadAsync(Guid? artifactId, long size, string host, string? reason)
    {
        if (Hooks.DownloadAudit is null)
        {
            return;
        }

        try
        {
            await Hooks.DownloadAudit(artifactId, size, host, reason).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Browser session {Session}: the download audit failed ({FailureType}).", _request.SessionLabel, ex.GetType().Name);
        }
    }

    /// <summary>Downloads a step did not wait for any more (still being finished by the browser); a later step reports them without waiting.</summary>
    private readonly List<Task<JsonObject>> _carriedDownloads = new();

    /// <summary>Waits (bounded, 20 s) for the downloads that started during a command and returns their outcomes (empty when there were none).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Take the downloads that started during this command and the ones carried over from earlier steps.
    /// 2. Wait up to 20 s for the new ones only; carried ones are only checked, never waited for (a stuck browser must not slow every step).
    /// 3. Return every finished outcome; a download still unfinished is carried to the next step instead of being dropped.
    /// </remarks>
    private async Task<JsonArray> DrainDownloadsAsync()
    {
        Task<JsonObject>[] fresh;
        Task<JsonObject>[] carried;
        lock (_lock)
        {
            fresh = _downloadTasks.ToArray();
            _downloadTasks.Clear();
            carried = _carriedDownloads.ToArray();
            _carriedDownloads.Clear();
        }

        var array = new JsonArray();
        if (fresh.Length > 0)
        {
            await Task.WhenAny(Task.WhenAll(fresh), Task.Delay(TimeSpan.FromSeconds(20))).ConfigureAwait(false);
        }

        var all = carried.Concat(fresh).ToArray();
        foreach (var task in all.Where(t => t.IsCompletedSuccessfully))
        {
            array.Add(task.Result);
        }

        var unfinished = all.Where(t => !t.IsCompleted).ToArray();
        if (unfinished.Length > 0)
        {
            lock (_lock)
            {
                _carriedDownloads.AddRange(unfinished);
            }
        }

        return array;
    }
}
