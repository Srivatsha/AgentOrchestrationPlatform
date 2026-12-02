// File: RelationalToolRuntime.cs
// The Runner's runtime for a pinned Relational tool (build-data-engine-relational; threat model R10, R13, R19, R23-R27, R38, R47, C7, C19, C25, C32,
// C34-C36). It runs inside the agent.invoke / tool.run activity (never in orchestration code, R49) and loads EVERYTHING from ids at call time:
//   1. the tenant is the run's (validated run context) and the connection, definition version and operation key come from the PINNED tool version;
//      nothing the model sends can choose a tenant, a connection, a server, a database or a login (R26: undeclared arguments are refused);
//   2. the pinned definition version must be Published or Deprecated; the connection must exist in the run's tenant with an ACTIVE revision - a foreign
//      connection, a missing one and an archived one are ONE answer, CONNECTION_NOT_FOUND, and the login source is never called for them (R27);
//   3. CONNECTION_CHANGED when the revision's credential pair differs from the pair the tool version copied (C19);
//   4. the engine Relational and the provider named by the manifest must be registered AND operational in THIS process (C7), the manifest is
//      re-validated and its SHA-256 compared with the published hash (C32, R13), and the called operation's kind must match the tool's operation key;
//   5. the arguments are bound only against the published declaration (R5, R7, R8, R9); an approved query is re-validated by the read-only validator
//      immediately before execution (R13);
//   6. only then is the per-connection concurrency slot taken (R23), details read by (tenant, connection, revision) and the target policy applied, the
//      login requested (R35), and the provider asked to run with the clamped limits (R19, R21).
// Results are shaped by the framework ResultShaper (cap + 1 -> truncated; inline up to 50 records and 64 KiB, else artifact plus summary) and always
// carry "untrusted": true (R25). The usage record is written BEFORE the result is handed back; if it cannot be written the result is withheld (R47).
// Logs carry ids, counts and codes only: never SQL text, parameter values, rows, the login or the connection string (R39, R45).

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Usage;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.RelationalEngine.Infrastructure.Runtime;

/// <summary>Runs pinned Relational tools for agent runs.</summary>
public sealed class RelationalToolRuntime : IRelationalToolRuntime
{
    /// <summary>Code: the Active revision's credential target or scope differs from the tool version's (C19).</summary>
    public const string ConnectionChanged = "CONNECTION_CHANGED";

    private readonly IConnectorDefinitionStore _definitions;
    private readonly IConnectionStore _connections;
    private readonly IRelationalProviderRegistry _providers;
    private readonly IReadOnlyStatementValidator _validator;
    private readonly RelationalConnectionResolver _resolver;
    private readonly IResultArtifactSink _sink;
    private readonly IRelationalUsageRecorder _recorder;
    private readonly IRunAttributionReader _attribution;
    private readonly ConnectionConcurrencyLimiter _limiter;
    private readonly RelationalEngineOptions _options;
    private readonly ILogger<RelationalToolRuntime> _logger;

