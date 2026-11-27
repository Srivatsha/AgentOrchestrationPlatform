// File: RelationalJobServices.cs
// The Runner-side services behind the connection wizard's Test and Discover hooks (owner scope item 4; threat model R32, R40, R41, R42, R43, R44).
// They are APPLICATION services the Runner's job path calls with ids only (a job row names tenant, connection, revision, job and requester); they
// reload everything by id and tenant, resolve through RelationalConnectionResolver, and run through IRelationalProvider. The Platform API never
// calls them and has no route that connects (R40): it only inserts job rows.
//   * Test connection returns a result CODE, warning codes (R41) and the elapsed time; never a version, banner, address or error text (R32).
//   * Discovery returns a metadata-only PROPOSAL (a manifest text) for the Platform API to turn into a Draft as the requesting user (R44).
// Both write an audit/usage record through IRelationalUsageRecorder (no values).
//   * Query test (project connections part b; SE-B04 to SE-B07, SE-B09, SE-B11) test-runs ONE maker-written SELECT: it takes the payload, trusts nothing in it (tenant, SHA-256 of the text, a one-operation
//     manifest through RelationalManifestParser and the statement validator, typed sample values through the binder), refuses before any connection, runs it governed (cost guard never Off, timeout at most 30 s,
//     at most ten rows), probes write rights, writes the REQUIRED relational.query.tested record BEFORE building the result, and returns outcome code plus ResultJson (shape in RelationalQueryTest.cs).

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.RelationalEngine.Application.Details;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Usage;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Discovery;

/// <summary>The ids a Test or Discover job row holds (R42): nothing else is accepted.</summary>
/// <param name="TenantId">The job's tenant.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The revision to test or introspect.</param>
/// <param name="JobId">The job (also the test id).</param>
/// <param name="RequestedBy">The requesting user.</param>
/// <param name="Kind">Test, Introspection, QueryTest or LinkLoginCheck (the job's kind); Introspection when a caller does not say.</param>
/// <param name="LinkRevisionId">build-project-connections-b L2: the link revision a LinkLoginCheck job examines (read from the job row when claimed); null for every other kind.</param>
public sealed record RelationalJobTarget(Guid TenantId, Guid ConnectionId, Guid RevisionId, Guid JobId, Guid RequestedBy, string Kind = RelationalJobKinds.Introspection, Guid? LinkRevisionId = null);

/// <summary>The two kinds of Relational job (ref.RelationalJobKindCodes).</summary>
public static class RelationalJobKinds
{
    /// <summary>A connection test.</summary>
    public const string Test = "Test";

    /// <summary>An introspection that proposes read operations.</summary>
    public const string Introspection = "Introspection";

    /// <summary>A test run of one approvedQuery (project connections part b, D4).</summary>
    public const string QueryTest = "QueryTest";

    /// <summary>A write-rights check of a project link revision's own login against the connection's Active destination (project connections part b, owner revision 2026-11-27). Reads no data.</summary>
    public const string LinkLoginCheck = "LinkLoginCheck";
}

/// <summary>The result of a connection test (R32).</summary>
/// <param name="ResultCode">OK, CONNECTION_NOT_FOUND, SERVER_NOT_ALLOWED, ADDRESS_NOT_ALLOWED, TLS_NOT_ALLOWED, DNS_FAILED, DB_UNREACHABLE, DB_TLS_FAILED, DB_LOGIN_FAILED, DB_TIMEOUT, DATABASE_MISMATCH, LOGIN_SOURCE_UNAVAILABLE, ENGINE_NOT_AVAILABLE.</param>
/// <param name="WarningCodes">Write-right warnings (R41); empty unless the test passed.</param>
/// <param name="ElapsedMs">Elapsed milliseconds.</param>
/// <param name="TestedTargetSha256">SE-B11: <see cref="WriteRightsTarget.Hash"/> of the credential pair and destination the Runner read AND connected to for this test (read twice, identical); null when the test did not pass or the target could not be pinned. Never evidence when null.</param>
public sealed record ConnectionTestResult(string ResultCode, IReadOnlyList<string> WarningCodes, long ElapsedMs, string? TestedTargetSha256 = null)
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

