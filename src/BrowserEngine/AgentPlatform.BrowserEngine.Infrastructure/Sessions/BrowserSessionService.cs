// File: BrowserSessionService.cs
// Owns the lifecycle of browser sessions in this Runner process (BE-C15, BE-C16, BE-C17, BE-C41, BE-C42): open one (capacity slot, fresh random profile folder, own egress
// proxy with its own credential, own browser process and context), find it again for later steps through the registry, and close it on every exit path: explicit close,
// run end, cancel, failure, idle timeout, maximum lifetime and Runner shutdown. A close always (1) removes the entry so no later call can reach the session, (2) closes the
// browser, (3) stops the proxy, (4) deletes the profile folder, and (5) records the close with its fixed reason. Nothing here reopens a lost session: a session that is not in
// the registry is gone for good (BE-C17). At start every leftover profile folder under the work root is deleted (BE-C42); the work root belongs to ONE Runner process.

using AgentPlatform.BrowserEngine.Application.Execution;
using AgentPlatform.BrowserEngine.Application.Network;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.Network;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.BrowserEngine.Infrastructure.Sessions;

/// <summary>What opening a session returned.</summary>
/// <param name="Entry">The registered session.</param>
public sealed record OpenedBrowserSession(BrowserSessionEntry Entry);

/// <summary>Opens, finds and closes browser sessions.</summary>
public sealed class BrowserSessionService : IBrowserRunLifecycle
{
    private readonly IBrowserEngine _engine;
    private readonly IBrowserHostResolver _resolver;
    private readonly BrowserAddressClassifier _classifier;
    private readonly BrowserSessionRegistry _registry;
    private readonly BrowserCapacityLimiter _limiter;
    private readonly BrowserEngineOptions _options;
    private readonly BrowserEnvironment _environment;
    private readonly IBrowserSessionAudit _audit;
    private readonly IFreeMemoryProbe _memory;
    private readonly ILogger<BrowserSessionService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="engine">The engine seam.</param>
    /// <param name="resolver">Resolves names for the proxies.</param>
    /// <param name="classifier">Judges resolved addresses.</param>
    /// <param name="registry">The live sessions.</param>
    /// <param name="limiter">The concurrency limits.</param>
    /// <param name="options">The operator options.</param>
    /// <param name="environment">The environment.</param>
    /// <param name="audit">The lifecycle audit seam.</param>
    /// <param name="logger">Logger (ids and codes only).</param>
    public BrowserSessionService(
        IBrowserEngine engine, IBrowserHostResolver resolver, BrowserAddressClassifier classifier, BrowserSessionRegistry registry, BrowserCapacityLimiter limiter,
        BrowserEngineOptions options, BrowserEnvironment environment, IBrowserSessionAudit audit, ILogger<BrowserSessionService> logger, IFreeMemoryProbe? memory = null)
    {
        _memory = memory ?? new SystemFreeMemoryProbe();
        _engine = engine;
        _resolver = resolver;
        _classifier = classifier;
        _registry = registry;
        _limiter = limiter;
        _options = options;
        _environment = environment;
        _audit = audit;
        _logger = logger;
    }

    /// <summary>The folder under which every session's profile folder is created.</summary>
    public string WorkRoot => string.IsNullOrWhiteSpace(_options.WorkRoot) ? Path.Combine(Path.GetTempPath(), "agentplatform-browser") : Path.GetFullPath(_options.WorkRoot);

    /// <summary>The live-session table (tests and the tool runtime read it).</summary>
    public BrowserSessionRegistry Registry => _registry;

