// File: PlaywrightBrowserSession.cs
// One live browser session over Playwright (BE-C09, BE-C10, BE-C12, BE-C13, BE-C15, BE-C25, BE-C26): ONE Chromium process with ONE context in a fresh profile, reached
// only through the session's egress proxy. This file holds the lifecycle and the cross-cutting rules; the element and reading commands are in the partial files.
//   * Second layer of outbound control: a context route checks the scheme and host of every request with the SAME policy object the proxy uses (no DNS) and aborts a
//     refusal with "blockedbyclient"; the proxy remains the boundary (BE-C02), proven alone by the tests.
//   * Every page of the context is tracked (popups included, BE-C13): inherits proxy and route, counts toward the page cap, and after every main-frame navigation its URL
//     must be about:blank or an outbound-allowed http(s) URL (BE-C12) or the page is closed.
//   * Dialogs are held until a handle_dialog command (or auto-dismissed after 20 s so a page cannot hang forever); a page-initiated file chooser is cancelled (no listener
//     ever sets files here, BE-C43).
//   * Nothing page-side is logged: no console, page error, request, response, dialog text or download URL is subscribed to or written (BE-C26). Failures are logged by
//     exception type and stable code only; no exception text leaves this class (BE-C25).
// The driver is shared, but nothing else is: a session owns its browser process, profile folder and proxy credential.

using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Network;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;

namespace AgentPlatform.BrowserEngine.Playwright;

/// <summary>A browser session driven through Playwright.</summary>
internal sealed partial class PlaywrightBrowserSession : IBrowserSession
{
    private static readonly TimeSpan DialogAutoDismiss = TimeSpan.FromSeconds(20);

    private readonly IBrowserContext _context;
    private readonly BrowserLaunchRequest _request;
    private readonly ILogger _logger;
    private readonly bool _routeLayer;
    private readonly object _lock = new();
    private readonly List<IPage> _pages = new();
    private readonly Dictionary<IPage, string> _tabIds = new();
    private readonly EgressObserver _observer;
    private IPage? _current;
    private int _nextTab;
    private PendingDialog? _dialog;
    private TaskCompletionSource _dialogSignal = NewSignal();
    private bool _closed;
    private volatile bool _lost;

    /// <summary>Creates the session over a launched context.</summary>
    /// <param name="context">The persistent context.</param>
    /// <param name="request">The launch request (policy, observer, limits).</param>
    /// <param name="logger">Logger (codes and ids only).</param>
    /// <param name="routeLayer">Whether the route layer is on (always true outside engine tests).</param>
    public PlaywrightBrowserSession(IBrowserContext context, BrowserLaunchRequest request, ILogger logger, bool routeLayer)
    {
        _context = context;
        _request = request;
        _logger = logger;
        _routeLayer = routeLayer;
        _observer = request.Observer;
        _context.Close += OnContextClosed;
        if (_context.Browser is { } browser)
        {
            browser.Disconnected += OnBrowserDisconnected;
        }
    }

    /// <inheritdoc/>
    public event Action? Lost;

    /// <summary>The context closed by itself (the browser process exited or crashed, or the driver connection ended): mark the session lost.</summary>
    private void OnContextClosed(object? sender, IBrowserContext context) => MarkLost();

    /// <summary>The browser disconnected from the driver: mark the session lost.</summary>
    private void OnBrowserDisconnected(object? sender, IBrowser browser) => MarkLost();

