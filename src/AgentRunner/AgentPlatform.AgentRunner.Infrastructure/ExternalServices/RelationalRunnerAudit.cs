// File: RelationalRunnerAudit.cs
// The Runner's relational audit (build-connection-wizard part B; connection-wizard.md section 7, controls W29 to W33, W40): the event types and the two writers over the shared platform audit.
//   * runner.database.login-delivered (category credentials): a relational SQL login was leased and handed to the engine (Granted), or refused (Error with a fixed reason: LeaseDenied,
//     LeaseFailed, SecretShapeInvalid, DestinationMismatch, NotSubmitted, Unavailable, HostInvalid). Typed columns TenantId, RunId, ScopeName, LeaseId; attributes connectionId, purpose
//     (RunCall, ConnectionTest, Introspection), hostPolicy and relationalJobId. NEVER a user name, a password, a vault path, a key id or the server address.
//   * relational.* (category relational): the engine's usage and audit actions (query executed/refused/failed, connection tested, introspection completed, login refused, target refused)
//     through IRelationalUsageRecorder (and relational.query.tested, the query test record of project connections part b: REQUIRED, written before the result is stored, with a fixed attribute set: connection,
//     revision, job, requester, SHA-256 of the query text, column and row counts, truncated, loginCanWrite), so these are in the platform audit trail and not only in logs. Ids, counts and codes only (RelationalUsageRecord has no field that can hold a value).
// build-project-connections SE-P12: a delivery for a lease a project link decided records the ISSUED pair's scope name in the ScopeName column and the linkId and linkRevisionId attributes.
// The caller is the Runner's registered service client acting for the tenant, built explicitly because a worker has no HTTP request. A write that is required throws, so the caller can
// withhold the login or the result (R47); the engine's own refusal text never carries a server, a login or a driver message.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.RelationalEngine.Application.Usage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>The audit event types of the Runner's relational path.</summary>
public sealed class RelationalRunnerAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The event type of a delivered or refused relational login.</summary>
    public const string LoginDelivered = "runner.database.login-delivered";

    /// <summary>The category of the engine's own events.</summary>
    public const string RelationalCategory = "relational";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = BuildDefinitions();

    /// <summary>Builds the definitions: the login event and one definition per engine action, all with the same attribute list.</summary>
    private static IEnumerable<AuditEventTypeDefinition> BuildDefinitions()
    {
        var list = new List<AuditEventTypeDefinition>
        {
            AuditEventTypeDefinition.Of(
                LoginDelivered,
                RunnerAuditEventTypes.Category,
                AuditAttributeSpec.Identifier("connectionId", loggable: true),
                AuditAttributeSpec.Text("purpose", 20, loggable: true),
                AuditAttributeSpec.Text("hostPolicy", 30, loggable: true),
                AuditAttributeSpec.Identifier("relationalJobId", loggable: true),
                AuditAttributeSpec.Text("revisionState", 10, loggable: true),
                AuditAttributeSpec.Flag("submitted", loggable: true),
                AuditAttributeSpec.Identifier("linkId", loggable: true),
                AuditAttributeSpec.Identifier("linkRevisionId", loggable: true)),
        };
        foreach (var action in new[]
        {
            RelationalAuditActions.QueryExecuted, RelationalAuditActions.QueryRefused, RelationalAuditActions.QueryFailed, RelationalAuditActions.ConnectionTested,
            RelationalAuditActions.IntrospectionCompleted, RelationalAuditActions.LoginRefused, RelationalAuditActions.TargetRefused,
        })
        {
            list.Add(AuditEventTypeDefinition.Of(
                action,
                RelationalCategory,
                AuditAttributeSpec.Identifier("connectionId", loggable: true),
                AuditAttributeSpec.Identifier("revisionId", loggable: true),
                AuditAttributeSpec.Identifier("toolVersionId", loggable: true),
                AuditAttributeSpec.Identifier("definitionVersionId", loggable: true),
                AuditAttributeSpec.Text("operationKey", 64, loggable: true),
                AuditAttributeSpec.Text("operationKind", 20, loggable: true),
                AuditAttributeSpec.Integer("rowCount", loggable: true),
                AuditAttributeSpec.Integer("bytes", loggable: true),
                AuditAttributeSpec.Flag("truncated", loggable: true),
                AuditAttributeSpec.Identifier("artifactId", loggable: true),
                AuditAttributeSpec.Text("capability", 20, loggable: true))); // build-capabilities-17b: the capability key of a capability action
        }

        // SE-B09: the query test record: fixed fields only (ids, a digest of the text, counts, flags); never the text, a value or a row. Outcome code is the reason code, elapsed time the duration.
        list.Add(AuditEventTypeDefinition.Of(
            RelationalAuditActions.QueryTested,
            RelationalCategory,
            AuditAttributeSpec.Identifier("connectionId", loggable: true),
            AuditAttributeSpec.Identifier("revisionId", loggable: true),
            AuditAttributeSpec.Identifier("jobId", loggable: true),
            AuditAttributeSpec.Identifier("requestedBy", loggable: true),
            AuditAttributeSpec.Digest("queryTextSha256", loggable: true),
            AuditAttributeSpec.Integer("columnCount", loggable: true),
            AuditAttributeSpec.Integer("rowCount", loggable: true),
            AuditAttributeSpec.Flag("truncated", loggable: true),
            AuditAttributeSpec.Flag("loginCanWrite", loggable: true)));

        // build-project-connections-b L2: the link login check record: fixed fields only (ids and the loginCanWrite flag); the outcome code is the reason code, the elapsed time the duration.
        list.Add(AuditEventTypeDefinition.Of(
            RelationalAuditActions.LinkLoginChecked,
            RelationalCategory,
            AuditAttributeSpec.Identifier("connectionId", loggable: true),
            AuditAttributeSpec.Identifier("revisionId", loggable: true),
            AuditAttributeSpec.Identifier("linkId", loggable: true),
            AuditAttributeSpec.Identifier("linkRevisionId", loggable: true),
            AuditAttributeSpec.Identifier("jobId", loggable: true),
            AuditAttributeSpec.Identifier("requestedBy", loggable: true),
            AuditAttributeSpec.Flag("loginCanWrite", loggable: true)));
        return list;
    }
}

