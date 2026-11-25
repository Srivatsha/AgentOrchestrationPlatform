// File: InProcessWorkflowRunTrigger.cs
// The IWorkflowRunTrigger (Workflow Registry port) implemented IN PROCESS over the one shared start-run seam (ITriggeredRunStarter). It replaced the old
// HTTP adapter (HttpWorkflowRunTrigger) AND its self-signed bearer token (ServiceTokenIssuer), so the trigger scheduler no longer mints any token and no shared
// signing key is needed by the Registry. Both trigger paths use it: the lease-guarded scheduler loop (cron) and the anonymous shared-secret webhook route
// (POST /api/v1/triggers/{id}/webhook), because both reach ITriggerScheduler, which calls this.
//
// build-queue-consumer: the body that used to live here (permission check, trigger confinement, tenant scope, idempotency reservation and the call to
// IWorkflowRunService.StartRunAsync) moved to TriggeredRunStarter, so cron, webhook and queue-item starts share EXACTLY one start path. What stays here is what is
// specific to a cron or webhook fire: finding the trigger's tenant from its workflow, naming the trigger-scheduler account as the actor, an empty JSON object as
// the input, and the telemetry for the fire.
//
// WHO IS ACTING: the registered service account "trigger-scheduler" (migration 0040), for the ONE tenant that owns the trigger's workflow (derived server-side
// from the workflow, never supplied by a caller).
//
// Attribution: the run row records TriggerId = the trigger and no StartedByUserId (a service has no user). Every start, and every refusal, is logged naming
// the acting account, the tenant, workflow and trigger (OWASP A09).

namespace AgentPlatform.PlatformApi.InProcess;

using System.Diagnostics;

using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

/// <summary>Starts a trigger-fired run (cron or webhook) through the shared start-run seam, as the trigger-scheduler service account.</summary>
public sealed class InProcessWorkflowRunTrigger : IWorkflowRunTrigger
{
    /// <summary>The seeded service account id of the trigger scheduler (migration 0040).</summary>
    public static readonly Guid TriggerSchedulerAccountId = new("3F0A7C10-0000-4000-8000-000000000002");

    /// <summary>The seeded client id (account name) of the trigger scheduler.</summary>
    public const string TriggerSchedulerClientId = "trigger-scheduler";

    /// <summary>The one service permission this path needs.</summary>
    public const string StartForTriggerPermission = TriggeredRunStarter.StartForTriggerPermission;

    private readonly IWorkflowTenantLookup _tenants;
    private readonly ITriggeredRunStarter _starter;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<InProcessWorkflowRunTrigger> _logger;

