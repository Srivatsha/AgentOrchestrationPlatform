// File: BrowserStartPageProbe.cs
// The start-page probe of the Browser connection wizard's Test step (build-browser-connection-wizard A2; threat model credential-logins.md, section "The start-page probe").
// The Runner's ConnectionTestWorker hands a BrowserOpen row (reloaded from its ids and the claimed tenant) to this probe. It opens the start page ONCE in a fresh browser through the
// SAME launch path as a tool session (BrowserSessionService.OpenAsync: memory floor, capacity limiter, fresh random profile folder, per-session egress proxy with the fixed protections, the
// engine seam), with NO credential, NO evidence (screenshots, trace and the artifact store are off), NO downloads, a 20 second limit, and CLOSES the browser on every path.
// What it returns is only a fixed result code, the main document's HTTP status, the elapsed milliseconds and sameOrigin (true when the final page's origin equals the start URL's
// origin; a login is typed only on the start origin, so the Console warns when it is false). It never keeps or returns a page text, title, URL path or query: the final URL is reduced
// to an origin comparison here and dropped. Result codes: OK, HTTP_STATUS (the page answered with a status of 400 or more), BROWSER_NAVIGATION_FAILED, BROWSER_BLOCKED (a fixed
// protection refused the address), BROWSER_BUSY (no capacity or memory), BROWSER_UNAVAILABLE (engine not registered or the browser could not start).

using System.Diagnostics;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Infrastructure.DependencyInjection;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.BrowserEngine.Infrastructure.Sessions;

/// <summary>What the start-page probe found. Nothing of the page itself.</summary>
/// <param name="Code">OK, HTTP_STATUS, BROWSER_NAVIGATION_FAILED, BROWSER_BLOCKED, BROWSER_BUSY or BROWSER_UNAVAILABLE.</param>
/// <param name="HttpStatus">The main document's HTTP status, or null when the page never answered.</param>
/// <param name="ElapsedMs">Elapsed milliseconds from the start of the probe.</param>
/// <param name="SameOrigin">True when the final page's origin equals the start URL's origin; null when no page was reached.</param>
public sealed record BrowserStartPageResult(string Code, int? HttpStatus, int ElapsedMs, bool? SameOrigin);

/// <summary>Opens a connection's start page once, without any login, and reports whether it loaded.</summary>
public interface IBrowserStartPageProbe
{
    /// <summary>Probes one start URL.</summary>
    /// <param name="tenantId">The claimed row's tenant.</param>
    /// <param name="connectionId">The connection (audit and capacity only).</param>
    /// <param name="revisionId">The revision whose base URL is the start URL.</param>
    /// <param name="probeId">The test row id (used as the session's run id for the capacity limits and the audit).</param>
    /// <param name="startUrl">The revision's start URL (the Runner reloads it from the revision; never from the row).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result; never throws for a browser or policy failure.</returns>
    Task<BrowserStartPageResult> ProbeAsync(Guid tenantId, Guid connectionId, Guid revisionId, Guid probeId, string startUrl, CancellationToken cancellationToken);
}

/// <summary>Implements <see cref="IBrowserStartPageProbe"/> over the engine's session service.</summary>
public sealed class BrowserStartPageProbe : IBrowserStartPageProbe
{
    /// <summary>The navigation limit in milliseconds.</summary>
    public const int TimeoutMs = 20_000;

    private readonly BrowserSessionService _sessions;
    private readonly BrowserEngineRegistration _registration;
    private readonly BrowserEngineOptions _options;
    private readonly BrowserEnvironment _environment;
    private readonly PlatformEndpointSet _platformEndpoints;
    private readonly ILogger<BrowserStartPageProbe> _logger;