/// <summary>The facts of one relational login delivery or refusal. No user name, password, vault path or address.</summary>
/// <param name="TenantId">The run's or job's tenant.</param>
/// <param name="RunId">The run, or null for a job.</param>
/// <param name="RelationalJobId">The relational job, or null for a run call.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="ScopeName">The credential scope name (a label chosen by the author, not a secret).</param>
/// <param name="LeaseId">The Broker's lease id when one was obtained.</param>
/// <param name="Purpose">RunCall, ConnectionTest or Introspection.</param>
/// <param name="Delivered">True when the login was handed to the engine.</param>
/// <param name="ReasonCode">The fixed refusal reason, or null when delivered.</param>
/// <param name="HostPolicy">Bound, BrokerDecided or the refusal code of the binding decision (the login goes only to the approved connection's destination). Unbound appears only in records written before the binding rule.</param>
/// <param name="RevisionState">Draft or Active: the state of the revision whose destination was decided (the <c>revisionState</c> attribute); null when unknown.</param>
/// <param name="Submitted">For an ApprovedDestination delivery only: whether the Draft had an open submission (the <c>submitted</c> attribute); null otherwise.</param>
/// <param name="LinkId">build-project-connections SE-P12: the project link whose login was issued (then <paramref name="ScopeName"/> is the ISSUED pair's scope name); null otherwise (the <c>linkId</c> attribute).</param>
/// <param name="LinkRevisionId">The Approved link revision the issued pair came from (the <c>linkRevisionId</c> attribute); null otherwise.</param>
public sealed record DatabaseLoginDelivery(
    Guid TenantId, Guid? RunId, Guid? RelationalJobId, Guid ConnectionId, string ScopeName, Guid? LeaseId, string Purpose, bool Delivered, string? ReasonCode, string? HostPolicy, string? RevisionState = null, bool? Submitted = null,
    Guid? LinkId = null, Guid? LinkRevisionId = null);

