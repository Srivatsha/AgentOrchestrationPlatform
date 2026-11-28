// File: QueueDispatchAudit.cs
// The Platform API's use of the shared platform audit for queue dispatch (build-queue-dispatch; threat note queue-dispatch.md QD-C17 and QD-A09). Event types (registered here, in the host):
//   queues.item.added-by-run   category queues; typed TenantId, ProjectId, WorkflowId, RunId; attributes queueId, itemId, duplicate; typed NodeId. Granted. A NEW item's record is REQUIRED: the
//                              store calls this adapter before it commits the insert, and a failed write rolls the insert back (the route answers 503 and nothing was added). A replay
//                              (duplicate true) is best effort.
//   queues.item.add-denied     the same shape, Outcome Denied, with a fixed reason code. Best effort.
//   queues.items.read-by-run   category queues; attributes queueId, count, truncated, includeContent, statusFilter, hasBatchFilter, hasDateFilter. Granted is REQUIRED and written
//                              before the response; Denied carries the reason code and is best effort.
// The caller context is the ambient one of the HTTP request (the Agent Runner's service principal, its client id and the token's tenant).
// Never recorded: item content, a reference, a batch id, a result, a date value, the node key's iteration part or any bound value.

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.QueuesService.Application.Dispatch;
using AgentPlatform.QueuesService.Application.Interfaces;

namespace AgentPlatform.PlatformApi;

/// <summary>
/// Confirms a run's project exists in the acting tenant, over the tenant-filtered project reader ONLY (build-queue-dispatch). The caller of a dispatch route is the Runner's service
/// principal acting for a run, so the question is not "may this person reach the project" and IProjectAccessPolicy is deliberately not used on this path.
/// </summary>
public sealed class RunProjectValidator : IRunProjectValidator
{
    private readonly AgentPlatform.ProjectsService.Application.Interfaces.IProjectReader _reader;

    /// <summary>Creates the validator.</summary>
    /// <param name="reader">The tenant-filtered project reader (the ambient tenant is the token's).</param>
    public RunProjectValidator(AgentPlatform.ProjectsService.Application.Interfaces.IProjectReader reader) => _reader = reader;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Look the project up through the tenant-filtered reader; a missing project and another tenant's project both come back null.
    /// 2. Report whether one came back.
    /// </remarks>
    public async Task<bool> ProjectExistsAsync(Guid projectId) => await _reader.FindAsync(projectId).ConfigureAwait(false) is not null;
}

/// <summary>The audit event types of queue dispatch.</summary>
public sealed class QueueDispatchAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>An item was added by a run's Add to queue step (or an exact replay of one).</summary>
    public const string ItemAddedByRun = "queues.item.added-by-run";

    /// <summary>An add was refused.</summary>
    public const string ItemAddDenied = "queues.item.add-denied";

    /// <summary>A run's Read queue items step read items (or was refused).</summary>
    public const string ItemsReadByRun = "queues.items.read-by-run";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(
            ItemAddedByRun,
            QueueConsumerAuditEventTypes.QueuesCategory,
            AuditAttributeSpec.Identifier("queueId", loggable: true),
            AuditAttributeSpec.Identifier("itemId", loggable: true),
            AuditAttributeSpec.Flag("duplicate", loggable: true)),
        AuditEventTypeDefinition.Of(
            ItemAddDenied,
            QueueConsumerAuditEventTypes.QueuesCategory,
            AuditAttributeSpec.Identifier("queueId", loggable: true),
            AuditAttributeSpec.Identifier("itemId", loggable: true)),
        AuditEventTypeDefinition.Of(
            ItemsReadByRun,
            QueueConsumerAuditEventTypes.QueuesCategory,
            AuditAttributeSpec.Identifier("queueId", loggable: true),
            AuditAttributeSpec.Integer("count", loggable: true),
            AuditAttributeSpec.Flag("truncated", loggable: true),
            AuditAttributeSpec.Flag("includeContent", loggable: true),
            AuditAttributeSpec.Text("statusFilter", 20, loggable: true),
            AuditAttributeSpec.Flag("hasBatchFilter", loggable: true),
            AuditAttributeSpec.Flag("hasDateFilter", loggable: true)),
    };
}