    /// <summary>Creates the probe.</summary>
    /// <param name="sessions">The session service (the same launch path as tool sessions).</param>
    /// <param name="registration">The engine registration check.</param>
    /// <param name="options">The engine options.</param>
    /// <param name="environment">The environment (plain http only in Development or Test).</param>
    /// <param name="platformEndpoints">The platform's own endpoints, which no page may reach.</param>
    /// <param name="logger">Logger (codes only).</param>
    public BrowserStartPageProbe(
        BrowserSessionService sessions, BrowserEngineRegistration registration, BrowserEngineOptions options, BrowserEnvironment environment, PlatformEndpointSet platformEndpoints, ILogger<BrowserStartPageProbe> logger)
    {
        _sessions = sessions;
        _registration = registration;
        _options = options;
        _environment = environment;
        _platformEndpoints = platformEndpoints;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. An engine that is not registered, or a start URL the fixed protections refuse before any browser starts, answers at once (BROWSER_UNAVAILABLE, BROWSER_BLOCKED).
    /// 2. Open a session through the session service (no evidence, no artifact store, no downloads, per-node lifetime); no capacity is BROWSER_BUSY; free memory under the floor is BROWSER_LOW_MEMORY; any other launch failure is BROWSER_UNAVAILABLE.
    /// 3. Navigate once with the 20 second limit and the probe operation (the adapter returns only the final URL and the main document's HTTP status).
    /// 4. In a finally, close the session on every path (success, failure, cancellation, exception): browser, proxy and profile folder.
    /// 5. Map the command result to a fixed code; reduce the final URL to a same-origin flag; a status of 400 or more is HTTP_STATUS. Nothing else is kept.
    /// </remarks>
    public async Task<BrowserStartPageResult> ProbeAsync(Guid tenantId, Guid connectionId, Guid revisionId, Guid probeId, string startUrl, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        BrowserStartPageResult Done(string code, int? status = null, bool? sameOrigin = null) => new(code, status, (int)Math.Min(clock.ElapsedMilliseconds, int.MaxValue), sameOrigin);
        if (!_registration.IsRegistered)
        {
            return Done("BROWSER_UNAVAILABLE");
        }

        var policy = new BrowserEgressPolicy(_environment.AllowsPlainHttp, FixedDestinationProtections.IsDevelopment(_environment.Name), _platformEndpoints);
        if (!SecureTextOrigin.TryFromStartUrl(startUrl, out var startOrigin) || !BrowserNavigationRules.IsAcceptableTarget(startUrl, policy))
        {
            return Done("BROWSER_BLOCKED");
        }

        var binding = new BrowserSessionBinding(tenantId, Guid.Empty, probeId, connectionId);
        var audit = new BrowserAuditContext(tenantId, Guid.Empty, probeId, "start-page-probe", connectionId, revisionId);
        var hooks = new BrowserSessionHooks { Evidence = new BrowserEvidenceSettings(false, false, false), ByteBudget = _options.EffectiveSessionByteBudget() };
        OpenedBrowserSession? opened;
        try
        {
            opened = await _sessions.OpenAsync(binding, revisionId, "start-page-probe", BrowserSessionMode.PerNode, BrowserKind.Chromium, policy, false, hooks, audit, cancellationToken).ConfigureAwait(false);
        }
        catch (BrowserEngineException ex)
        {
            _logger.LogWarning("Start-page probe {ProbeId}: the browser could not start ({Code}).", probeId, ex.Code);
            return Done(ex.Code == BrowserErrorCodes.LowMemory ? "BROWSER_LOW_MEMORY" : "BROWSER_UNAVAILABLE");
        }

        if (opened is null)
        {
            return Done("BROWSER_BUSY");
        }

        var handle = opened.Entry.Handle;
        try
        {
            var result = await opened.Entry.Session.ExecuteAsync(new NavigateCommand(startUrl, LoadWait.Complete, TimeoutMs, "probe_start_page"), cancellationToken).ConfigureAwait(false);
            if (!result.IsOk)
            {
                return Done(result.ErrorCode == BrowserErrorCodes.OutboundBlocked ? "BROWSER_BLOCKED" : result.ErrorCode == BrowserErrorCodes.Busy ? "BROWSER_BUSY" : "BROWSER_NAVIGATION_FAILED");
            }

            var status = (int?)result.Data?["status"];
            var finalUrl = result.Data?["finalUrl"]?.GetValue<string>();
            var same = SecureTextOrigin.TryFromStartUrl(finalUrl, out var finalOrigin) && string.Equals(startOrigin, finalOrigin, StringComparison.Ordinal);
            return Done(status is >= 400 ? "HTTP_STATUS" : "OK", status, same);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Start-page probe {ProbeId} failed unexpectedly ({FailureType}).", probeId, ex.GetType().Name);
            return Done("BROWSER_NAVIGATION_FAILED");
        }
        finally
        {
            await _sessions.CloseAsync(handle, "probeEnd").ConfigureAwait(false);
        }
    }
}