/// <summary>Records relational login deliveries in the platform audit.</summary>
public interface IDatabaseLoginDeliveryAudit
{
    /// <summary>Records one delivery or refusal.</summary>
    /// <param name="delivery">The facts.</param>
    /// <param name="required">True: a failed write throws so the caller refuses the login. False: a failed write is logged and swallowed.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the record is written.</returns>
    Task RecordAsync(DatabaseLoginDelivery delivery, bool required, CancellationToken cancellationToken);
}

/// <summary>The fail-closed audit of a host that composed no platform audit: a required write throws, so no login is ever delivered without a record.</summary>
public sealed class UnavailableDatabaseLoginDeliveryAudit : IDatabaseLoginDeliveryAudit
{
    /// <inheritdoc/>
    /// <remarks>Steps: a required write throws InvalidOperationException (the source then withholds the login); an optional write is dropped.</remarks>
    public Task RecordAsync(DatabaseLoginDelivery delivery, bool required, CancellationToken cancellationToken) =>
        required ? throw new InvalidOperationException("No platform audit is configured for relational login delivery.") : Task.CompletedTask;
}

/// <summary>Writes login deliveries and the engine's relational events through the shared audit writer.</summary>
public sealed class RelationalRunnerAudit : IDatabaseLoginDeliveryAudit, IRelationalUsageRecorder
{
    private readonly IAuditWriter _writer;
    private readonly AuditCallerContextBuilder _contexts;
    private readonly string _clientId;
    private readonly IRelationalUsageRecorder? _log;
    private readonly ILogger<RelationalRunnerAudit> _logger;