/// <summary>Writes the queue dispatch records through the shared audit writer, with the ambient request caller.</summary>
public sealed class QueueDispatchAuditAdapter : IQueueDispatchAudit
{
    private readonly IAuditWriter _writer;
    private readonly IAuditCallerContextAccessor _context;
    private readonly ILogger<QueueDispatchAuditAdapter> _logger;

    /// <summary>Creates the adapter.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="context">The ambient caller context (the HTTP request's).</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    public QueueDispatchAuditAdapter(IAuditWriter writer, IAuditCallerContextAccessor context, ILogger<QueueDispatchAuditAdapter> logger)
    {
        _writer = writer;
        _context = context;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Map the kind to its event type and outcome; build typed tenant, project, workflow and run, and only the declared, non-null ids, counts and flags as attributes.
    /// 2. Append with the ambient caller context. A granted add or read is required: a failure propagates (the caller rolls back or answers 503). Every other kind is best effort:
    ///    log the exception type only and return.
    /// </remarks>
    public async Task RecordAsync(DispatchAuditRecord record, CancellationToken cancellationToken)
    {
        var (eventType, outcome, required) = record.Kind switch
        {
            DispatchAuditKind.AddGranted => (QueueDispatchAuditEventTypes.ItemAddedByRun, AuditOutcome.Granted, true),
            DispatchAuditKind.AddDuplicate => (QueueDispatchAuditEventTypes.ItemAddedByRun, AuditOutcome.Granted, false),
            DispatchAuditKind.AddDenied => (QueueDispatchAuditEventTypes.ItemAddDenied, AuditOutcome.Denied, false),
            DispatchAuditKind.ReadGranted => (QueueDispatchAuditEventTypes.ItemsReadByRun, AuditOutcome.Granted, true),
            _ => (QueueDispatchAuditEventTypes.ItemsReadByRun, AuditOutcome.Denied, false),
        };

        var attributes = new Dictionary<string, object?>();
        if (record.QueueId is { } queueId)
        {
            attributes["queueId"] = queueId;
        }

        if (record.ItemId is { } itemId && record.Kind != DispatchAuditKind.ReadGranted && record.Kind != DispatchAuditKind.ReadDenied)
        {
            attributes["itemId"] = itemId;
        }

        if (record.Kind == DispatchAuditKind.AddGranted || record.Kind == DispatchAuditKind.AddDuplicate)
        {
            attributes["duplicate"] = record.Kind == DispatchAuditKind.AddDuplicate;
        }

        if (record.Kind == DispatchAuditKind.ReadGranted)
        {
            attributes["count"] = record.Count ?? 0;
            attributes["truncated"] = record.Truncated ?? false;
            attributes["includeContent"] = record.IncludeContent ?? false;
            attributes["statusFilter"] = record.StatusFilter ?? "Any";
            attributes["hasBatchFilter"] = record.HasBatchFilter ?? false;
            attributes["hasDateFilter"] = record.HasDateFilter ?? false;
        }

        var auditEvent = new AuditEvent
        {
            Category = QueueConsumerAuditEventTypes.QueuesCategory,
            EventType = eventType,
            Outcome = outcome,
            ReasonCode = record.ReasonCode,
            TenantId = record.TenantId,
            ProjectId = record.ProjectId,
            WorkflowId = record.WorkflowId,
            RunId = record.RunId,
            NodeId = record.NodeId,
            Caller = _context.Current,
            Attributes = attributes,
        };

        try
        {
            await _writer.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!required && ex is not OperationCanceledException)
        {
            _logger.LogError("The queue dispatch audit event {EventType} could not be written ({FailureType}); the refusal or replay stands.", eventType, ex.GetType().Name);
        }
    }
}
