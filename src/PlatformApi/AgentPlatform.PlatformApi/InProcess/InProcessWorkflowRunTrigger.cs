// File: InProcessWorkflowRunTrigger.cs
// The IWorkflowRunTrigger (Workflow Registry port) implemented IN PROCESS over the Gateway's run-start Application service.
// It replaces the old HTTP adapter (HttpWorkflowRunTrigger) AND its self-signed bearer token (ServiceTokenIssuer), so the
// trigger scheduler no longer mints any token and no shared signing key is needed by the Registry. Both trigger paths use
// it: the lease-guarded scheduler loop (cron) and the anonymous shared-secret webhook route (POST /api/v1/triggers/{id}/webhook),
// because both reach ITriggerScheduler, which calls this.
//
// WHO IS ACTING: the registered service account "trigger-scheduler" (migration 0040), as a CallerPrincipal.ForService for
// the ONE tenant that owns the trigger's workflow (derived server-side from the workflow, never supplied by a caller).
// Authorization is the real, database-backed check: IPrincipalPermissionChecker must answer yes for svc.runs.start-for-trigger
// on an ACTIVE account, so revoking that permission (or deactivating the account) in the database stops trigger runs at
// the next cycle. "Only the trigger's own workflow" is enforced by confirming the trigger exists, is enabled and belongs to
// THIS workflow in THIS tenant (ITriggerCallerVerifier) before anything starts.
//
// Attribution: the run row records TriggerId = the trigger and no StartedByUserId (a service has no user). Every start, and
// every refusal, is logged naming the trigger-scheduler account, the tenant, workflow and trigger (OWASP A09).
//
// Tenant scope: the start runs in a FRESH DI scope created INSIDE the tenant scope. The Registry's tenant-filtered DbContext fixes
// its model on first use, so any context created before the ambient tenant was set (the scheduler's own scope has already read
// trigger rows with no tenant) would apply the wrong filter; a scope created after the tenant is set is correct by construction.
//
// Idempotency: the HTTP path de-duplicated retries with an Idempotency-Key. The same guarantee is kept in process by
// reserving the same kind of key in the same store: a retry of an occurrence whose first attempt DID start a run (and only
// the bookkeeping afterwards was lost) finds the completed reservation and starts nothing; a failed start releases it.

namespace AgentPlatform.PlatformApi.InProcess;

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

using GatewayIds = AgentPlatform.WebApiGateway.Domain.ValueObjects;
using MultiTenancyIds = AgentPlatform.MultiTenancy.Domain.ValueObjects;

/// <summary>Starts a trigger-fired run by calling the Gateway run-start service directly, as the trigger-scheduler service account.</summary>
public sealed class InProcessWorkflowRunTrigger : IWorkflowRunTrigger
{
    /// <summary>The seeded service account id of the trigger scheduler (migration 0040).</summary>
    public static readonly Guid TriggerSchedulerAccountId = new("3F0A7C10-0000-4000-8000-000000000002");

    /// <summary>The seeded client id (account name) of the trigger scheduler.</summary>
    public const string TriggerSchedulerClientId = "trigger-scheduler";

    /// <summary>The one service permission this path needs.</summary>
    public const string StartForTriggerPermission = "svc.runs.start-for-trigger";

    private const string IdempotencyEndpoint = "IN-PROCESS trigger run start";

    private readonly IWorkflowTenantLookup _tenants;
    private readonly IPrincipalPermissionChecker _permissions;
    private readonly ITriggerCallerVerifier _triggers;
    private readonly IServiceScopeFactory _scopes;
    private readonly ITenantScopeRunner _tenantScope;
    private readonly ILogger<InProcessWorkflowRunTrigger> _logger;