/// <summary>Test-runs one maker-written query from the execution zone (SE-B04 to SE-B07, SE-B09, SE-B11).</summary>
public interface IRelationalQueryTestService
{
    /// <summary>Runs a query test for a claimed QueryTest job's ids.</summary>
    /// <param name="target">The ids of the job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The outcome code and, when one may be stored, the result document.</returns>
    Task<QueryTestOutcome> TestAsync(RelationalJobTarget target, CancellationToken cancellationToken);
}

/// <summary>Governs a query test run (SE-B06): a test never runs ungoverned.</summary>
public static class QueryTestGovernance
{
    /// <summary>Returns the details a test run uses: a connection whose cost guard is Off runs with the operator default instead (the other modes are kept).</summary>
    /// <param name="details">The revision's details.</param>
    /// <returns>The details for the test-run context.</returns>
    public static ConnectionDetails Govern(ConnectionDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);
        return details.CostGuardMode == CostGuardMode.Off ? details with { CostGuardMode = CostGuardMode.Default, CostGuardLimit = null } : details;
    }
}

/// <summary>Query test over the provider seam.</summary>
public sealed class RelationalQueryTestService : IRelationalQueryTestService
{
    private const string TestKey = "query_test";

    private readonly RelationalConnectionResolver _resolver;
    private readonly IRelationalProviderRegistry _providers;
    private readonly IRelationalUsageRecorder _recorder;
    private readonly IReadOnlyStatementValidator _validator;
    private readonly IRelationalJobResultStore? _store;

