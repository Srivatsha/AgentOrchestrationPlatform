// File: RelationalJobServices.cs
// The Runner-side services behind the connection wizard's Test and Discover hooks (owner scope item 4; threat model R32, R40, R41, R42, R43, R44).
// They are APPLICATION services the Runner's job path calls with ids only (a job row names tenant, connection, revision, job and requester); they
// reload everything by id and tenant, resolve through RelationalConnectionResolver, and run through IRelationalProvider. The Platform API never
// calls them and has no route that connects (R40): it only inserts job rows.
//   * Test connection returns a result CODE, warning codes (R41) and the elapsed time; never a version, banner, address or error text (R32).
//   * Discovery returns a metadata-only PROPOSAL (a manifest text) for the Platform API to turn into a Draft as the requesting user (R44).
// Both write an audit/usage record through IRelationalUsageRecorder (no values).

using System.Diagnostics;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Usage;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Discovery;

/// <summary>The ids a Test or Discover job row holds (R42): nothing else is accepted.</summary>
/// <param name="TenantId">The job's tenant.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The revision to test or introspect.</param>
/// <param name="JobId">The job (also the test id).</param>
/// <param name="RequestedBy">The requesting user.</param>
/// <param name="Kind">Test or Introspection (the job's kind); Introspection when a caller does not say.</param>
public sealed record RelationalJobTarget(Guid TenantId, Guid ConnectionId, Guid RevisionId, Guid JobId, Guid RequestedBy, string Kind = RelationalJobKinds.Introspection);

/// <summary>The two kinds of Relational job (ref.RelationalJobKindCodes).</summary>
public static class RelationalJobKinds
{
    /// <summary>A connection test.</summary>
    public const string Test = "Test";

    /// <summary>An introspection that proposes read operations.</summary>
    public const string Introspection = "Introspection";
}

/// <summary>The result of a connection test (R32).</summary>
/// <param name="ResultCode">OK, CONNECTION_NOT_FOUND, SERVER_NOT_ALLOWED, ADDRESS_NOT_ALLOWED, TLS_NOT_ALLOWED, DNS_FAILED, DB_UNREACHABLE, DB_TLS_FAILED, DB_LOGIN_FAILED, DB_TIMEOUT, DATABASE_MISMATCH, LOGIN_SOURCE_UNAVAILABLE, ENGINE_NOT_AVAILABLE.</param>
/// <param name="WarningCodes">Write-right warnings (R41); empty unless the test passed.</param>
/// <param name="ElapsedMs">Elapsed milliseconds.</param>
public sealed record ConnectionTestResult(string ResultCode, IReadOnlyList<string> WarningCodes, long ElapsedMs)
{
    /// <summary>True when the connection test passed.</summary>
    public bool IsOk => string.Equals(ResultCode, ProviderTestOutcome.Ok, StringComparison.Ordinal);
}

/// <summary>The result of a discovery job.</summary>
/// <param name="OutcomeCode">OK or the stable code of the failure.</param>
/// <param name="Proposal">The metadata-only proposal when OK, else null.</param>
/// <param name="ObjectCount">Objects proposed.</param>
/// <param name="ColumnCount">Columns proposed.</param>
public sealed record DiscoveryOutcome(string OutcomeCode, IntrospectionProposal? Proposal, int ObjectCount, int ColumnCount)
{
    /// <summary>True when a proposal was produced.</summary>
    public bool IsOk => Proposal is not null;
}

/// <summary>Tests a connection from the execution zone.</summary>
public interface IRelationalConnectionTestService
{
    /// <summary>Runs a test for a job row's ids.</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A code, warnings and the elapsed time.</returns>
    Task<ConnectionTestResult> TestAsync(RelationalJobTarget target, CancellationToken cancellationToken);
}

/// <summary>Introspects a connection from the execution zone.</summary>
public interface IRelationalDiscoveryService
{
    /// <summary>Runs an introspection for a job row's ids.</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A proposal, or a failure code.</returns>
    Task<DiscoveryOutcome> DiscoverAsync(RelationalJobTarget target, CancellationToken cancellationToken);
}