    /// <summary>Creates the starter.</summary>
    /// <param name="tenants">Resolves the tenant that owns the trigger's workflow.</param>
    /// <param name="permissions">The principal-aware permission checker (the database service permission set).</param>
    /// <param name="triggers">Confirms the trigger is enabled and belongs to this workflow in this tenant.</param>
    /// <param name="scopes">Creates the fresh scope (inside the tenant scope) that resolves the Gateway run-start service and the idempotency store.</param>
    /// <param name="tenantScope">Makes the derived tenant the ambient tenant for the start.</param>
    /// <param name="logger">Audit log (A09).</param>
    public InProcessWorkflowRunTrigger(
        IWorkflowTenantLookup tenants,
        IPrincipalPermissionChecker permissions,
        ITriggerCallerVerifier triggers,
        IServiceScopeFactory scopes,
        ITenantScopeRunner tenantScope,
        ILogger<InProcessWorkflowRunTrigger> logger)
    {
        _tenants = tenants;
        _permissions = permissions;
        _triggers = triggers;
        _scopes = scopes;
        _tenantScope = tenantScope;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the owning tenant from the workflow; a missing workflow throws.
    /// 2. Build the service principal for (tenant, trigger-scheduler) and ask the permission checker for
    ///    svc.runs.start-for-trigger; not granted throws and logs the denial.
    /// 3. Confirm the trigger is enabled and belongs to this workflow in this tenant; otherwise throw (a trigger cannot
    ///    start another workflow or another tenant's workflow).
    /// 4. Inside the tenant scope and a fresh DI scope: reserve the occurrence's idempotency key. Already completed means a run already started
    ///    for this occurrence (return); in flight means a concurrent attempt (throw so the ledger releases it for retry).
    /// 5. Call IWorkflowRunService.StartRunAsync with TriggerId set and no user; complete the reservation with the run id,
    ///    or release it and rethrow when the start failed.
    /// </remarks>
    public async Task StartRunAsync(WorkflowId workflowId, EnvironmentName environment, TriggerId triggerId, string fireKey, CancellationToken cancellationToken = default)
    {
        // Telemetry (build-opentelemetry), steps:
        // 1. "trigger.fire" is the trigger fire's own activity: a root when the scheduler's background loop calls this
        //    (no ambient activity), a child of the request span when the webhook route calls it.
        // 2. The run itself gets a NEW root trace ("run.start") carrying an ActivityLink to the fire, so a trigger
        //    that fires every minute does not glue all its runs into one endless trace; the link keeps them navigable.
        // 3. The dispatcher captures this run.start span's context into the orchestration input.
        using var fire = PlatformTelemetry.Source.StartActivity(TelemetryNames.TriggerFireActivity, ActivityKind.Internal);
        fire?.SetTag(TelemetryAttributeNames.PlatformTriggerId, triggerId.Value.ToString());
        var links = fire is null ? null : new[] { new ActivityLink(fire.Context) };
        using var runStart = TraceContextCarrier.StartRoot(PlatformTelemetry.Source, TelemetryNames.RunStartActivity, ActivityKind.Producer, links);
        runStart?.SetTag(TelemetryAttributeNames.PlatformTriggerId, triggerId.Value.ToString());
        try
        {
            await StartRunCoreAsync(workflowId, environment, triggerId, fireKey, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            fire?.SetStatus(ActivityStatusCode.Error, "trigger fire failed");
            runStart?.SetStatus(ActivityStatusCode.Error, "run start failed");
            throw;
        }
    }

    /// <summary>Starts the run for a trigger fire (the original body of StartRunAsync, unchanged).</summary>
    /// <param name="workflowId">The workflow the trigger belongs to.</param>
    /// <param name="environment">The environment the run targets.</param>
    /// <param name="triggerId">The firing trigger.</param>
    /// <param name="fireKey">The occurrence key used for idempotency.</param>
    /// <param name="cancellationToken">Cancels the start.</param>
    private async Task StartRunCoreAsync(WorkflowId workflowId, EnvironmentName environment, TriggerId triggerId, string fireKey, CancellationToken cancellationToken)
    {
        var tenantGuid = await _tenants.GetTenantIdAsync(workflowId.Value, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Workflow {workflowId.Value} no longer exists; trigger {triggerId.Value} cannot start a run.");

        var principal = CallerPrincipal.ForService(tenantGuid, TriggerSchedulerAccountId, TriggerSchedulerClientId);

        if (!await _permissions.HasPermissionAsync(principal, StartForTriggerPermission).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "Service {Client} denied {Permission}: trigger {TriggerId} could not start workflow {WorkflowId} for tenant {TenantId}.",
                TriggerSchedulerClientId, StartForTriggerPermission, triggerId.Value, workflowId.Value, tenantGuid);
            await AuditFireAsync(tenantGuid, workflowId.Value, triggerId.Value, null, "PermissionMissing", cancellationToken).ConfigureAwait(false);
            throw new UnauthorizedAccessException($"The {TriggerSchedulerClientId} service account does not hold {StartForTriggerPermission}.");
        }

        if (!await _triggers.IsEnabledTriggerAsync(tenantGuid, triggerId.Value, workflowId.Value, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "Service {Client} refused: trigger {TriggerId} is not an enabled trigger of workflow {WorkflowId} in tenant {TenantId}.",
                TriggerSchedulerClientId, triggerId.Value, workflowId.Value, tenantGuid);
            await AuditFireAsync(tenantGuid, workflowId.Value, triggerId.Value, null, "TRIGGER_NOT_ENABLED", cancellationToken).ConfigureAwait(false);
            throw new UnauthorizedAccessException($"Trigger {triggerId.Value} is not an enabled trigger of workflow {workflowId.Value} in its tenant.");
        }

        var tenantId = new MultiTenancyIds.TenantId(tenantGuid);
        var gatewayTenant = new GatewayIds.TenantId(tenantGuid);
        var key = IdempotencyKeyFor(triggerId, fireKey);
        var bodyHash = SHA256.HashData(Encoding.UTF8.GetBytes($"{workflowId.Value:N}|{{}}"));

        var runId = await _tenantScope.RunAsync<Guid?>(tenantId, async () =>
        {
            using var scope = _scopes.CreateScope();
            var runs = scope.ServiceProvider.GetRequiredService<IWorkflowRunService>();
            var idempotency = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            var reservation = await idempotency.TryReserveAsync(gatewayTenant, IdempotencyEndpoint, key, bodyHash, cancellationToken).ConfigureAwait(false);
            if (!reservation.Reserved)
            {
                if (reservation.Existing!.ResponseStatusCode == IIdempotencyStore.InFlightStatusCode)
                {
                    throw new InvalidOperationException($"Trigger {triggerId.Value} occurrence {fireKey} is already being started by a concurrent attempt.");
                }

                _logger.LogInformation(
                    "Service {Client}: occurrence {FireKey} of trigger {TriggerId} already started a run; nothing more to start.",
                    TriggerSchedulerClientId, fireKey, triggerId.Value);
                return null;
            }

            try
            {
                var started = await runs.StartRunAsync(
                    new StartRunRequest(new GatewayIds.WorkflowId(workflowId.Value), "{}", StartedByUserId: null, TriggerId: triggerId.Value),
                    gatewayTenant).ConfigureAwait(false);
                await idempotency.CompleteAsync(gatewayTenant, IdempotencyEndpoint, key, 202, $"{{\"runId\":\"{started}\"}}", cancellationToken).ConfigureAwait(false);
                return (Guid?)started.Value;
            }
            catch
            {
                await idempotency.ReleaseAsync(gatewayTenant, IdempotencyEndpoint, key, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }).ConfigureAwait(false);

        if (runId is not null)
        {
            _logger.LogInformation(
                "Service {Client} started run {RunId} of workflow {WorkflowId} for tenant {TenantId} on trigger {TriggerId}.",
                TriggerSchedulerClientId, runId, workflowId.Value, tenantGuid, triggerId.Value);
            await AuditFireAsync(tenantGuid, workflowId.Value, triggerId.Value, runId, null, cancellationToken).ConfigureAwait(false);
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

    /// <summary>
    /// Derives the idempotency key for one occurrence. Hashed because a webhook's fire key can come from its caller at any
    /// length, and the store limits keys to 200 characters.
    /// </summary>
    /// <param name="triggerId">The trigger that fired.</param>
    /// <param name="fireKey">The occurrence.</param>
    /// <returns>The same key every time for the same occurrence.</returns>
    public static string IdempotencyKeyFor(TriggerId triggerId, string fireKey) =>
        $"trigger-{triggerId.Value:N}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fireKey)))}";
}