    /// <summary>Marks the session lost once, when it was not closed on purpose, and tells the owner so it can close what is left.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Ignore the event when the session was closed on purpose or is already marked lost.
    /// 2. Log the code only (no exception text exists here), then raise <see cref="Lost"/> on a pool thread; a handler failure is logged by type and ignored.
    /// 3. Nothing is reopened and no command is replayed: the next command answers BROWSER_SESSION_LOST.
    /// </remarks>
    private void MarkLost()
    {
        if (_closed || _lost)
        {
            return;
        }

        _lost = true;
        _logger.LogWarning("Browser session {Session}: the browser was lost ({Code}).", _request.SessionLabel, BrowserErrorCodes.SessionLost);
        var handler = Lost;
        if (handler is null)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            try
            {
                handler();
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Browser session {Session}: the lost handler raised {FailureType}.", _request.SessionLabel, ex.GetType().Name);
            }
        });
    }

    /// <inheritdoc/>
    public string? CurrentUrl
    {
        get
        {
            lock (_lock)
            {
                return (_current is { IsClosed: false } ? _current : _pages.LastOrDefault(p => !p.IsClosed))?.Url;
            }
        }
    }

    /// <inheritdoc/>
    public int PageCount
    {
        get
        {
            lock (_lock)
            {
                return _pages.Count;
            }
        }
    }

    /// <summary>Installs the init script, the route layer and the page tracking, and registers the first page.</summary>
    /// <returns>A task that completes when the session is ready.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Add the constant init script (removes WebRTC and WebTransport) before any page runs.
    /// 2. Route every request through the policy (second layer) unless the test switch turned it off.
    /// 3. Track new pages (popups) and register the pages that already exist.
    /// </remarks>
    public async Task InitialiseAsync()
    {
        await _context.AddInitScriptAsync(BrowserLaunchProfile.InitScript).ConfigureAwait(false);
        if (_routeLayer)
        {
            await _context.RouteAsync("**/*", RouteAsync).ConfigureAwait(false);
        }

        _context.Page += OnNewPage;
        foreach (var page in _context.Pages)
        {
            Register(page);
        }

        _observer.ByteBudget = Hooks.ByteBudget > 0 ? Hooks.ByteBudget : 256L * 1024 * 1024;
        await StartTraceAsync().ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse with BROWSER_SESSION_LOST when the session is closed or was lost (browser process exit, crash, disconnect).
    /// 2. Run the command with a hard deadline of its budget plus a margin; remember how many requests were refused before it started.
    /// 3. A caller cancellation propagates; any other exception is mapped to a fixed code (a missing element is checked first for a timeout) and logged by type only.
    /// </remarks>
    public async Task<BrowserCommandResult> ExecuteAsync(BrowserCommand command, CancellationToken cancellationToken)
    {
        var result = await ExecuteCoreAsync(command, cancellationToken).ConfigureAwait(false);
        if (_closed || result.ErrorCode == BrowserErrorCodes.SessionLost)
        {
            return result;
        }

        if (_request.AcceptDownloads && command is ClickCommand)
        {
            await Task.Delay(400, CancellationToken.None).ConfigureAwait(false); // a click that starts a download raises the event just after it returns
        }

        return await WithEvidenceAsync(command, result).ConfigureAwait(false);
    }

    /// <summary>Runs one command with its hard deadline and error mapping (the evidence is added by <see cref="ExecuteAsync"/>).</summary>
    private async Task<BrowserCommandResult> ExecuteCoreAsync(BrowserCommand command, CancellationToken cancellationToken)
    {
        if (_closed || _lost)
        {
            return BrowserCommandResult.Fail(BrowserErrorCodes.SessionLost);
        }

        if (_resourceLimit || _observer.BudgetExceeded)
        {
            return BrowserCommandResult.Fail(BrowserErrorCodes.ResourceLimit);
        }

        var refusalsBefore = _observer.RefusedTotal;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(Math.Max(1000, command.TimeoutMs) + 15_000));
        try
        {
            return await DispatchAsync(command, refusalsBefore, deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            if (await IsRendererDeadAsync().ConfigureAwait(false))
            {
                return BrowserCommandResult.Fail(BrowserErrorCodes.ResourceLimit);
            }

            return BrowserCommandResult.Fail(BrowserErrorCodes.ActionTimeout);
        }
        catch (Exception ex)
        {
            var refused = _observer.RefusedTotal > refusalsBefore;
            var elementMissing = ex is TimeoutException || ex.Message.Contains("Timeout", StringComparison.Ordinal) ? await IsTargetMissingAsync(command).ConfigureAwait(false) : (bool?)null;
            var code = BrowserErrorMapper.Map(ex, refused, elementMissing);
            if (code == BrowserErrorCodes.SessionLost && _resourceLimit)
            {
                code = BrowserErrorCodes.ResourceLimit; // a renderer that died under the cap is the resource limit, not a lost browser (BE-C44)
            }
            else if (_lost && code != BrowserErrorCodes.OutboundBlocked)
            {
                code = BrowserErrorCodes.SessionLost; // the browser went away while the command ran: whatever the driver said, the session is lost
            }

            if (code == BrowserErrorCodes.ActionTimeout && await IsRendererDeadAsync().ConfigureAwait(false))
            {
                code = BrowserErrorCodes.ResourceLimit; // a renderer that died or hung under the cap (a memory bomb) never answers: the session hit its resource limit (BE-C44)
            }

            _logger.LogWarning("Browser session {Session}: {Operation} failed with {Code} ({FailureType}).", _request.SessionLabel, command.OperationKey, code, ex.GetType().Name);
            return BrowserCommandResult.Fail(code);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Mark closed so later commands answer BROWSER_SESSION_LOST.
    /// 2. Close the context (which ends the browser process and its helpers); a failure is logged by type only.
    /// </remarks>
    public async Task CloseAsync()
    {
        if (_closed)
        {
            return;
        }

        await StopTraceChunkAsync().ConfigureAwait(false); // a trace still running is stored, never lost (no secure value was typed while it ran, BE-C30)
        _closed = true;
        try
        {
            await _context.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Browser session {Session}: close raised {FailureType}.", _request.SessionLabel, ex.GetType().Name);
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync() => await CloseAsync().ConfigureAwait(false);

    /// <summary>Checks one request against the policy with no DNS (second layer, BE-C05).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Decide the request URL with the session's egress policy (no DNS).
    /// 2. Allowed: continue it. Refused: count it by host and abort with blockedbyclient.
    /// </remarks>
    private async Task RouteAsync(IRoute route)
    {
        var decision = _request.Policy.DecideUrl(route.Request.Url);
        if (decision.Allowed)
        {
            await route.ContinueAsync().ConfigureAwait(false);
            return;
        }

        _observer.RecordRefusal(decision.Host, decision.Reason ?? "REFUSED");
        await route.AbortAsync("blockedbyclient").ConfigureAwait(false);
    }

    /// <summary>A popup or new window appeared.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Close a page that would exceed the page cap.
    /// 2. Otherwise track it and make it the current page.
    /// </remarks>
    private void OnNewPage(object? sender, IPage page)
    {
        lock (_lock)
        {
            if (_pages.Count >= _request.MaxPages)
            {
                _ = CloseQuietlyAsync(page);
                return;
            }

            Register(page);
            _current = page;
        }
    }

    /// <summary>Starts tracking a page: ids, dialog and navigation handlers, file chooser cancel.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Give the page a tab id and add it to the list (once).
    /// 2. Attach the dialog, file chooser, close and navigation handlers; none reads page content.
    /// </remarks>
    private void Register(IPage page)
    {
        lock (_lock)
        {
            if (_tabIds.ContainsKey(page))
            {
                return;
            }

            _tabIds[page] = "t" + (++_nextTab);
            _pages.Add(page);
            _current ??= page;
        }

        page.Dialog += OnDialog;
        page.Crash += OnPageCrashed;
        _ = WatchCrashAsync(page);
        if (_request.AcceptDownloads)
        {
            page.Download += OnDownload;
        }

        page.FileChooser += (_, _) => { /* a listener that never sets files cancels the chooser (BE-C43) */ };
        page.Close += OnPageClosed;
        page.FrameNavigated += OnFrameNavigated;
    }

    /// <summary>A page closed: forget it.</summary>
    private void OnPageClosed(object? sender, IPage page)
    {
        lock (_lock)
        {
            _pages.Remove(page);
            _tabIds.Remove(page);
            if (ReferenceEquals(_current, page))
            {
                _current = _pages.LastOrDefault();
            }
        }
    }

    /// <summary>A frame navigated: a main frame must stay on an acceptable URL (BE-C12).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Ignore sub-frames and the browser's own error page.
    /// 2. A main frame on a URL that is not about:blank or an allowed http(s) URL is counted and its page is closed.
    /// </remarks>
    private void OnFrameNavigated(object? sender, IFrame frame)
    {
        var page = frame.Page;
        if (!ReferenceEquals(frame, page.MainFrame) || frame.Url.StartsWith("chrome-error:", StringComparison.Ordinal))
        {
            return;
        }

        if (!BrowserNavigationRules.IsAcceptablePageUrl(frame.Url, _request.Policy))
        {
            _observer.RecordRefusal(HostOf(frame.Url), "PAGE_URL");
            _ = CloseQuietlyAsync(page);
        }
    }

    /// <summary>A dialog opened: hold it for handle_dialog, auto-dismiss after a while.</summary>
    private void OnDialog(object? sender, IDialog dialog)
    {
        var pending = new PendingDialog(dialog);
        lock (_lock)
        {
            _dialog = pending;
        }

        _dialogSignal.TrySetResult();
        _ = AutoDismissAsync(pending);
    }

    /// <summary>Dismisses a dialog nobody handled, so the page cannot hang for ever.</summary>
    private async Task AutoDismissAsync(PendingDialog pending)
    {
        await Task.Delay(DialogAutoDismiss).ConfigureAwait(false);
        if (pending.TryTake())
        {
            try
            {
                await pending.Dialog.DismissAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogDebug("Browser session {Session}: dialog auto-dismiss raised {FailureType}.", _request.SessionLabel, ex.GetType().Name);
            }
        }
    }

    /// <summary>Closes a page and swallows any failure.</summary>
    private async Task CloseQuietlyAsync(IPage page)
    {
        try
        {
            await page.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogDebug("Browser session {Session}: page close raised {FailureType}.", _request.SessionLabel, ex.GetType().Name);
        }
    }

    /// <summary>Returns the current page, choosing the last open one or opening a blank page when none is left.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Return the current page when it is open.
    /// 2. Else take the last open page.
    /// 3. Else open a blank page so the session stays usable.
    /// </remarks>
    private async Task<IPage> CurrentPageAsync()
    {
        lock (_lock)
        {
            if (_current is { IsClosed: false })
            {
                return _current;
            }

            _current = _pages.LastOrDefault(p => !p.IsClosed);
            if (_current is not null)
            {
                return _current;
            }
        }

        var page = await _context.NewPageAsync().ConfigureAwait(false);
        Register(page);
        lock (_lock)
        {
            _current = page;
        }

        return page;
    }

    /// <summary>The host of a URL for a coalesced log line (host only); empty when unparsable.</summary>
    private static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.IdnHost : string.Empty;

    /// <summary>Creates a fresh dialog signal.</summary>
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>One held dialog.</summary>
    private sealed class PendingDialog
    {
        private int _taken;

        /// <summary>Creates the holder.</summary>
        /// <param name="dialog">The dialog.</param>
        public PendingDialog(IDialog dialog) => Dialog = dialog;

        /// <summary>The dialog.</summary>
        public IDialog Dialog { get; }

        /// <summary>Claims the dialog once (handle or auto-dismiss, never both).</summary>
        /// <returns>True for the first caller.</returns>
        public bool TryTake() => Interlocked.Exchange(ref _taken, 1) == 0;
    }
}