    /// <summary>Creates the service.</summary>
    /// <param name="resolver">Details, policy and login in the safe order.</param>
    /// <param name="providers">The operational providers.</param>
    /// <param name="recorder">Audit and usage records; a failed write fails the job (SE-B09).</param>
    /// <param name="validator">The read-only statement validator (SE-B07).</param>
    /// <param name="store">Takes the payload; null on a host with no platform database (every job is then QUERY_TEST_PAYLOAD_MISSING).</param>
    public RelationalQueryTestService(RelationalConnectionResolver resolver, IRelationalProviderRegistry providers, IRelationalUsageRecorder recorder, IReadOnlyStatementValidator validator, IRelationalJobResultStore? store = null)
    {
        _resolver = resolver;
        _providers = providers;
        _recorder = recorder;
        _validator = validator;
        _store = store;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Take the payload (the store nulls the sample values in the same statement); none is QUERY_TEST_PAYLOAD_MISSING, with no connection.
    /// 2. Trust nothing (SE-B07): the payload's tenant and job must equal the claimed job's and the stored hash must equal SHA-256 of the text; build a ONE-operation Relational manifest from the payload, run it
    ///    through RelationalManifestParser with the statement validator, then bind the sample values with RelationalArgumentBinder. Any failure ends the job with its code BEFORE any provider, resolver or login call.
    /// 3. Find the provider, resolve details and login with purpose QueryTest, govern the details (cost guard never Off), clamp the timeout (default 15, at most 30).
    /// 4. Run TestQueryAsync (at most 10 rows); when the database was reached, also probe write rights and keep the warning codes (SE-B11).
    /// 5. Write the REQUIRED relational.query.tested record BEFORE building the result; a failed write is AUDIT_UNAVAILABLE and no result is returned (SE-B09).
    /// </remarks>
    public async Task<QueryTestOutcome> TestAsync(RelationalJobTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        var watch = Stopwatch.StartNew();
        var payload = _store is null ? null : await _store.TakeQueryTestPayloadAsync(target, cancellationToken).ConfigureAwait(false);
        if (payload is null)
        {
            return await FinishAsync(target, RelationalErrorCodes.QueryTestPayloadMissing, null, null, QueryTestWriteRights.NotChecked, watch, null, false, cancellationToken).ConfigureAwait(false);
        }

        var hash = QueryTextDigest.OfText(payload.QueryText);
        var prepared = Prepare(target, payload, hash.Hex);
        if (prepared.Code is not null)
        {
            return await FinishAsync(target, prepared.Code, null, null, QueryTestWriteRights.NotChecked, watch, hash, true, cancellationToken).ConfigureAwait(false);
        }

        var provider = _providers.Find(RelationalConstants.SqlServerProvider);
        if (provider is null)
        {
            return await FinishAsync(target, RelationalErrorCodes.EngineNotAvailable, null, null, QueryTestWriteRights.NotChecked, watch, hash, true, cancellationToken).ConfigureAwait(false);
        }

        var resolved = await _resolver.ResolveAsync(target.TenantId, target.ConnectionId, target.RevisionId, new DatabaseLoginPurpose.QueryTest(target.JobId), cancellationToken).ConfigureAwait(false);
        if (!resolved.IsResolved)
        {
            return await FinishAsync(target, resolved.Code!, null, null, QueryTestWriteRights.NotChecked, watch, hash, true, cancellationToken).ConfigureAwait(false);
        }

        using var login = resolved.Login!;
        var limits = new RelationalExecutionLimits(QueryTestLimits.MaxRows, RelationalLimits.DefaultMaxBytes, RelationalLimits.ClampTimeoutSeconds(prepared.TimeoutSeconds), QueryTestLimits.MaxCellCharacters);
        var context = new RelationalCallContext(target.TenantId, target.ConnectionId, target.RevisionId, QueryTestGovernance.Govern(resolved.Details!), login, limits, _resolver.Policy);
        var read = await provider.TestQueryAsync(context, prepared.Statement!, cancellationToken).ConfigureAwait(false);
        var rights = QueryTestWriteRights.NotChecked;
        if (ReachedDatabase(read.ErrorCode))
        {
            var probe = await provider.ProbeWriteRightsAsync(context, cancellationToken).ConfigureAwait(false);
            if (probe.IsOk)
            {
                rights = new QueryTestWriteRights(true, probe.WarningCodes);
            }
        }

        if (!read.IsOk)
        {
            // R32: a platform-target or login-binding refusal is one generic code in the result; the audit record keeps the real one.
            var shown = RelationalAuditActions.IsTargetRefusalCode(read.ErrorCode!) ? RelationalErrorCodes.ServerNotAllowed : read.ErrorCode!;
            return await FinishAsync(target, shown, read.ErrorCode, null, rights, watch, hash, true, cancellationToken).ConfigureAwait(false);
        }

        return await FinishAsync(target, ProviderTestOutcome.Ok, null, read, rights, watch, hash, true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks and prepares the payload without any connection (SE-B07).</summary>
    /// <param name="target">The claimed job.</param>
    /// <param name="payload">The payload row as taken.</param>
    /// <param name="computedHash">SHA-256 of the text.</param>
    /// <returns>The statement and timeout, or a code.</returns>
    private (string? Code, QueryTestStatement? Statement, int? TimeoutSeconds) Prepare(RelationalJobTarget target, QueryTestPayload payload, string computedHash)
    {
        if (payload.TenantId != target.TenantId || payload.JobId != target.JobId || !string.Equals(payload.QueryTextSha256, computedHash, StringComparison.Ordinal))
        {
            return (RelationalErrorCodes.QueryTestPayloadInvalid, null, null);
        }

        JsonArray parameters;
        var sensitive = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            var declarations = JsonNode.Parse(payload.ParametersJson, documentOptions: new JsonDocumentOptions { MaxDepth = 16 });
            switch (declarations)
            {
                case JsonArray array:
                    parameters = array;
                    break;
                case JsonObject obj when obj.All(p => p.Key is "parameters" or "columns"):
                    parameters = obj["parameters"] as JsonArray ?? new JsonArray();
                    foreach (var column in obj["columns"] as JsonArray ?? new JsonArray())
                    {
                        if (column is JsonObject c && c["name"] is JsonValue name && name.TryGetValue<string>(out var text) && c["sensitive"]?.GetValue<bool>() == true)
                        {
                            sensitive.Add(text);
                        }
                    }

                    break;
                default:
                    return (RelationalErrorCodes.QueryTestPayloadInvalid, null, null);
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return (RelationalErrorCodes.QueryTestPayloadInvalid, null, null);
        }

        var manifest = new JsonObject
        {
            ["manifestVersion"] = 1,
            ["engine"] = RelationalConstants.EngineType,
            ["provider"] = RelationalConstants.SqlServerProvider,
            ["version"] = "query-test",
            ["display"] = new JsonObject { ["name"] = "Query test", ["description"] = "Query test", ["iconKey"] = "database" },
            ["auth"] = new JsonObject { ["type"] = "databaseLogin" },
            ["operations"] = new JsonArray(new JsonObject
            {
                ["key"] = TestKey,
                ["displayName"] = "Query test",
                ["description"] = "Query test",
                ["kind"] = RelationalConstants.ApprovedQueryKind,
                ["sql"] = payload.QueryText,
                ["parameters"] = parameters.DeepClone(),
                ["columns"] = new JsonArray(new JsonObject { ["name"] = "result", ["type"] = "nvarchar" }),
            }),
        };
        var parsed = RelationalManifestParser.Parse(manifest.ToJsonString(), _providers.OperationalProviderNames, _validator);
        if (!parsed.IsValid)
        {
            return (parsed.Errors.Any(e => e.Code == RelationalErrorCodes.QueryNotReadOnly) ? RelationalErrorCodes.QueryNotReadOnly : RelationalErrorCodes.QueryTestPayloadInvalid, null, null);
        }

        var spec = parsed.Manifest!.Operations[0];
        var verdict = _validator.Validate(spec.Sql!, spec.Parameters.Select(p => new RelationalParameterDeclaration(p.Name, p.Type, p.Sensitive)).ToList(), spec.Columns);
        if (!verdict.IsAccepted)
        {
            return (RelationalErrorCodes.QueryNotReadOnly, null, null);
        }

        var bound = RelationalArgumentBinder.Bind(spec, payload.SampleValuesJson ?? "{}");
        if (!bound.IsOk || bound.Operation is not ApprovedQueryOperation query)
        {
            return (bound.ErrorCode ?? RelationalErrorCodes.InvalidArguments, null, null);
        }

        return (null, new QueryTestStatement(query.Template, query.Parameters, verdict.ReadsFrom, sensitive), spec.TimeoutSeconds);
    }

    /// <summary>Gets whether a query-test failure code means a database session was opened (so a write-right probe can run).</summary>
    private static bool ReachedDatabase(string? code) =>
        code is null or RelationalErrorCodes.DbObjectNotFound or RelationalErrorCodes.DbPermissionDenied or RelationalErrorCodes.DbConversionFailed or RelationalErrorCodes.DbQueryTooExpensive
            or RelationalErrorCodes.DbQueryFailed or RelationalErrorCodes.ObjectTypeNotAllowed or RelationalErrorCodes.UnsupportedColumnType;

    /// <summary>Writes the required audit record, then builds the result (SE-B09: audit before result).</summary>
    private async Task<QueryTestOutcome> FinishAsync(
        RelationalJobTarget target, string code, string? auditCode, QueryTestReadResult? read, QueryTestWriteRights rights, Stopwatch watch, QueryTextDigest? hash, bool storeResult, CancellationToken cancellationToken)
    {
        var elapsed = watch.ElapsedMilliseconds;
        try
        {
            await _recorder.RecordAsync(
                new RelationalUsageRecord(
                    RelationalAuditActions.QueryTested, target.TenantId, null, null, null, null, target.RequestedBy, null, null, null, null, target.ConnectionId, target.RevisionId, read?.Rows.Count, read?.Truncated ?? false, null, null, elapsed, null,
                    auditCode ?? code, target.JobId, hash, read?.Columns.Count, rights.Checked ? rights.LoginCanWrite : null),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new QueryTestOutcome(RelationalErrorCodes.AuditUnavailable, null, elapsed);
        }

        if (!storeResult)
        {
            return new QueryTestOutcome(code, null, elapsed);
        }

        var safe = read is null ? null : read with { Columns = read.Columns.Select(c => c with { Name = IntrospectionProposalBuilder.SanitizeIdentifier(c.Name), SqlType = IntrospectionProposalBuilder.SanitizeIdentifier(c.SqlType) }).ToList() };
        return new QueryTestOutcome(code, QueryTestResultJson.Build(code, elapsed, safe, rights), elapsed);
    }
}

/// <summary>Test connection over the provider seam.</summary>
public sealed class RelationalConnectionTestService : IRelationalConnectionTestService
{
    private readonly RelationalConnectionResolver _resolver;
    private readonly IRelationalProviderRegistry _providers;
    private readonly IRelationalUsageRecorder _recorder;
    private readonly IRelationalLoginTargetReader? _targets;

    /// <summary>Creates the service.</summary>
    /// <param name="resolver">Details, policy and login in the safe order.</param>
    /// <param name="providers">The operational providers.</param>
    /// <param name="recorder">Audit and usage records.</param>
    /// <param name="targets">Reads the revision's credential pair and server/port so the result can name the target it tested (SE-B11); null on a host that has none (the result then carries no target hash and is never write-rights evidence).</param>
    public RelationalConnectionTestService(RelationalConnectionResolver resolver, IRelationalProviderRegistry providers, IRelationalUsageRecorder recorder, IRelationalLoginTargetReader? targets = null)
    {
        _resolver = resolver;
        _providers = providers;
        _recorder = recorder;
        _targets = targets;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Find the SqlServer provider; none operational is ENGINE_NOT_AVAILABLE.
    /// 2. Resolve details, policy and login (purpose ConnectionTest); a stop at any stage is its code, and the login source is not called for a foreign or refused target.
    /// 3. Ask the provider to test; on OK also probe write rights (warnings only, never blocking; a probe that does not answer yields LOGIN_RIGHTS_UNKNOWN so the login never looks read-only by default, SE-B11).
    /// 4. SE-B11: read the revision's login target (pair, server, port) BEFORE the resolve and again AFTER the test; a passing test carries the target hash only when both reads are the same pair and
    ///    destination and agree with the details the connection used (a Draft edited during the test yields no hash, so it is never evidence).
    /// 5. Dispose the login, write the audit record and return codes only.
    /// </remarks>
    public async Task<ConnectionTestResult> TestAsync(RelationalJobTarget target, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var before = _targets is null ? null : await _targets.FindAsync(target.TenantId, target.ConnectionId, target.RevisionId, cancellationToken).ConfigureAwait(false);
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
            // SE-B11: a probe that did not answer must not look like "no warnings" (read-only): mark the rights unknown so the approval of a query treats the login as unchecked.
            warnings = rights.IsOk ? rights.WarningCodes : new[] { WriteRightWarnings.LoginRightsUnknown };
        }

        string? testedTarget = null;
        if (outcome.IsOk && _targets is not null)
        {
            var after = await _targets.FindAsync(target.TenantId, target.ConnectionId, target.RevisionId, cancellationToken).ConfigureAwait(false);
            testedTarget = PinTarget(before, after, resolved.Details!);
        }

        return await FinishAsync(target, outcome.ResultCode, warnings, watch, cancellationToken, null, testedTarget).ConfigureAwait(false);
    }

    /// <summary>Computes the tested-target hash when the two reads and the details the connection used all describe the same pair and destination.</summary>
    /// <param name="before">The login target read before the resolve, or null.</param>
    /// <param name="after">The login target read after the test, or null.</param>
    /// <param name="details">The details the test connected with.</param>
    /// <returns>The hash, or null when the target could not be pinned.</returns>
    /// <remarks>Steps: both reads must exist and equal each other (type, scope, server, port); their server and port must equal the details used; then hash the pair and the destination (database from the details used).</remarks>
    private static string? PinTarget(RelationalLoginTarget? before, RelationalLoginTarget? after, ConnectionDetails details)
    {
        if (before is null || after is null
            || !string.Equals(before.TargetType, after.TargetType, StringComparison.Ordinal) || !string.Equals(before.ScopeName, after.ScopeName, StringComparison.Ordinal)
            || !string.Equals(before.Server, after.Server, StringComparison.Ordinal) || before.Port != after.Port
            || !string.Equals(before.Server, details.Server, StringComparison.Ordinal) || before.Port != details.Port)
        {
            return null;
        }

        return WriteRightsTarget.Hash(before.TargetType, before.ScopeName, details.Server, details.Port, details.Database);
    }

    /// <summary>Writes the audit record and builds the result.</summary>
    private async Task<ConnectionTestResult> FinishAsync(RelationalJobTarget target, string code, IReadOnlyList<string> warnings, Stopwatch watch, CancellationToken cancellationToken, string? realCode = null, string? testedTarget = null)
    {
        var elapsed = watch.ElapsedMilliseconds;
        await _recorder.RecordAsync(
            new RelationalUsageRecord(realCode is not null ? RelationalAuditActions.TargetRefused : RelationalAuditActions.ConnectionTested, target.TenantId, null, null, null, null, target.RequestedBy, null, null, null, null, target.ConnectionId, target.RevisionId, null, false, null, null, elapsed, null, realCode ?? code),
            cancellationToken).ConfigureAwait(false);
        return new ConnectionTestResult(code, warnings, elapsed, testedTarget);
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