    /// <summary>Creates the writer.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="contexts">Builds the explicit caller context.</param>
    /// <param name="serviceAuth">The Runner's service-auth settings (the registered client id).</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    /// <param name="log">The structured-log recorder to forward every usage record to as well (operational telemetry, not the audit trail); optional.</param>
    public RelationalRunnerAudit(IAuditWriter writer, AuditCallerContextBuilder contexts, IOptions<ServiceAuthOptions> serviceAuth, ILogger<RelationalRunnerAudit> logger, IRelationalUsageRecorder? log = null)
    {
        _writer = writer;
        _contexts = contexts;
        _clientId = serviceAuth.Value.ClientId;
        _logger = logger;
        _log = log;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build the explicit caller context: the Runner's service client for the tenant, correlated by run id or job id.
    /// 2. Granted when delivered, Error with the reason otherwise; the typed columns and the declared attributes only.
    /// 3. Append. A failure throws when required, otherwise it is logged by type and swallowed.
    /// </remarks>
    public async Task RecordAsync(DatabaseLoginDelivery delivery, bool required, CancellationToken cancellationToken)
    {
        var attributes = new Dictionary<string, object?>
        {
            ["connectionId"] = delivery.ConnectionId,
            ["purpose"] = delivery.Purpose,
        };
        if (delivery.HostPolicy is { } hostPolicy)
        {
            attributes["hostPolicy"] = hostPolicy;
        }

        if (delivery.RelationalJobId is { } jobId)
        {
            attributes["relationalJobId"] = jobId;
        }

        // Option 2 (owner, 2026-11-25): the revision's state, and for an ApprovedDestination delivery whether the Draft was submitted. Fixed codes only.
        if (delivery.RevisionState is { } revisionState)
        {
            attributes["revisionState"] = revisionState;
        }

        if (delivery.Submitted is { } submitted)
        {
            attributes["submitted"] = submitted;
        }

        if (delivery.LinkId is { } linkId)
        {
            attributes["linkId"] = linkId;
        }

        if (delivery.LinkRevisionId is { } linkRevisionId)
        {
            attributes["linkRevisionId"] = linkRevisionId;
        }

        var auditEvent = new AuditEvent
        {
            Category = RunnerAuditEventTypes.Category,
            EventType = RelationalRunnerAuditEventTypes.LoginDelivered,
            Outcome = delivery.Delivered ? AuditOutcome.Granted : AuditOutcome.Error,
            ReasonCode = delivery.Delivered ? null : delivery.ReasonCode ?? "NotDelivered",
            TenantId = delivery.TenantId,
            RunId = delivery.RunId,
            TargetType = "Relational",
            ScopeName = delivery.ScopeName,
            LeaseId = delivery.LeaseId,
            Caller = _contexts.ForService(_clientId, delivery.TenantId, (delivery.RunId ?? delivery.RelationalJobId)?.ToString("D")),
            Attributes = attributes,
        };
        try
        {
            await _writer.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("The database login delivery audit event could not be written ({FailureType}); the delivery proceeds.", ex.GetType().Name);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Forward the record to the structured-log recorder (best effort).
    /// 2. Map the engine action to the relational event: Granted for OK, Denied for a refusal action, Error otherwise; ids, counts and the code as the declared columns and attributes.
    /// 3. Append; a failure throws (the engine then withholds the result, R47, or logs it for a job).
    /// </remarks>
    public async Task RecordAsync(RelationalUsageRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (_log is not null)
        {
            await _log.RecordAsync(record, cancellationToken).ConfigureAwait(false);
        }

        var ok = string.Equals(record.Outcome, "OK", StringComparison.Ordinal);
        var refused = record.Action is RelationalAuditActions.QueryRefused or RelationalAuditActions.LoginRefused or RelationalAuditActions.TargetRefused;
        var attributes = new Dictionary<string, object?> { ["connectionId"] = record.ConnectionId, ["truncated"] = record.Truncated };
        Put(attributes, "revisionId", record.RevisionId);
        Put(attributes, "toolVersionId", record.ToolVersionId is { } toolVersion && toolVersion == Guid.Empty ? null : record.ToolVersionId); // N3: a capability call has no tool version (Guid.Empty is recorded as absent)
        Put(attributes, "definitionVersionId", record.DefinitionVersionId);
        Put(attributes, "operationKey", record.OperationKey);
        Put(attributes, "operationKind", record.OperationKind);
        Put(attributes, "rowCount", record.RowCount);
        Put(attributes, "bytes", record.Bytes);
        Put(attributes, "artifactId", record.ArtifactId);
        Put(attributes, "capability", record.Capability);
        if (string.Equals(record.Action, RelationalAuditActions.QueryTested, StringComparison.Ordinal))
        {
            // SE-B09: a query test record carries its own fixed attribute set (the engine actions' set does not apply to it).
            attributes.Clear();
            attributes["connectionId"] = record.ConnectionId;
            attributes["truncated"] = record.Truncated;
            Put(attributes, "revisionId", record.RevisionId);
            Put(attributes, "jobId", record.JobId);
            Put(attributes, "requestedBy", record.UserId);
            Put(attributes, "queryTextSha256", record.QueryTextSha256?.Hex);
            Put(attributes, "columnCount", record.ColumnCount);
            Put(attributes, "rowCount", record.RowCount);
            Put(attributes, "loginCanWrite", record.LoginCanWrite);
        }
        else if (string.Equals(record.Action, RelationalAuditActions.LinkLoginChecked, StringComparison.Ordinal))
        {
            // build-project-connections-b L2: the link login check record has its own fixed attribute set (ids and the loginCanWrite flag only).
            attributes.Clear();
            attributes["connectionId"] = record.ConnectionId;
            Put(attributes, "revisionId", record.RevisionId);
            Put(attributes, "linkId", record.LinkId);
            Put(attributes, "linkRevisionId", record.LinkRevisionId);
            Put(attributes, "jobId", record.JobId);
            Put(attributes, "requestedBy", record.UserId);
            Put(attributes, "loginCanWrite", record.LoginCanWrite);
        }

        var auditEvent = new AuditEvent
        {
            Category = RelationalRunnerAuditEventTypes.RelationalCategory,
            EventType = record.Action,
            Outcome = ok ? AuditOutcome.Granted : refused ? AuditOutcome.Denied : AuditOutcome.Error,
            ReasonCode = ok ? null : record.Outcome,
            TenantId = record.TenantId,
            ProjectId = record.ProjectId,
            RunId = record.RunId,
            NodeId = record.NodeKey,
            DurationMs = (int)Math.Min(record.DurationMs, int.MaxValue),
            Caller = _contexts.ForService(_clientId, record.TenantId, (record.RunId ?? record.JobId)?.ToString("D")),
            Attributes = attributes,
        };
        await _writer.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Adds an attribute when the value is not null.</summary>
    private static void Put(Dictionary<string, object?> attributes, string name, object? value)
    {
        if (value is not null)
        {
            attributes[name] = value;
        }
    }
}