    /// <summary>Opens a session.</summary>
    /// <param name="binding">Tenant, project, run and connection (from the validated run and the pinned tool).</param>
    /// <param name="revisionId">The active revision the session is opened from.</param>
    /// <param name="nodeId">The node that opens it.</param>
    /// <param name="mode">Per run or per node.</param>
    /// <param name="kind">The browser kind.</param>
    /// <param name="policy">The session's egress policy.</param>
    /// <param name="acceptDownloads">Whether downloads are on.</param>
    /// <param name="hooks">Evidence settings, the store and download audit functions of the run, and the byte budget; null for none.</param>
    /// <param name="auditContext">Who and where the engine audit events belong (the outbound refusals of this session use it).</param>
    /// <param name="cancellationToken">Cancels the launch.</param>
    /// <returns>The registered session; null when a capacity limit was reached (BROWSER_BUSY, nothing was started).</returns>
    /// <exception cref="BrowserEngineException">The launch failed or the memory floor refused it (BROWSER_LOW_MEMORY); only a stable code.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Refuse with BROWSER_LOW_MEMORY (a BrowserEngineException, nothing started) when the free memory is under the floor; reserve a launch slot under the per-Runner, per-tenant and per-run limits; none means null (BROWSER_BUSY).
    /// 2. Create a fresh random profile folder under the work root, start the session's proxy (own credential), and launch the engine.
    /// 3. On any failure stop the proxy, delete the folder and release the slot, then rethrow.
    /// 4. Register the session under a new 128-bit handle, release the slot, and record the open.
    /// </remarks>
    public async Task<OpenedBrowserSession?> OpenAsync(
        BrowserSessionBinding binding, Guid revisionId, string nodeId, BrowserSessionMode mode, BrowserKind kind, BrowserEgressPolicy policy, bool acceptDownloads, BrowserSessionHooks? hooks, BrowserAuditContext auditContext, CancellationToken cancellationToken)
    {
        if (_options.MinFreeMemoryMegabytes > 0 && _memory.FreeMegabytes() < _options.MinFreeMemoryMegabytes)
        {
            _logger.LogWarning("Browser launch refused for run {RunId}: free memory is under the floor.", binding.RunId);
            throw new BrowserEngineException(BrowserErrorCodes.LowMemory);
        }

        using var reservation = _limiter.TryReserve(binding.TenantId, binding.RunId);
        if (reservation is null)
        {
            return null;
        }

        var handle = BrowserSessionRegistry.NewHandle();
        var label = handle[..8];
        var profile = Path.Combine(WorkRoot, "p" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(profile);
        var observer = new EgressObserver();
        observer.FirstRefusalOfHost += (host, reason) =>
        {
            _logger.LogInformation("Browser session {Session} refused outbound requests to host {Host} ({Reason}); further refusals of this host are only counted.", label, host, reason);
            _ = RecordOutboundRefusalAsync(new BrowserOutboundRefusal(auditContext, label, host, reason)); // once per session and host (BE-C56)
        };
        var proxy = new BrowserEgressProxy(policy, _resolver, _classifier, observer, _logger);
        IBrowserSession session;
        try
        {
            proxy.Start();
            var headed = _options.Headed && _environment.AllowsHeaded;
            session = await _engine.LaunchAsync(
                new BrowserLaunchRequest(label, profile, "127.0.0.1", proxy.Port, proxy.Username, proxy.Password, kind, headed, acceptDownloads, policy, observer, _options.EffectivePagesPerSession(), hooks is null ? new BrowserSessionHooks { ByteBudget = _options.EffectiveSessionByteBudget() } : hooks, _options.EffectiveRendererHeapMegabytes()),
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await proxy.DisposeAsync().ConfigureAwait(false);
            DeleteProfile(profile);
            throw;
        }

        session.Lost += () => _ = CloseLostAsync(handle, binding, mode == BrowserSessionMode.PerNode ? nodeId : null); // a lost browser closes what is left at once (registry entry, proxy, profile folder, one close audit); nothing reopens it
        var entry = new BrowserSessionEntry(handle, binding, revisionId, nodeId, mode, session, profile, () => proxy.DisposeAsync().AsTask(), observer, DateTime.UtcNow);
        _registry.Add(entry);
        try
        {
            await _audit.OpenedAsync(new BrowserSessionOpened(binding.TenantId, binding.ProjectId, binding.RunId, nodeId, binding.ConnectionId, revisionId, label, mode, auditContext.Capability), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // BE-C56: the open record is REQUIRED; without it the session is closed and the step fails with the fixed audit code (no exception text escapes).
            _logger.LogError("The audit record of browser session {Session} could not be written ({FailureType}); the session was closed.", label, ex.GetType().Name);
            await CloseEntryAsync(entry, "failure").ConfigureAwait(false);
            throw new BrowserEngineException(BrowserErrorCodes.AuditFailed);
        }
        catch
        {
            await CloseEntryAsync(entry, "failure").ConfigureAwait(false);
            throw;
        }

        _registry.ForgetLost(binding.RunId, binding.ConnectionId); // a fresh session for this run and connection: an earlier crash no longer speaks for it
        return new OpenedBrowserSession(entry);
    }

    /// <summary>Closes a session whose browser was lost; a no-op when it is already closed. Never throws.</summary>
    /// <param name="handle">The session handle.</param>
    /// <param name="binding">What the session was bound to.</param>
    /// <remarks>
    /// Steps:
    /// 0. Remember the handle as lost (so the next call that names it is a platform fault, not "no such session").
    /// 1. Remove the entry, close the session, stop the proxy, delete the profile folder and record ONE close with the reason "failure" (the same path as every close).
    /// 2. A failure is logged by type only; the next command on the handle is refused as a missing session or answered BROWSER_SESSION_LOST.
    /// </remarks>
    private async Task CloseLostAsync(string handle, BrowserSessionBinding binding, string? lostNodeId)
    {
        try
        {
            _registry.MarkLost(handle, binding, lostNodeId);
            await CloseAsync(handle, "failure").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Closing a lost browser session raised {FailureType}.", ex.GetType().Name);
        }
    }

    /// <summary>Writes the coalesced outbound-refusal audit event; a failure is logged by type and never reaches the page or the step.</summary>
    private async Task RecordOutboundRefusalAsync(BrowserOutboundRefusal refusal)
    {
        try
        {
            await _audit.OutboundRefusedAsync(refusal).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("An outbound refusal audit record failed ({FailureType}).", ex.GetType().Name);
        }
    }

    /// <summary>Closes one session by handle (a no-op when it is already gone).</summary>
    /// <param name="handle">The handle.</param>
    /// <param name="reason">The fixed close reason.</param>
    /// <returns>A task that completes when the session is closed.</returns>
    public async Task CloseAsync(string handle, string reason)
    {
        if (_registry.Remove(handle) is { } entry)
        {
            await CloseEntryAsync(entry, reason, alreadyRemoved: true).ConfigureAwait(false);
        }
    }

    /// <inheritdoc/>
    public async Task CloseRunAsync(Guid runId, string reason)
    {
        foreach (var entry in _registry.ForRun(runId))
        {
            await CloseAsync(entry.Handle, reason).ConfigureAwait(false);
        }

        _registry.ForgetLost(runId);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: close every live PerNode session of the node; then drop the lost markers that node's crashed PerNode sessions left (they are already closed, so the loop above never sees them), so a later node of the run is not answered with a stale platform fault.</remarks>
    public async Task CloseNodeAsync(Guid runId, string nodeId)
    {
        foreach (var entry in _registry.ForNode(runId, nodeId))
        {
            await CloseAsync(entry.Handle, "nodeEnd").ConfigureAwait(false);
        }

        _registry.ForgetLostForNode(runId, nodeId);
    }

    /// <summary>Closes every session that outlived its idle time or its maximum lifetime.</summary>
    /// <param name="nowUtc">The current time.</param>
    /// <returns>The number of sessions closed.</returns>
    public async Task<int> ReapExpiredAsync(DateTime nowUtc)
    {
        var expired = _registry.Expired(nowUtc, _options.EffectiveIdleTimeout(), _options.EffectiveMaxLifetime());
        foreach (var (entry, reason) in expired)
        {
            await CloseAsync(entry.Handle, reason).ConfigureAwait(false);
        }

        return expired.Count;
    }

    /// <summary>Closes every session (Runner shutdown).</summary>
    /// <returns>A task that completes when every session is closed.</returns>
    public async Task CloseAllAsync()
    {
        foreach (var entry in _registry.All())
        {
            await CloseAsync(entry.Handle, "shutdown").ConfigureAwait(false);
        }
    }

    /// <summary>The names of the engine's own profile folders: "p" and 32 lower-case hex digits (see OpenAsync).</summary>
    private static readonly System.Text.RegularExpressions.Regex ProfileFolderName = new("^p[0-9a-f]{32}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Tells whether a folder name is one of the engine's own profile folders.</summary>
    /// <param name="name">The folder name (no path).</param>
    /// <returns>True for "p" followed by 32 lower-case hex digits.</returns>
    public static bool IsProfileFolderName(string name) => ProfileFolderName.IsMatch(name);

    /// <summary>Deletes every leftover profile folder under the work root (BE-C42). Called at Runner start, before any session exists.</summary>
    /// <returns>The number of folders deleted.</returns>
    /// <exception cref="InvalidOperationException">The work root is a filesystem root (a misconfiguration the Runner refuses to start with).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Refuse a work root that is a filesystem root (nothing is deleted).
    /// 2. Delete only direct sub-folders whose name matches the engine's own profile pattern; any other folder or file is left alone.
    /// </remarks>
    public int PurgeWorkRoot()
    {
        var root = WorkRoot;
        if (string.Equals(Path.GetPathRoot(root)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("The browser work root must not be a filesystem root.");
        }

        if (!Directory.Exists(root))
        {
            return 0;
        }

        var deleted = 0;
        foreach (var folder in Directory.EnumerateDirectories(root).Where(f => IsProfileFolderName(Path.GetFileName(f))))
        {
            if (DeleteProfile(folder, attempts: 1))
            {
                deleted++;
            }
        }

        return deleted;
    }

    /// <summary>Closes an entry: browser, proxy, folder, record. Never throws.</summary>
    private async Task CloseEntryAsync(BrowserSessionEntry entry, string reason, bool alreadyRemoved = false)
    {
        if (!alreadyRemoved)
        {
            _registry.Remove(entry.Handle);
        }

        var pages = 0;
        try
        {
            pages = entry.Session.PageCount;
            await entry.Session.CloseAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Browser session {Session}: closing the browser raised {FailureType}.", entry.LogLabel, ex.GetType().Name);
        }

        try
        {
            await entry.StopProxy().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Browser session {Session}: stopping the proxy raised {FailureType}.", entry.LogLabel, ex.GetType().Name);
        }

        DeleteProfile(entry.ProfileDirectory);
        await _audit.ClosedAsync(new BrowserSessionClosed(
            entry.Binding.TenantId, entry.Binding.ProjectId, entry.Binding.RunId, entry.Binding.ConnectionId, entry.LogLabel, reason, (long)(DateTime.UtcNow - entry.OpenedUtc).TotalMilliseconds, pages, entry.Observer.RefusedTotal)).ConfigureAwait(false);
    }

    /// <summary>Deletes a profile folder, retrying briefly while the browser releases its files.</summary>
    /// <param name="path">The folder.</param>
    /// <param name="attempts">How many times to try (200 ms apart); the start-up purge tries once so a folder that another live process still holds is skipped, not waited for.</param>
    /// <returns>True when the folder is gone.</returns>
    private bool DeleteProfile(string path, int attempts = 15)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(200);
            }
        }

        _logger.LogWarning("A browser profile folder could not be deleted; it is purged at the next Runner start.");
        return false;
    }
}
