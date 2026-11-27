// File: RelationalLinkLoginCheck.cs
// build-project-connections-b, slice L2 (owner-requested revision 2026-11-27: a project link's login must meet the same read-only rule as the connection's own login).
// The Runner-side service behind the LinkLoginCheck job: it connects to the connection's ACTIVE (approved) destination with the LINK REVISION's frozen login and asks one fixed question:
// what can this login change? It runs ONLY the write-rights probe (fixed permission metadata query; no data is read, no statement of anyone's is run).
//   * The login pair is the link revision's, read by the Runner from the platform database (ILinkLoginCheckTargetReader); the destination is the Active revision's own details. The Broker leases
//     the same pair for the same destination only (purpose LinkLoginCheck); the Runner decides the destination binding again itself (BrokerDatabaseLoginSource) and opens through the platform-identity
//     guard, the DB_NAME check and the bound-server check (SqlServerCallSession).
//   * R3: a SQL login must also report (BrokerDatabaseLoginSource) the same link revision id and scope as the pinned link, or no hash is written.
//   * Evidence: the stored TestedTargetSha256 is WriteRightsTarget.Hash(link pair, Active server, port, database it connected to), written ONLY when the link target and the login target read
//     before the resolve are identical to the ones read after the check, agree with the details the connection used, and the connection was opened (SE-B11 pinning, as for a Connection Test).
//   * A probe that did not answer after the connection opened is LOGIN_RIGHTS_UNKNOWN (the login never looks read-only by default). A connection that did not open is a failure code and no hash.
//   * SE-B09 pattern: the REQUIRED relational.link-login.checked record is written BEFORE the result is returned; a failed write is AUDIT_UNAVAILABLE and no warnings or hash are returned.
// Fixed codes only: no driver text, no login name, no server name, no scope name in a result, a log line or an audit field.

using System.Diagnostics;
using AgentPlatform.RelationalEngine.Application.Details;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Usage;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Discovery;

/// <summary>Checks the write rights of a project link revision's login from the execution zone.</summary>
public interface IRelationalLinkLoginCheckService
{
    /// <summary>Runs a link login check for a claimed LinkLoginCheck job's ids.</summary>
    /// <param name="target">The ids of the job (tenant, connection, Active revision, job, requester, link revision).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The outcome code, the write-right warning codes, the elapsed time and the evidence hash (null unless the target was pinned and the connection opened).</returns>
    Task<ConnectionTestResult> CheckAsync(RelationalJobTarget target, CancellationToken cancellationToken);
}

/// <summary>Link login check over the provider seam.</summary>
public sealed class RelationalLinkLoginCheckService : IRelationalLinkLoginCheckService
{
    private readonly RelationalConnectionResolver _resolver;
    private readonly IRelationalProviderRegistry _providers;
    private readonly IRelationalUsageRecorder _recorder;
    private readonly IRelationalLoginTargetReader? _targets;
    private readonly ILinkLoginCheckTargetReader? _links;