    /// <summary>Creates the runtime.</summary>
    /// <param name="definitions">Reads definition versions by id and tenant.</param>
    /// <param name="connections">Reads connections and revisions by id and tenant.</param>
    /// <param name="providers">The operational providers of this process (C7).</param>
    /// <param name="validator">The read-only statement validator (R13).</param>
    /// <param name="resolver">Details, policy and login in the safe order.</param>
    /// <param name="sink">Stores large results as artifacts.</param>
    /// <param name="recorder">Usage and audit records.</param>
    /// <param name="attribution">The run's own project and user, from its records.</param>
    /// <param name="limiter">Per-connection concurrency (R23).</param>
    /// <param name="options">Operator options (limits can only be lowered).</param>
    /// <param name="logger">Logger (ids, counts and codes only).</param>
    public RelationalToolRuntime(
        IConnectorDefinitionStore definitions, IConnectionStore connections, IRelationalProviderRegistry providers, IReadOnlyStatementValidator validator,
        RelationalConnectionResolver resolver, IResultArtifactSink sink, IRelationalUsageRecorder recorder, IRunAttributionReader attribution,
        ConnectionConcurrencyLimiter limiter, IOptions<RelationalEngineOptions> options, ILogger<RelationalToolRuntime> logger)
    {
        _definitions = definitions;
        _connections = connections;
        _providers = providers;
        _validator = validator;
        _resolver = resolver;
        _sink = sink;
        _recorder = recorder;
        _attribution = attribution;
        _limiter = limiter;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an operation key that is not query, read_table or describe_schema; refuse when no relational provider is operational in this process.
    /// 2. Load the definition version (Published or Deprecated only) and the connection with its Active revision, by id and the run's tenant; the credential pair must match (C19).
    /// 3. Require the engine and provider in this process, re-validate the manifest, check its hash, find the operation and match its kind to the tool's operation key.
    /// 4. Bind the arguments against the declaration; re-validate an approved query's template.
    /// 5. Take the concurrency slot; resolve details, policy and login; run the provider with the clamped limits; always dispose the login and free the slot.
    /// 6. Shape the records (or describe output), store a large result as an artifact, add untrusted:true, write the usage record, then return the result.
    /// </remarks>
    public async Task<RelationalToolOutcome> RunAsync(RelationalToolCall call, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        // A tool that names a Relational connector operation (query, read_table, describe_schema) must run a manifest operation of that kind; a
        // definition-backed HttpApi tool whose pinned version is Relational has no tool operation key and runs whatever kind the manifest declares.
        var kind = call.ToolOperationKey is null ? null : RelationalConstants.KindForOperationKey(call.ToolOperationKey);
        if (call.ToolOperationKey is not null && kind is null)
        {
            return await RefuseAsync(call, null, null, null, RelationalErrorCodes.DefinitionInvalid, watch, cancellationToken).ConfigureAwait(false);
        }

        if (_providers.OperationalProviderNames.Count == 0)
        {
            return await RefuseAsync(call, kind, null, null, RelationalErrorCodes.EngineNotAvailable, watch, cancellationToken).ConfigureAwait(false);
        }

        var version = await _definitions.FindVersionAsync(call.TenantId, call.DefinitionVersionId, cancellationToken).ConfigureAwait(false);
        if (version is null || version.DefinitionArchived || version.Status is not ("Published" or "Deprecated"))
        {
            return await RefuseAsync(call, kind, null, null, RelationalErrorCodes.DefinitionNotPublished, watch, cancellationToken).ConfigureAwait(false);
        }

        var detail = await _connections.FindAsync(call.TenantId, call.ConnectionId, cancellationToken).ConfigureAwait(false);
        var revision = detail is not null && !detail.Connection.IsArchived && detail.Connection.ActiveRevisionId is { } activeId
            ? detail.Revisions.FirstOrDefault(r => r.RevisionId == activeId && r.Status == "Active")
            : null;
        if (detail is null || revision is null)
        {
            // Foreign, missing, archived and no-active-revision are one answer (R27); the login source is never reached.
            return await RefuseAsync(call, kind, null, null, RelationalErrorCodes.ConnectionNotFound, watch, cancellationToken).ConfigureAwait(false);
        }

        if (detail.Connection.DefinitionId != version.DefinitionId)
        {
            return await RefuseAsync(call, kind, version.DefinitionVersionId, revision.RevisionId, RelationalErrorCodes.DefinitionInvalid, watch, cancellationToken).ConfigureAwait(false);
        }

        if (!string.Equals(revision.CredentialTargetType, call.ToolCredentialTargetType, StringComparison.Ordinal)
            || !string.Equals(revision.CredentialScopeName, call.ToolCredentialScopeName, StringComparison.Ordinal))
        {
            return await RefuseAsync(call, kind, version.DefinitionVersionId, revision.RevisionId, ConnectionChanged, watch, cancellationToken, "This tool's connection changed its credential scope since the tool was published, so nothing was run.").ConfigureAwait(false);
        }

        var provider = string.Equals(version.Engine, RelationalConstants.EngineType, StringComparison.Ordinal) ? _providers.Find(version.Provider) : null;
        if (provider is null)
        {
            return await RefuseAsync(call, kind, version.DefinitionVersionId, revision.RevisionId, RelationalErrorCodes.EngineNotAvailable, watch, cancellationToken).ConfigureAwait(false);
        }

        var parsed = RelationalManifestParser.Parse(version.ManifestJson, _providers.OperationalProviderNames);
        if (!parsed.IsValid
            || version.ManifestSha256 is null
            || !string.Equals(ConnectorDefinitionService.Sha256Hex(version.ManifestJson), version.ManifestSha256, StringComparison.Ordinal))
        {
            _logger.LogError("Definition version {DefinitionVersionId} failed re-validation at run time; nothing was sent.", version.DefinitionVersionId);
            return await RefuseAsync(call, kind, version.DefinitionVersionId, revision.RevisionId, RelationalErrorCodes.DefinitionInvalid, watch, cancellationToken).ConfigureAwait(false);
        }

        var manifest = parsed.Manifest!;
        var spec = manifest.Operations.FirstOrDefault(o => string.Equals(o.Key, call.DefinitionOperationKey, StringComparison.Ordinal));
        if (spec is null || (kind is not null && !string.Equals(spec.Kind, kind, StringComparison.Ordinal)))
        {
            return await RefuseAsync(call, kind, version.DefinitionVersionId, revision.RevisionId, RelationalErrorCodes.DefinitionInvalid, watch, cancellationToken).ConfigureAwait(false);
        }

        kind = spec.Kind;

        var bound = RelationalArgumentBinder.Bind(spec, call.ArgumentsJson);
        if (!bound.IsOk)
        {
            return await RefuseAsync(call, kind, version.DefinitionVersionId, revision.RevisionId, bound.ErrorCode!, watch, cancellationToken, message: bound.Message, operationKey: spec.Key).ConfigureAwait(false);
        }

        var operation = bound.Operation;
        if (operation is ApprovedQueryOperation query)
        {
            var verdict = _validator.Validate(query.Template, spec.Parameters.Select(p => new RelationalParameterDeclaration(p.Name, p.Type, p.Sensitive)).ToList(), spec.Columns);
            if (!verdict.IsAccepted)
            {
                var code = string.Equals(verdict.Code, RelationalErrorCodes.ValidatorUnavailable, StringComparison.Ordinal) ? RelationalErrorCodes.ValidatorUnavailable : RelationalErrorCodes.DefinitionInvalid;
                _logger.LogWarning("Definition version {DefinitionVersionId} operation failed the read-only validator ({Code}); nothing was sent.", version.DefinitionVersionId, verdict.Code);
                return await RefuseAsync(call, kind, version.DefinitionVersionId, revision.RevisionId, code, watch, cancellationToken, operationKey: spec.Key).ConfigureAwait(false);
            }

            // SE-B12: the names the statement reads travel with it, so the adapter refuses a synonym or any other non-table, non-view object before the statement runs.
            operation = query with { ReadsFrom = verdict.ReadsFrom };
        }

        var cap = ResultLimits.EffectiveCap(revision.MaxRecordsPerCall, call.ToolMaxRecordsPerCall, spec.Limit);
        if (bound.RequestedLimit is { } requested)
        {
            cap = Math.Min(cap, requested);
        }

        var timeout = Math.Min(spec.TimeoutSeconds ?? manifest.TimeoutSeconds ?? _options.EffectiveTimeoutSeconds(), _options.EffectiveTimeoutSeconds());
        var limits = new RelationalExecutionLimits(cap, _options.EffectiveMaxBytes(), RelationalLimits.ClampTimeoutSeconds(timeout));

        using var slot = await _limiter.TryAcquireAsync(call.ConnectionId, cancellationToken).ConfigureAwait(false);
        if (slot is null)
        {
            return await RefuseAsync(call, kind, version.DefinitionVersionId, revision.RevisionId, RelationalErrorCodes.ConnectionBusy, watch, cancellationToken, operationKey: spec.Key).ConfigureAwait(false);
        }

        var resolved = await _resolver.ResolveAsync(call.TenantId, call.ConnectionId, revision.RevisionId, new DatabaseLoginPurpose.RunCall(call.RunId, call.NodeId, call.ToolVersionId, call.DefinitionOperationKey), cancellationToken, call.ToolCredentialScopeName).ConfigureAwait(false);
        if (!resolved.IsResolved)
        {
            var action = resolved.Stage switch
            {
                ResolutionStage.LoginRefused => RelationalAuditActions.LoginRefused,
                ResolutionStage.TargetRefused => RelationalAuditActions.TargetRefused,
                _ => RelationalAuditActions.QueryRefused,
            };
            return await RefuseAsync(call, kind, version.DefinitionVersionId, revision.RevisionId, resolved.Code!, watch, cancellationToken, operationKey: spec.Key, action: action).ConfigureAwait(false);
        }

        using var login = resolved.Login!;
        var context = new RelationalCallContext(call.TenantId, call.ConnectionId, revision.RevisionId, resolved.Details!, login, limits, _resolver.Policy);
        IReadOnlyList<JsonElement> records;
        var moreAvailable = false;
        string? truncatedBy = null;
        long bytes = 0;
        var cellsTruncated = false;
        try
        {
            switch (operation)
            {
                case null:
                    var described = await provider.DescribeSchemaAsync(new DescribeSchemaRequest(context, spec.Objects), cancellationToken).ConfigureAwait(false);
                    if (!described.IsOk)
                    {
                        return await FailAsync(call, kind, version.DefinitionVersionId, revision.RevisionId, described.ErrorCode!, watch, spec.Key, 0, 0, cancellationToken).ConfigureAwait(false);
                    }

                    records = DescribeRecords(described);
                    break;
                default:
                    var read = await provider.ExecuteReadAsync(new RelationalReadRequest(context, operation), cancellationToken).ConfigureAwait(false);
                    if (!read.IsOk)
                    {
                        return await FailAsync(call, kind, version.DefinitionVersionId, revision.RevisionId, read.ErrorCode!, watch, spec.Key, read.Records.Count, read.BytesRead, cancellationToken).ConfigureAwait(false);
                    }

                    records = read.Records;
                    moreAvailable = read.Truncated;
                    truncatedBy = read.TruncatedBy;
                    bytes = read.BytesRead;
                    cellsTruncated = read.CellsTruncated;
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // R10: the adapter maps driver errors itself; anything that still escapes is logged by type only and never reaches the model.
            _logger.LogError("Relational provider call for connection {ConnectionId} raised {ExceptionType}; mapped to {Code}.", call.ConnectionId, ex.GetType().Name, RelationalErrorCodes.DbQueryFailed);
            return await FailAsync(call, kind, version.DefinitionVersionId, revision.RevisionId, RelationalErrorCodes.DbQueryFailed, watch, spec.Key, 0, 0, cancellationToken).ConfigureAwait(false);
        }

        var shaped = ResultShaper.Shape(records, cap, moreAvailable);
        string json;
        Guid? artifactId = null;
        if (shaped.IsInline)
        {
            json = shaped.ToToolJson(null, null);
        }
        else
        {
            var written = await _sink.WriteAsync(new ArtifactSinkScope(call.TenantId, call.RunId, call.NodeId, call.ToolVersionId), shaped.ArtifactDocument, shaped.RowCount, cancellationToken).ConfigureAwait(false);
            artifactId = written.ArtifactId;
            json = shaped.ToToolJson(written.ArtifactId, written.UnavailableCode);
        }

        var root = JsonNode.Parse(json)!.AsObject();
        root["untrusted"] = true;
        if (truncatedBy is not null && shaped.Truncated)
        {
            root["truncatedBy"] = truncatedBy;
        }

        if (cellsTruncated)
        {
            root["cellTruncated"] = true;
        }

        try
        {
            var attribution = await ReadAttributionAsync(call, cancellationToken).ConfigureAwait(false);
            await _recorder.RecordAsync(
                new RelationalUsageRecord(
                    RelationalAuditActions.QueryExecuted, call.TenantId, attribution.ProjectId, call.RunId, call.NodeId, null, attribution.UserId, version.DefinitionVersionId, spec.Key, kind, call.ToolVersionId,
                    call.ConnectionId, revision.RevisionId, shaped.RowCount, shaped.Truncated, shaped.Truncated ? truncatedBy ?? "rows" : null, bytes, watch.ElapsedMilliseconds, artifactId, "OK", Capability: call.Capability),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Relational usage record for connection {ConnectionId} could not be written ({ExceptionType}); the result is withheld.", call.ConnectionId, ex.GetType().Name);
            return RelationalToolOutcome.Fail(RelationalErrorCodes.UsageRecordFailed);
        }

        _logger.LogInformation(
            "Relational call: connection {ConnectionId} revision {RevisionId} operation {OperationKey} kind {Kind} returned {RowCount} row(s), truncated={Truncated}, stored={Stored}.",
            call.ConnectionId, revision.RevisionId, spec.Key, kind, shaped.RowCount, shaped.Truncated, !shaped.IsInline);
        return new RelationalToolOutcome(root.ToJsonString(), null, null, false);
    }

    /// <summary>Turns a describe-schema answer into one record per declared object, with every identifier sanitised as untrusted text (R17, R18).</summary>
    /// <param name="described">A successful describe-schema result.</param>
    /// <returns>JSON records {schema, name, found, columns:[{name, type, nullable}]}.</returns>
    private static IReadOnlyList<JsonElement> DescribeRecords(DescribeSchemaResult described) =>
        described.Objects.Select(o => JsonSerializer.SerializeToElement(new
        {
            schema = IntrospectionProposalBuilder.SanitizeIdentifier(o.Schema),
            name = IntrospectionProposalBuilder.SanitizeIdentifier(o.Name),
            found = o.Found,
            columns = o.Columns.Select(c => new { name = IntrospectionProposalBuilder.SanitizeIdentifier(c.Name), type = IntrospectionProposalBuilder.SanitizeIdentifier(c.SqlType), nullable = c.Nullable }),
        })).ToList();

    /// <summary>Reads the run's project and user; an unknown run gives no attribution rather than failing the call.</summary>
    private async Task<RunAttribution> ReadAttributionAsync(RelationalToolCall call, CancellationToken cancellationToken)
    {
        try
        {
            return await _attribution.GetAsync(call.TenantId, call.RunId, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            return RunAttribution.None;
        }
    }

    /// <summary>Records a refusal (best effort) and returns it; nothing was sent to a customer database.</summary>
    private async Task<RelationalToolOutcome> RefuseAsync(
        RelationalToolCall call, string? kind, Guid? definitionVersionId, Guid? revisionId, string code, Stopwatch watch, CancellationToken cancellationToken,
        string? message = null, string? operationKey = null, string action = RelationalAuditActions.QueryRefused)
    {
        await TryRecordAsync(call, action, kind, definitionVersionId, revisionId, operationKey, 0, 0, watch, code, cancellationToken).ConfigureAwait(false);
        _logger.LogWarning("Relational call refused with {Code} for connection {ConnectionId}; nothing was executed.", code, call.ConnectionId);
        return message is null ? RelationalToolOutcome.Refuse(code) : new RelationalToolOutcome(null, code, message, true);
    }

    /// <summary>Records a failure after connecting (best effort) and returns it.</summary>
    private async Task<RelationalToolOutcome> FailAsync(
        RelationalToolCall call, string? kind, Guid? definitionVersionId, Guid? revisionId, string code, Stopwatch watch, string operationKey, int rows, long bytes, CancellationToken cancellationToken)
    {
        // S1 and W32 refusals happen after the login but before any command: they are target refusals in the audit trail (relational.target.refused), not query failures.
        var action = RelationalAuditActions.IsTargetRefusalCode(code) ? RelationalAuditActions.TargetRefused : RelationalAuditActions.QueryFailed;
        await TryRecordAsync(call, action, kind, definitionVersionId, revisionId, operationKey, rows, bytes, watch, code, cancellationToken).ConfigureAwait(false);
        _logger.LogWarning("Relational call failed with {Code} for connection {ConnectionId}.", code, call.ConnectionId);
        return RelationalToolOutcome.Fail(code);
    }

    /// <summary>Writes a refusal or failure record; a recorder failure is logged and never replaces the outcome.</summary>
    private async Task TryRecordAsync(
        RelationalToolCall call, string action, string? kind, Guid? definitionVersionId, Guid? revisionId, string? operationKey, int rows, long bytes, Stopwatch watch, string code, CancellationToken cancellationToken)
    {
        try
        {
            var attribution = await ReadAttributionAsync(call, cancellationToken).ConfigureAwait(false);
            await _recorder.RecordAsync(
                new RelationalUsageRecord(
                    action, call.TenantId, attribution.ProjectId, call.RunId, call.NodeId, null, attribution.UserId, definitionVersionId, operationKey, kind, call.ToolVersionId, call.ConnectionId, revisionId,
                    action == RelationalAuditActions.QueryFailed ? rows : null, false, null, action == RelationalAuditActions.QueryFailed ? bytes : null, watch.ElapsedMilliseconds, null, code, Capability: call.Capability),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("Relational audit record {Action} could not be written ({ExceptionType}).", action, ex.GetType().Name);
        }
    }
}
