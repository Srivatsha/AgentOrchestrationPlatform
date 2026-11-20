// File: QueueConsumerAudit.cs
// The Platform API's use of the shared platform audit for the queue consumer (build-queue-consumer; threat note queue-consumer.md QC20 and QC21), plus the host adapter that lets
// the worker finalise runs through the Gateway's engine observer. Event types (registered here, in the host's own composition):
//   triggers.trigger.created | updated | enabled | disabled | deleted   category triggers; typed TenantId, ProjectId, WorkflowId; attributes triggerId, triggerType, queueId,
//                                       maxConcurrency. Granted for an applied change, Denied with a fixed reason code for a refusal. The caller context is the AMBIENT one of the HTTP
//                                       request (the signed-in user). A Granted write is REQUIRED (a failure propagates: the route answers 500 and the registry transaction that holds the change is rolled back, so the change does not stand, see TriggerAdminEndpoints); a Denied write is best effort.
//   queues.item.run-started | succeeded | failed | deferred | recovered   category queues; typed TenantId, ProjectId, WorkflowId, RunId; attributes itemId, queueId, triggerId,
//                                       attempt, willRetry, newStatus. The caller is the queue-consumer SERVICE principal (explicit context, never an HTTP one). Best effort: the item and the
//                                       link rows are the durable record and a failed audit write must never cause a second start; the failure is logged with the exception type only.
//                                       A deferral (Denied) goes through the coalescing writer so a trigger that is refused every cycle writes one row per window plus a summary, not a flood.
// Never recorded: an item payload, an error text, a webhook secret or hash, a token.

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;

using GatewayEntities = AgentPlatform.WebApiGateway.Domain.Entities;
using GatewayEnums = AgentPlatform.WebApiGateway.Domain.Enums;
using GatewayIds = AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.PlatformApi;

/// <summary>The audit event types of trigger administration and of the queue consumer.</summary>
public sealed class QueueConsumerAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category of trigger administration events.</summary>
    public const string TriggersCategory = "triggers";

    /// <summary>The category of queue item events.</summary>
    public const string QueuesCategory = "queues";

    /// <summary>The category of the email attachment grant event (shared with email intake).</summary>
    public const string IntakeCategory = "intake";

    /// <summary>The email attachment grant of a queue-started run was written (ids only: messageId, itemId, runId, triggerId; REQUIRED: if it cannot be written nothing starts).</summary>
    public const string ArtifactGrantCreated = "intake.artifact-grant.created";

    /// <summary>The trigger-created event type.</summary>
    public const string TriggerCreated = AgentPlatform.WorkflowRegistry.Application.Interfaces.TriggerAuditEventTypes.Created;

    /// <summary>The trigger-updated event type.</summary>
    public const string TriggerUpdated = AgentPlatform.WorkflowRegistry.Application.Interfaces.TriggerAuditEventTypes.Updated;

    /// <summary>The trigger-enabled event type.</summary>
    public const string TriggerEnabled = AgentPlatform.WorkflowRegistry.Application.Interfaces.TriggerAuditEventTypes.Enabled;

    /// <summary>The trigger-disabled event type.</summary>
    public const string TriggerDisabled = AgentPlatform.WorkflowRegistry.Application.Interfaces.TriggerAuditEventTypes.Disabled;

    /// <summary>The trigger-deleted event type.</summary>
    public const string TriggerDeleted = AgentPlatform.WorkflowRegistry.Application.Interfaces.TriggerAuditEventTypes.Deleted;

    /// <summary>A run was started for a queue item.</summary>
    public const string ItemRunStarted = "queues.item.run-started";

    /// <summary>A queue item's run finished successfully.</summary>
    public const string ItemSucceeded = "queues.item.succeeded";

    /// <summary>A queue item's run failed or was cancelled.</summary>
    public const string ItemFailed = "queues.item.failed";

    /// <summary>A queue claim was given back without a retry.</summary>
    public const string ItemDeferred = "queues.item.deferred";

    /// <summary>The stale-claim sweep recovered a queue item.</summary>
    public const string ItemRecovered = "queues.item.recovered";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        TriggerEvent(TriggerCreated),
        TriggerEvent(TriggerUpdated),
        TriggerEvent(TriggerEnabled),
        TriggerEvent(TriggerDisabled),
        TriggerEvent(TriggerDeleted),
        ItemEvent(ItemRunStarted),
        ItemEvent(ItemSucceeded),
        ItemEvent(ItemFailed),
        ItemEvent(ItemDeferred),
        ItemEvent(ItemRecovered),
        AuditEventTypeDefinition.Of(
            ArtifactGrantCreated,
            IntakeCategory,
            AuditAttributeSpec.Identifier("messageId", loggable: true),
            AuditAttributeSpec.Identifier("itemId", loggable: true),
            AuditAttributeSpec.Identifier("runId", loggable: true),
            AuditAttributeSpec.Identifier("triggerId", loggable: true)),
    };

    private static AuditEventTypeDefinition TriggerEvent(string name) => AuditEventTypeDefinition.Of(
        name,
        TriggersCategory,
        AuditAttributeSpec.Identifier("triggerId", loggable: true),
        AuditAttributeSpec.Text("triggerType", 30, loggable: true),
        AuditAttributeSpec.Identifier("queueId", loggable: true),
        AuditAttributeSpec.Integer("maxConcurrency", loggable: true));

    private static AuditEventTypeDefinition ItemEvent(string name) => AuditEventTypeDefinition.Of(
        name,
        QueuesCategory,
        AuditAttributeSpec.Identifier("itemId", loggable: true),
        AuditAttributeSpec.Identifier("queueId", loggable: true),
        AuditAttributeSpec.Identifier("triggerId", loggable: true),
        AuditAttributeSpec.Integer("attempt", loggable: true),
        AuditAttributeSpec.Flag("willRetry", loggable: true),
        AuditAttributeSpec.Text("newStatus", 20, loggable: true),
        // The coalescing writer adds this to the summary row of a deferral that repeated inside one window.
        AuditAttributeSpec.Integer("suppressedCount", loggable: true));
}