    /// <summary>Creates the service.</summary>
    /// <param name="resolver">Details, policy and login in the safe order.</param>
    /// <param name="providers">The operational providers.</param>
    /// <param name="recorder">Audit and usage records; a failed write of the check record fails the job (AUDIT_UNAVAILABLE).</param>
    /// <param name="targets">Reads the Active revision's server and port (pinned before and after); null on a host that has none (every check is then LINK_LOGIN_NOT_AVAILABLE).</param>
    /// <param name="links">Reads the link revision's frozen pair for the job; null on a host that has none (every check is then LINK_LOGIN_NOT_AVAILABLE).</param>
    public RelationalLinkLoginCheckService(RelationalConnectionResolver resolver, IRelationalProviderRegistry providers, IRelationalUsageRecorder recorder, IRelationalLoginTargetReader? targets = null, ILinkLoginCheckTargetReader? links = null)
    {
        _resolver = resolver;
        _providers = providers;
        _recorder = recorder;
        _targets = targets;
        _links = links;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the link revision's pair and the Active revision's login target (the FIRST pin). Either missing, a link revision that is not the one the job row names, or a revision that is not Active is
    ///    LINK_LOGIN_NOT_AVAILABLE: nothing connects, no login is requested.
    /// 2. Find the provider (ENGINE_NOT_AVAILABLE) and resolve details, policy and login with purpose LinkLoginCheck; a stop at any stage is its code.
    /// 3. Run ONLY the write-rights probe (it opens the session with the platform-identity guard, the DB_NAME check and the bound-server check, runs the one fixed metadata query and rolls back). A refusal
    ///    code of the target guards is shown as the generic SERVER_NOT_ALLOWED (R32) and audited with the real code; a failure to open is that code; a probe that failed after the session opened is
    ///    OK with LOGIN_RIGHTS_UNKNOWN (never "no warnings").
    /// 4. Read both pins again (the SECOND pin); the hash is set only when the connection opened, the two reads are identical, and the Active server and port equal the details the connection used.
    /// 5. Dispose the login, write the REQUIRED audit record BEFORE returning; a failed write is AUDIT_UNAVAILABLE with no warnings and no hash.
    /// </remarks>
    public async Task<ConnectionTestResult> CheckAsync(RelationalJobTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        var watch = Stopwatch.StartNew();
        var firstLink = _links is null ? null : await _links.FindAsync(target.TenantId, target.ConnectionId, target.RevisionId, target.JobId, cancellationToken).ConfigureAwait(false);
        var firstLogin = _targets is null ? null : await _targets.FindAsync(target.TenantId, target.ConnectionId, target.RevisionId, cancellationToken).ConfigureAwait(false);
        if (firstLink is null || firstLogin is null || firstLogin.RevisionStatus != "Active" || target.LinkRevisionId != firstLink.LinkRevisionId)
        {
            return await FinishAsync(target, firstLink, RelationalErrorCodes.LinkLoginNotAvailable, null, Array.Empty<string>(), null, watch, cancellationToken).ConfigureAwait(false);
        }

        var provider = _providers.Find(RelationalConstants.SqlServerProvider);
        if (provider is null)
        {
            return await FinishAsync(target, firstLink, RelationalErrorCodes.EngineNotAvailable, null, Array.Empty<string>(), null, watch, cancellationToken).ConfigureAwait(false);
        }

        var resolved = await _resolver.ResolveAsync(target.TenantId, target.ConnectionId, target.RevisionId, new DatabaseLoginPurpose.LinkLoginCheck(target.JobId), cancellationToken).ConfigureAwait(false);
        if (!resolved.IsResolved)
        {
            return await FinishAsync(target, firstLink, resolved.Code!, null, Array.Empty<string>(), null, watch, cancellationToken).ConfigureAwait(false);
        }

        using var login = resolved.Login!;
        var limits = new RelationalExecutionLimits(1, RelationalLimits.DefaultMaxBytes, RelationalLimits.DefaultTimeoutSeconds);
        var context = new RelationalCallContext(target.TenantId, target.ConnectionId, target.RevisionId, resolved.Details!, login, limits, _resolver.Policy);
        var probe = await provider.ProbeWriteRightsAsync(context, cancellationToken).ConfigureAwait(false);

        string code;
        string? realCode = null;
        IReadOnlyList<string> warnings = Array.Empty<string>();
        var opened = false;
        if (probe.IsOk)
        {
            code = ProviderTestOutcome.Ok;
            warnings = probe.WarningCodes;
            opened = true;
        }
        else if (SessionOpenedBeforeFailure(probe.ErrorCode))
        {
            // The connection opened and passed every guard; only the permission query failed: the rights are UNKNOWN, never read-only by default (SE-B11).
            code = ProviderTestOutcome.Ok;
            warnings = new[] { WriteRightWarnings.LoginRightsUnknown };
            opened = true;
        }
        else if (RelationalAuditActions.IsTargetRefusalCode(probe.ErrorCode!))
        {
            // R32: one generic result for a platform-target or login-binding refusal; the audit record keeps the real code.
            code = RelationalErrorCodes.ServerNotAllowed;
            realCode = probe.ErrorCode;
        }
        else
        {
            code = probe.ErrorCode!;
        }

        string? testedTarget = null;
        if (opened && _targets is not null && _links is not null)
        {
            var secondLink = await _links.FindAsync(target.TenantId, target.ConnectionId, target.RevisionId, target.JobId, cancellationToken).ConfigureAwait(false);
            var secondLogin = await _targets.FindAsync(target.TenantId, target.ConnectionId, target.RevisionId, cancellationToken).ConfigureAwait(false);
            testedTarget = PinTarget(firstLink, firstLogin, secondLink, secondLogin, resolved.Details!);

            // R3: the login the source delivered must be the one the Broker issued for THIS link revision and pair; a SQL login that reports another scope or revision (or none) is never evidence.
            if (testedTarget is not null && !DeliveredLeaseMatches(login, target, firstLink))
            {
                testedTarget = null;
            }
        }

        return await FinishAsync(target, firstLink, code, realCode, warnings, testedTarget, watch, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Gets whether a failed write-rights probe still means the session opened (so the connection is good and only the rights are unknown).</summary>
    /// <param name="code">The probe's error code.</param>
    /// <returns>True for a failure of the permission query itself (query failed, permission denied, object not found, conversion failed).</returns>
    private static bool SessionOpenedBeforeFailure(string? code) =>
        code is RelationalErrorCodes.DbQueryFailed or RelationalErrorCodes.DbPermissionDenied or RelationalErrorCodes.DbObjectNotFound or RelationalErrorCodes.DbConversionFailed;

    /// <summary>Gets whether the login the source delivered is the one issued for this link revision and pair.</summary>
    /// <param name="login">The delivered login.</param>
    /// <param name="target">The job's ids (its link revision id).</param>
    /// <param name="link">The pinned link target (revision id and scope name).</param>
    /// <returns>True for an integrated-security login (Development only; no lease exists to bind) or a SQL login whose reported scope and link revision equal the pinned ones.</returns>
    /// <remarks>Steps: integrated security has no lease and is accepted; a SQL login must report the same link revision id as the job and the pinned link, and the same scope name (ordinal) as the pinned pair; a missing report is a mismatch.</remarks>
    private static bool DeliveredLeaseMatches(DatabaseLogin login, RelationalJobTarget target, LinkLoginCheckTarget link) =>
        login.Kind == DatabaseLoginKind.IntegratedSecurity
        || (login.DeliveredLinkRevisionId is { } delivered && delivered == target.LinkRevisionId && delivered == link.LinkRevisionId
            && login.DeliveredScopeIs(link.ScopeName));

    /// <summary>Computes the evidence hash when both pins agree with each other and with the details the connection used.</summary>
    /// <param name="firstLink">The link target read before the resolve.</param>
    /// <param name="firstLogin">The Active login target read before the resolve.</param>
    /// <param name="secondLink">The link target read after the check, or null.</param>
    /// <param name="secondLogin">The Active login target read after the check, or null.</param>
    /// <param name="details">The details the connection used.</param>
    /// <returns>The hash of the link pair and the Active destination, or null when the target could not be pinned.</returns>
    /// <remarks>Steps: the second reads must exist and equal the first (link revision and pair; status, server, port); the server and port must equal the details used; then hash the link pair and the destination.</remarks>
    private static string? PinTarget(LinkLoginCheckTarget firstLink, RelationalLoginTarget firstLogin, LinkLoginCheckTarget? secondLink, RelationalLoginTarget? secondLogin, ConnectionDetails details)
    {
        if (secondLink is null || secondLogin is null
            || secondLink.LinkRevisionId != firstLink.LinkRevisionId || secondLink.LinkId != firstLink.LinkId
            || !string.Equals(secondLink.TargetType, firstLink.TargetType, StringComparison.Ordinal) || !string.Equals(secondLink.ScopeName, firstLink.ScopeName, StringComparison.Ordinal)
            || secondLogin.RevisionStatus != firstLogin.RevisionStatus
            || !string.Equals(firstLogin.Server, secondLogin.Server, StringComparison.Ordinal) || firstLogin.Port != secondLogin.Port
            || !string.Equals(firstLogin.Server, details.Server, StringComparison.Ordinal) || firstLogin.Port != details.Port)
        {
            return null;
        }

        return WriteRightsTarget.Hash(firstLink.TargetType, firstLink.ScopeName, details.Server, details.Port, details.Database);
    }

    /// <summary>Writes the required audit record, then builds the result (audit before result).</summary>
    /// <param name="target">The job's ids.</param>
    /// <param name="link">The link target read first, or null when none was available.</param>
    /// <param name="code">The code shown in the result.</param>
    /// <param name="realCode">The real code of a target refusal (audited instead of the generic one), or null.</param>
    /// <param name="warnings">The write-right warning codes.</param>
    /// <param name="testedTarget">The evidence hash, or null.</param>
    /// <param name="watch">The job stopwatch.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The result; AUDIT_UNAVAILABLE with no warnings and no hash when the record could not be written.</returns>
    /// <remarks>Steps: build the fixed-field record (ids, outcome code, loginCanWrite only when the rights were actually read, elapsed); write it; on a failed write return AUDIT_UNAVAILABLE and nothing else.</remarks>
    private async Task<ConnectionTestResult> FinishAsync(RelationalJobTarget target, LinkLoginCheckTarget? link, string code, string? realCode, IReadOnlyList<string> warnings, string? testedTarget, Stopwatch watch, CancellationToken cancellationToken)
    {
        var elapsed = watch.ElapsedMilliseconds;
        var rightsRead = string.Equals(code, ProviderTestOutcome.Ok, StringComparison.Ordinal) && !warnings.Contains(WriteRightWarnings.LoginRightsUnknown, StringComparer.Ordinal);
        try
        {
            await _recorder.RecordAsync(
                new RelationalUsageRecord(
                    RelationalAuditActions.LinkLoginChecked, target.TenantId, null, null, null, null, target.RequestedBy, null, null, null, null, target.ConnectionId, target.RevisionId, null, false, null, null, elapsed, null,
                    realCode ?? code, target.JobId, null, null, rightsRead ? LoginWriteRights.CanWrite(warnings) : null, link?.LinkId, link?.LinkRevisionId ?? target.LinkRevisionId),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new ConnectionTestResult(RelationalErrorCodes.AuditUnavailable, Array.Empty<string>(), elapsed);
        }

        return new ConnectionTestResult(code, warnings, elapsed, testedTarget);
    }
}