/// <summary>Test connection over the provider seam.</summary>
public sealed class RelationalConnectionTestService : IRelationalConnectionTestService
{
    private readonly RelationalConnectionResolver _resolver;
    private readonly IRelationalProviderRegistry _providers;
    private readonly IRelationalUsageRecorder _recorder;

    /// <summary>Creates the service.</summary>
    /// <param name="resolver">Details, policy and login in the safe order.</param>
    /// <param name="providers">The operational providers.</param>
    /// <param name="recorder">Audit and usage records.</param>
    public RelationalConnectionTestService(RelationalConnectionResolver resolver, IRelationalProviderRegistry providers, IRelationalUsageRecorder recorder)
    {
        _resolver = resolver;
        _providers = providers;
        _recorder = recorder;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Find the SqlServer provider; none operational is ENGINE_NOT_AVAILABLE.
    /// 2. Resolve details, policy and login (purpose ConnectionTest); a stop at any stage is its code, and the login source is not called for a foreign or refused target.
    /// 3. Ask the provider to test; on OK also probe write rights (warnings only, never blocking).
    /// 4. Dispose the login, write the audit record and return codes only.
    /// </remarks>
    public async Task<ConnectionTestResult> TestAsync(RelationalJobTarget target, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var provider = _providers.Find(RelationalConstants.SqlServerProvider);
        if (provider is null)
        {
            return await FinishAsync(target, RelationalErrorCodes.EngineNotAvailable, Array.Empty<string>(), watch, cancellationToken).ConfigureAwait(false);
        }

        var resolved = await _resolver.ResolveAsync(target.TenantId, target.ConnectionId, target.RevisionId, new DatabaseLoginPurpose.ConnectionTest(target.JobId), cancellationToken).ConfigureAwait(false);
        if (!resolved.IsResolved)
        {
            return await FinishAsync(target, resolved.Code!, Array.Empty<string>(), watch, cancellationToken).ConfigureAwait(false);
        }

        using var login = resolved.Login!;
        var limits = new RelationalExecutionLimits(1, RelationalLimits.DefaultMaxBytes, RelationalLimits.DefaultTimeoutSeconds);
        var context = new RelationalCallContext(target.TenantId, target.ConnectionId, target.RevisionId, resolved.Details!, login, limits, _resolver.Policy);
        var outcome = await provider.TestConnectionAsync(context, cancellationToken).ConfigureAwait(false);
        if (RelationalAuditActions.IsTargetRefusalCode(outcome.ResultCode))
        {
            // R32: the wizard sees one generic result; the audit trail keeps the real code under relational.target.refused.
            return await FinishAsync(target, RelationalErrorCodes.ServerNotAllowed, Array.Empty<string>(), watch, cancellationToken, outcome.ResultCode).ConfigureAwait(false);
        }

        var warnings = (IReadOnlyList<string>)Array.Empty<string>();
        if (outcome.IsOk)
        {
            var rights = await provider.ProbeWriteRightsAsync(context, cancellationToken).ConfigureAwait(false);
            if (rights.IsOk)
            {
                warnings = rights.WarningCodes;
            }
        }

        return await FinishAsync(target, outcome.ResultCode, warnings, watch, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the audit record and builds the result.</summary>
    private async Task<ConnectionTestResult> FinishAsync(RelationalJobTarget target, string code, IReadOnlyList<string> warnings, Stopwatch watch, CancellationToken cancellationToken, string? realCode = null)
    {
        var elapsed = watch.ElapsedMilliseconds;
        await _recorder.RecordAsync(
            new RelationalUsageRecord(realCode is not null ? RelationalAuditActions.TargetRefused : RelationalAuditActions.ConnectionTested, target.TenantId, null, null, null, null, target.RequestedBy, null, null, null, null, target.ConnectionId, target.RevisionId, null, false, null, null, elapsed, null, realCode ?? code),
            cancellationToken).ConfigureAwait(false);
        return new ConnectionTestResult(code, warnings, elapsed);
    }
}

/// <summary>Discovery over the provider seam.</summary>
public sealed class RelationalDiscoveryService : IRelationalDiscoveryService
{
    private readonly RelationalConnectionResolver _resolver;
    private readonly IRelationalProviderRegistry _providers;
    private readonly IRelationalUsageRecorder _recorder;

    /// <summary>Creates the service.</summary>
    /// <param name="resolver">Details, policy and login in the safe order.</param>
    /// <param name="providers">The operational providers.</param>
    /// <param name="recorder">Audit and usage records.</param>
    public RelationalDiscoveryService(RelationalConnectionResolver resolver, IRelationalProviderRegistry providers, IRelationalUsageRecorder recorder)
    {
        _resolver = resolver;
        _providers = providers;
        _recorder = recorder;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Find the provider and resolve details, policy and login (purpose Introspection), as for a test.
    /// 2. Introspect within the R43 bounds; a failure is its code.
    /// 3. Build the metadata-only proposal (sanitised identifiers, derived keys, fixed descriptions); write the audit record.
    /// </remarks>
    public async Task<DiscoveryOutcome> DiscoverAsync(RelationalJobTarget target, CancellationToken cancellationToken)
    {
        var provider = _providers.Find(RelationalConstants.SqlServerProvider);
        if (provider is null)
        {
            return await FinishAsync(target, RelationalErrorCodes.EngineNotAvailable, null, cancellationToken).ConfigureAwait(false);
        }

        var resolved = await _resolver.ResolveAsync(target.TenantId, target.ConnectionId, target.RevisionId, new DatabaseLoginPurpose.Introspection(target.JobId), cancellationToken).ConfigureAwait(false);
        if (!resolved.IsResolved)
        {
            return await FinishAsync(target, resolved.Code!, null, cancellationToken).ConfigureAwait(false);
        }

        using var login = resolved.Login!;
        var bounds = new IntrospectionBounds();
        var limits = new RelationalExecutionLimits(1, RelationalLimits.DefaultMaxBytes, bounds.TimeoutSeconds);
        var context = new RelationalCallContext(target.TenantId, target.ConnectionId, target.RevisionId, resolved.Details!, login, limits, _resolver.Policy);
        var result = await provider.IntrospectAsync(new IntrospectionRequest(context, bounds), cancellationToken).ConfigureAwait(false);
        if (!result.IsOk)
        {
            // R32: a platform-target or login-binding refusal is one generic code to the wizard; the audit record keeps the real one under relational.target.refused.
            return RelationalAuditActions.IsTargetRefusalCode(result.ErrorCode!)
                ? await FinishAsync(target, RelationalErrorCodes.ServerNotAllowed, null, cancellationToken, result.ErrorCode).ConfigureAwait(false)
                : await FinishAsync(target, result.ErrorCode!, null, cancellationToken).ConfigureAwait(false);
        }

        var proposal = IntrospectionProposalBuilder.Build(result, bounds.MaxProposalBytes);
        return await FinishAsync(target, ProviderTestOutcome.Ok, proposal, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the audit record and builds the outcome.</summary>
    private async Task<DiscoveryOutcome> FinishAsync(RelationalJobTarget target, string code, IntrospectionProposal? proposal, CancellationToken cancellationToken, string? realCode = null)
    {
        await _recorder.RecordAsync(
            new RelationalUsageRecord(realCode is not null ? RelationalAuditActions.TargetRefused : RelationalAuditActions.IntrospectionCompleted, target.TenantId, null, null, null, null, target.RequestedBy, null, null, null, null, target.ConnectionId, target.RevisionId, proposal?.ObjectCount, proposal?.Truncated ?? false, null, null, 0, null, realCode ?? code),
            cancellationToken).ConfigureAwait(false);
        return new DiscoveryOutcome(code, proposal, proposal?.ObjectCount ?? 0, proposal?.ColumnCount ?? 0);
    }
}