/// <summary>Writes trigger administration events through the shared audit writer.</summary>
public sealed class TriggerAuditAdapter : ITriggerAudit
{
    private readonly IAuditWriter _writer;
    private readonly IAuditCallerContextAccessor _context;
    private readonly ILogger<TriggerAuditAdapter> _logger;
    private readonly IAuditPersonaResolver? _personas;

    /// <summary>Creates the adapter.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="context">The ambient caller context (the HTTP request's).</param>
    /// <param name="logger">Logs a failed best-effort write (event type and exception type only).</param>
    /// <param name="personas">Resolves the persona names the user holds at the time (the pipeline does this for its own rows; the route writes this one itself).</param>
    public TriggerAuditAdapter(IAuditWriter writer, IAuditCallerContextAccessor context, ILogger<TriggerAuditAdapter> logger, IAuditPersonaResolver? personas = null)
    {
        _personas = personas;
        _writer = writer;
        _context = context;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Map the change to its event type; build the event with typed tenant, project and workflow, the reason code for a refusal, and only the non-null ids and settings as attributes.
    /// 2. Append with the ambient caller context. A granted write is required: let a failure propagate. A refusal's write is best effort: log the exception type and return.
    /// </remarks>
    public async Task RecordAsync(TriggerAuditRecord record, CancellationToken cancellationToken = default)
    {
        var attributes = new Dictionary<string, object?>();
        if (record.TriggerId is { } triggerId)
        {
            attributes["triggerId"] = triggerId;
        }

        if (!string.IsNullOrWhiteSpace(record.TriggerType))
        {
            attributes["triggerType"] = record.TriggerType;
        }

        if (record.QueueId is { } queueId)
        {
            attributes["queueId"] = queueId;
        }

        if (record.MaxConcurrency is { } limit)
        {
            attributes["maxConcurrency"] = limit;
        }

        var eventType = record.Change switch
        {
            TriggerChange.Created => QueueConsumerAuditEventTypes.TriggerCreated,
            TriggerChange.Updated => QueueConsumerAuditEventTypes.TriggerUpdated,
            TriggerChange.Enabled => QueueConsumerAuditEventTypes.TriggerEnabled,
            TriggerChange.Disabled => QueueConsumerAuditEventTypes.TriggerDisabled,
            _ => QueueConsumerAuditEventTypes.TriggerDeleted,
        };

        var auditEvent = new AuditEvent
        {
            Category = QueueConsumerAuditEventTypes.TriggersCategory,
            EventType = eventType,
            Outcome = record.Granted ? AuditOutcome.Granted : AuditOutcome.Denied,
            ReasonCode = record.ReasonCode,
            TenantId = record.TenantId,
            ProjectId = record.ProjectId,
            WorkflowId = record.WorkflowId,
            Caller = await TriggerAuditCaller.WithPersonaAsync(_context.Current, _personas, cancellationToken).ConfigureAwait(false),
            Attributes = attributes,
        };

        try
        {
            await _writer.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!record.Granted && ex is not OperationCanceledException)
        {
            _logger.LogError("The trigger audit event {EventType} could not be written ({FailureType}); the refusal stands.", eventType, ex.GetType().Name);
        }
    }
}

/// <summary>Helpers of <see cref="TriggerAuditAdapter"/>.</summary>
internal static class TriggerAuditCaller
{
    /// <summary>Adds the persona names a user held at the time, as the request pipeline does for the rows it writes; a failure leaves the column empty.</summary>
    /// <param name="caller">The ambient caller context.</param>
    /// <param name="personas">The resolver, when the host has one.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    /// <returns>The caller context, with the persona names when they could be resolved.</returns>
    public static async Task<AuditCallerContext> WithPersonaAsync(AuditCallerContext caller, IAuditPersonaResolver? personas, CancellationToken cancellationToken)
    {
        if (personas is null || caller.PrincipalType != AuditPrincipalType.User || caller.PersonaAtTime is not null || caller.UserId is not { } userId || caller.TenantId is not { } tenantId)
        {
            return caller;
        }

        try
        {
            return caller with { PersonaAtTime = await personas.ResolveAsync(tenantId, userId, cancellationToken).ConfigureAwait(false) };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return caller;
        }
    }
}

/// <summary>Writes the queue consumer's item events through the shared audit writer, as the queue-consumer service principal.</summary>
public sealed class QueueConsumerAuditAdapter : IQueueConsumerAudit
{
    private readonly IAuditWriter _writer;
    private readonly IAuditCoalescingWriter _coalescing;
    private readonly AuditCallerContextBuilder _builder;
    private readonly ILogger<QueueConsumerAuditAdapter> _logger;