    /// <summary>Creates the adapter.</summary>
    /// <param name="tenants">Resolves the tenant that owns the trigger's workflow.</param>
    /// <param name="starter">The one shared start-run seam.</param>
    /// <param name="scopes">Creates the fresh scope that resolves the audit writer (build-platform-audit workflows.trigger.fired).</param>
    /// <param name="logger">Operational log (A09).</param>
    public InProcessWorkflowRunTrigger(IWorkflowTenantLookup tenants, ITriggeredRunStarter starter, IServiceScopeFactory scopes, ILogger<InProcessWorkflowRunTrigger> logger)
    {
        _tenants = tenants;
        _starter = starter;
        _scopes = scopes;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Open the "trigger.fire" activity (a root when the scheduler's background loop calls this, a child of the request span when the webhook route does),
    ///    and a NEW root "run.start" trace linked to it, so a trigger that fires every minute does not glue all its runs into one endless trace.
    /// 2. Start the run through the shared seam; mark both activities as errors and rethrow when the start fails.
    /// </remarks>
    public async Task StartRunAsync(WorkflowId workflowId, EnvironmentName environment, TriggerId triggerId, string fireKey, CancellationToken cancellationToken = default)
    {
        using var fire = PlatformTelemetry.Source.StartActivity(TelemetryNames.TriggerFireActivity, ActivityKind.Internal);
        fire?.SetTag(TelemetryAttributeNames.PlatformTriggerId, triggerId.Value.ToString());
        var links = fire is null ? null : new[] { new ActivityLink(fire.Context) };
        using var runStart = TraceContextCarrier.StartRoot(PlatformTelemetry.Source, TelemetryNames.RunStartActivity, ActivityKind.Producer, links);
        runStart?.SetTag(TelemetryAttributeNames.PlatformTriggerId, triggerId.Value.ToString());
        try
        {
            await StartRunCoreAsync(workflowId, triggerId, fireKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            fire?.SetStatus(ActivityStatusCode.Error, "trigger fire failed");
            runStart?.SetStatus(ActivityStatusCode.Error, "run start failed");
            throw;
        }
    }

    /// <summary>Starts the run for a trigger fire through the one shared start path.</summary>
    /// <param name="workflowId">The workflow the trigger belongs to.</param>
    /// <param name="triggerId">The firing trigger.</param>
    /// <param name="fireKey">The occurrence key used for idempotency.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    /// <remarks>
    /// Steps:
    /// 1. Resolve the owning tenant from the workflow; a missing workflow throws.
    /// 2. Hand the start to ITriggeredRunStarter as the trigger-scheduler account with an empty JSON object as input; permission, trigger confinement,
    ///    idempotency, quota and the promoted-version rule are all applied there, the same as for a queue-started run.
    /// </remarks>
    private async Task StartRunCoreAsync(WorkflowId workflowId, TriggerId triggerId, string fireKey, CancellationToken cancellationToken)
    {
        var tenantGuid = await _tenants.GetTenantIdAsync(workflowId.Value, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Workflow {workflowId.Value} no longer exists; trigger {triggerId.Value} cannot start a run.");

        TriggeredRunStartResult result;
        try
        {
            result = await _starter.StartAsync(
                new TriggeredRunStart(
                    tenantGuid,
                    workflowId.Value,
                    triggerId.Value,
                    "{}",
                    fireKey,
                    new TriggeredRunActor(TriggerSchedulerAccountId, TriggerSchedulerClientId)),
                cancellationToken).ConfigureAwait(false);
        }
        catch (TriggeredRunDeniedException denied)
        {
            await AuditFireAsync(tenantGuid, workflowId.Value, triggerId.Value, null, denied.ReasonCode, cancellationToken).ConfigureAwait(false);
            throw;
        }

        if (!result.AlreadyStarted)
        {
            await AuditFireAsync(tenantGuid, workflowId.Value, triggerId.Value, result.RunId, null, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Writes workflows.trigger.fired as the trigger-scheduler service principal (build-platform-audit), best effort.</summary>
    /// <param name="tenantId">The owning tenant.</param>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="triggerId">The trigger.</param>
    /// <param name="runId">The started run, or null for a refusal.</param>
    /// <param name="reasonCode">Null when started; the fixed refusal code otherwise.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <remarks>Steps: resolve the audit writer and context builder from a fresh scope (absent in hosts without the audit component: nothing is written);
    /// append Granted with the run id, or Denied with the reason; a failure is logged by exception type and never changes the start.</remarks>
    private async Task AuditFireAsync(Guid tenantId, Guid workflowId, Guid triggerId, Guid? runId, string? reasonCode, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var writer = scope.ServiceProvider.GetService<AgentPlatform.Audit.Application.IAuditWriter>();
            var contexts = scope.ServiceProvider.GetService<AgentPlatform.Audit.Application.AuditCallerContextBuilder>();
            if (writer is null || contexts is null)
            {
                return;
            }

            await writer.AppendAsync(
                new AgentPlatform.Audit.Domain.AuditEvent
                {
                    Category = PlatformHostAuditEventTypes.WorkflowsCategory,
                    EventType = PlatformHostAuditEventTypes.TriggerFired,
                    Outcome = runId is null ? AgentPlatform.Audit.Domain.AuditOutcome.Denied : AgentPlatform.Audit.Domain.AuditOutcome.Granted,
                    ReasonCode = reasonCode,
                    TenantId = tenantId,
                    WorkflowId = workflowId,
                    RunId = runId,
                    Caller = contexts.ForService(TriggerSchedulerClientId, tenantId) with { ServiceAccountId = TriggerSchedulerAccountId },
                    Attributes = new Dictionary<string, object?> { ["triggerId"] = triggerId },
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The trigger fire of {TriggerId} could not be audited ({FailureType}).", triggerId, ex.GetType().Name);
        }
    }
}