    /// <summary>Creates the adapter.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="coalescing">The coalescing writer used for repeated deferrals.</param>
    /// <param name="builder">Builds the explicit service caller context (never an HTTP one: this runs in a background service).</param>
    /// <param name="logger">Logs a failed write (event type and exception type only).</param>
    public QueueConsumerAuditAdapter(IAuditWriter writer, IAuditCoalescingWriter coalescing, AuditCallerContextBuilder builder, ILogger<QueueConsumerAuditAdapter> logger)
    {
        _writer = writer;
        _coalescing = coalescing;
        _builder = builder;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Map the event to its type and outcome (Granted for a start or a success, Error for a failed item, Denied for a deferral, Granted for a recovery).
    /// 2. Build the event with the queue-consumer service caller (client id and account id, the item's tenant) and typed tenant, project, workflow and run; only non-null ids and counts as attributes.
    /// 3. Append (a deferral through the coalescing writer, keyed by trigger and reason). Any failure is logged with the exception type only and swallowed.
    /// </remarks>
    public async Task RecordAsync(QueueItemAuditRecord record, CancellationToken cancellationToken)
    {
        var (eventType, outcome) = record.Event switch
        {
            QueueItemEvent.RunStarted => (QueueConsumerAuditEventTypes.ItemRunStarted, AuditOutcome.Granted),
            QueueItemEvent.Succeeded => (QueueConsumerAuditEventTypes.ItemSucceeded, AuditOutcome.Granted),
            QueueItemEvent.Failed => (QueueConsumerAuditEventTypes.ItemFailed, AuditOutcome.Error),
            QueueItemEvent.Deferred => (QueueConsumerAuditEventTypes.ItemDeferred, AuditOutcome.Denied),
            _ => (QueueConsumerAuditEventTypes.ItemRecovered, AuditOutcome.Granted),
        };

        var attributes = new Dictionary<string, object?> { ["queueId"] = record.QueueId };
        if (record.ItemId is { } itemId)
        {
            attributes["itemId"] = itemId;
        }

        if (record.TriggerId is { } triggerId)
        {
            attributes["triggerId"] = triggerId;
        }

        if (record.Attempt is { } attempt)
        {
            attributes["attempt"] = attempt;
        }

        if (record.WillRetry is { } willRetry)
        {
            attributes["willRetry"] = willRetry;
        }

        if (!string.IsNullOrWhiteSpace(record.NewStatus))
        {
            attributes["newStatus"] = record.NewStatus;
        }

        var caller = _builder.ForService(QueueConsumerAccount.ClientId, record.TenantId) with { ServiceAccountId = QueueConsumerAccount.Id };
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
            Caller = caller,
            Attributes = attributes,
        };

        try
        {
            if (record.Event == QueueItemEvent.Deferred)
            {
                await _coalescing.AppendCoalescedAsync(auditEvent, $"queue-deferred:{record.TriggerId}:{record.ReasonCode}", cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await _writer.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The queue item audit event {EventType} could not be written ({FailureType}); the item and link rows remain the record.", eventType, ex.GetType().Name);
        }
    }
}

/// <summary>Finalises runs through the Gateway's engine observer and its guarded final-status writer.</summary>
public sealed class EngineRunRecoveryAdapter : IRunEngineRecovery
{
    private readonly IEngineRunObserver _observer;
    private readonly IRunStatusRepairWriter _writer;
    private readonly ILogger<EngineRunRecoveryAdapter> _logger;

    /// <summary>Creates the adapter.</summary>
    /// <param name="observer">Reads what the orchestration engine says about a run.</param>
    /// <param name="writer">Writes a FINAL status through the same guarded write the Runner uses (never touches a final row, never writes a non-final status).</param>
    /// <param name="logger">Logs what was recorded (run id and status only).</param>
    public EngineRunRecoveryAdapter(IEngineRunObserver observer, IRunStatusRepairWriter writer, ILogger<EngineRunRecoveryAdapter> logger)
    {
        _observer = observer;
        _writer = writer;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Ask the engine. No instance: NoEngineInstance. A status that is not final (running, paused on an approval, retrying): StillActive, nothing written.
    /// 2. A final status: record it through the guarded writer (a row that is already final is untouched) and report Finalized.
    /// </remarks>
    public async Task<EngineRecoveryOutcome> TryFinalizeAsync(Guid runId, Guid tenantId, string storedStatus, CancellationToken cancellationToken)
    {
        var observation = await _observer.ObserveAsync(new GatewayIds.RunId(runId), cancellationToken).ConfigureAwait(false);
        if (observation is null)
        {
            return EngineRecoveryOutcome.NoEngineInstance;
        }

        if (!GatewayEntities.WorkflowRun.IsTerminalStatus(observation.Status))
        {
            return EngineRecoveryOutcome.StillActive;
        }

        var stored = Enum.TryParse<GatewayEnums.RunStatus>(storedStatus, ignoreCase: false, out var parsed) ? parsed : GatewayEnums.RunStatus.Running;
        var changed = await _writer.ApplyFinalAsync(new StuckRun(new GatewayIds.RunId(runId), new GatewayIds.TenantId(tenantId), stored), observation, cancellationToken).ConfigureAwait(false);
        _logger.LogWarning("Run {RunId} had ended in the engine as {Status} without a recorded status; recorded it (row changed: {Changed}).", runId, observation.Status, changed);
        return EngineRecoveryOutcome.Finalized;
    }
}
