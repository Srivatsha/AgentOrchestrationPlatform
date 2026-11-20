// File: TriggeredRunStarter.cs
// The ITriggeredRunStarter implemented IN PROCESS over the Gateway's run-start Application service: the single path every trigger-started run takes
// (cron and webhook through InProcessWorkflowRunTrigger, queue items through the queue worker). See ITriggeredRunStarter for the contract.
//
// WHO IS ACTING: a registered service account (trigger-scheduler for cron and webhook, queue-consumer for queue items), as a CallerPrincipal.ForService
// for the ONE tenant the caller derived from the trigger's workflow. Authorization is the real, database-backed check: IPrincipalPermissionChecker must
// answer yes for svc.runs.start-for-trigger on an ACTIVE account, so revoking the permission (or deactivating the account) stops triggered starts at the
// next attempt. "Only the trigger's own workflow" is enforced by confirming the trigger exists, is enabled, is not deleted and belongs to THIS workflow in
// THIS tenant (ITriggerCallerVerifier) before anything starts.
//
// Tenant scope: the start runs in a FRESH DI scope created INSIDE the tenant scope. The tenant-filtered DbContexts fix their model on first use, so a
// context created before the ambient tenant was set would apply the wrong filter; a scope created after the tenant is set is correct by construction.
//
// Idempotency: the occurrence's key is reserved in the Gateway idempotency store before the start. A retry whose first attempt DID start a run (and only
// the bookkeeping afterwards was lost) finds the completed reservation and starts nothing; a start that failed releases the reservation.
//
// No audit row is written here: the callers audit what they own (the queue worker audits item events). Run-start audit across all routes belongs to the
// platform audit chunk.

namespace AgentPlatform.PlatformApi.InProcess;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;

using GatewayIds = AgentPlatform.WebApiGateway.Domain.ValueObjects;
using MultiTenancyIds = AgentPlatform.MultiTenancy.Domain.ValueObjects;

/// <summary>A triggered start refused by the permission or trigger-confinement check, carrying the fixed audit reason code.</summary>
public sealed class TriggeredRunDeniedException : UnauthorizedAccessException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="reasonCode">The fixed reason code written to the audit row.</param>
    /// <param name="message">The message (never audited).</param>
    public TriggeredRunDeniedException(string reasonCode, string message) : base(message) => ReasonCode = reasonCode;

    /// <summary>The fixed reason code.</summary>
    public string ReasonCode { get; }
}

/// <summary>Starts a trigger-fired run by calling the Gateway run-start service directly, as a registered service account.</summary>
public sealed class TriggeredRunStarter : ITriggeredRunStarter
{
    /// <summary>The one service permission a triggered start needs.</summary>
    public const string StartForTriggerPermission = "svc.runs.start-for-trigger";

    private const string IdempotencyEndpoint = "IN-PROCESS trigger run start";

    private readonly IPrincipalPermissionChecker _permissions;
    private readonly ITriggerCallerVerifier _triggers;
    private readonly IServiceScopeFactory _scopes;
    private readonly ITenantScopeRunner _tenantScope;
    private readonly ILogger<TriggeredRunStarter> _logger;

    /// <summary>Creates the starter.</summary>
    /// <param name="permissions">The principal-aware permission checker (the database service permission set).</param>
    /// <param name="triggers">Confirms the trigger is enabled and belongs to this workflow in this tenant.</param>
    /// <param name="scopes">Creates the fresh scope (inside the tenant scope) that resolves the Gateway run-start service and the idempotency store.</param>
    /// <param name="tenantScope">Makes the given tenant the ambient tenant for the start.</param>
    /// <param name="logger">Audit log (A09).</param>
    public TriggeredRunStarter(
        IPrincipalPermissionChecker permissions,
        ITriggerCallerVerifier triggers,
        IServiceScopeFactory scopes,
        ITenantScopeRunner tenantScope,
        ILogger<TriggeredRunStarter> logger)
    {
        _permissions = permissions;
        _triggers = triggers;
        _scopes = scopes;
        _tenantScope = tenantScope;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Build the service principal for (tenant, actor) and ask the permission checker for svc.runs.start-for-trigger; not granted throws and logs the denial.
    /// 2. Confirm the trigger is enabled, belongs to this workflow in this tenant AND is of a type this account may start (queue-consumer: Queue only; trigger-scheduler: Cron and
    ///    Webhook only; any other account: none); otherwise throw (a trigger cannot start another workflow or another tenant's workflow, and one account cannot act for another's triggers).
    /// 3. Inside the tenant scope and a fresh DI scope: reserve the occurrence's idempotency key. Already completed returns the earlier run id with AlreadyStarted;
    ///    in flight throws TriggeredRunInFlightException so the caller releases the occurrence for retry.
    /// 4. Call IWorkflowRunService.StartRunAsync with TriggerId set, no user, the optional pre-assigned run id and the optional pre-dispatch contributor; complete the reservation with the run id,
    ///    or release it and rethrow when the start failed (quota and promotion refusals included).
    /// </remarks>
    public async Task<TriggeredRunStartResult> StartAsync(TriggeredRunStart start, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(start);
        var principal = CallerPrincipal.ForService(start.TenantId, start.Actor.ServiceAccountId, start.Actor.ClientId);

        if (!await _permissions.HasPermissionAsync(principal, StartForTriggerPermission).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "Service {Client} denied {Permission}: trigger {TriggerId} could not start workflow {WorkflowId} for tenant {TenantId}.",
                start.Actor.ClientId, StartForTriggerPermission, start.TriggerId, start.WorkflowId, start.TenantId);
            throw new TriggeredRunDeniedException("PermissionMissing", $"The {start.Actor.ClientId} service account does not hold {StartForTriggerPermission}.");
        }

        if (!await _triggers.IsEnabledTriggerAsync(start.TenantId, start.TriggerId, start.WorkflowId, cancellationToken, TriggerTypesFor(start.Actor)).ConfigureAwait(false))
        {
            _logger.LogWarning(
                "Service {Client} refused: trigger {TriggerId} is not an enabled trigger of workflow {WorkflowId} in tenant {TenantId}.",
                start.Actor.ClientId, start.TriggerId, start.WorkflowId, start.TenantId);
            throw new TriggeredRunDeniedException("TRIGGER_NOT_ENABLED", $"Trigger {start.TriggerId} is not an enabled trigger of workflow {start.WorkflowId} in its tenant.");
        }

        var gatewayTenant = new GatewayIds.TenantId(start.TenantId);
        var key = IdempotencyKeyFor(start.TriggerId, start.IdempotencyKey);
        var bodyHash = SHA256.HashData(Encoding.UTF8.GetBytes($"{start.WorkflowId:N}|{start.InputPayloadJson}"));

        var result = await _tenantScope.RunAsync(new MultiTenancyIds.TenantId(start.TenantId), async () =>
        {
            using var scope = _scopes.CreateScope();
            var runs = scope.ServiceProvider.GetRequiredService<IWorkflowRunService>();
            var idempotency = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            var reservation = await idempotency.TryReserveAsync(gatewayTenant, IdempotencyEndpoint, key, bodyHash, cancellationToken).ConfigureAwait(false);
            if (!reservation.Reserved)
            {
                if (reservation.Existing!.ResponseStatusCode == IIdempotencyStore.InFlightStatusCode)
                {
                    throw new TriggeredRunInFlightException($"Trigger {start.TriggerId} occurrence {start.IdempotencyKey} is already being started by a concurrent attempt.");
                }

                _logger.LogInformation(
                    "Service {Client}: occurrence {FireKey} of trigger {TriggerId} already started a run; nothing more to start.",
                    start.Actor.ClientId, start.IdempotencyKey, start.TriggerId);
                return new TriggeredRunStartResult(ParseRunId(reservation.Existing.ResponseBodyJson) ?? start.ReservedRunId ?? Guid.Empty, true);
            }

            try
            {
                var started = await runs.StartRunAsync(
                    new StartRunRequest(new GatewayIds.WorkflowId(start.WorkflowId), start.InputPayloadJson, StartedByUserId: null, TriggerId: start.TriggerId, PresetRunId: start.ReservedRunId, PreDispatch: start.PreDispatch),
                    gatewayTenant).ConfigureAwait(false);
                await idempotency.CompleteAsync(gatewayTenant, IdempotencyEndpoint, key, 202, $"{{\"runId\":\"{started}\"}}", cancellationToken).ConfigureAwait(false);
                return new TriggeredRunStartResult(started.Value, false);
            }
            catch
            {
                await idempotency.ReleaseAsync(gatewayTenant, IdempotencyEndpoint, key, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }).ConfigureAwait(false);

        if (!result.AlreadyStarted)
        {
            _logger.LogInformation(
                "Service {Client} started run {RunId} of workflow {WorkflowId} for tenant {TenantId} on trigger {TriggerId}.",
                start.Actor.ClientId, result.RunId, start.WorkflowId, start.TenantId, start.TriggerId);
        }

        return result;
    }

    /// <summary>The trigger types an acting service account may start, decided by its account id (never its self-reported client id). An unknown account gets none (fail closed).</summary>
    /// <param name="actor">The acting service account.</param>
    /// <returns>The allowed trigger type names.</returns>
    public static IReadOnlyCollection<string> TriggerTypesFor(TriggeredRunActor actor)
    {
        if (actor.ServiceAccountId == AgentPlatform.QueueConsumer.Application.QueueConsumerAccount.Id)
        {
            return new[] { "Queue" };
        }

        return actor.ServiceAccountId == InProcessWorkflowRunTrigger.TriggerSchedulerAccountId ? new[] { "Cron", "Webhook" } : Array.Empty<string>();
    }

    /// <summary>Derives the stored idempotency key for one occurrence. Hashed because an occurrence key can be long and the store limits keys to 200 characters.</summary>
    /// <param name="triggerId">The trigger that fired.</param>
    /// <param name="occurrenceKey">The occurrence.</param>
    /// <returns>The same key every time for the same occurrence.</returns>
    public static string IdempotencyKeyFor(Guid triggerId, string occurrenceKey) =>
        $"trigger-{triggerId:N}-{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(occurrenceKey)))}";

    /// <summary>Reads the run id back from a completed reservation's recorded response, {"runId":"..."}.</summary>
    /// <param name="responseBodyJson">The recorded response body.</param>
    /// <returns>The run id, or null when the body is missing or malformed.</returns>
    private static Guid? ParseRunId(string? responseBodyJson)
    {
        if (string.IsNullOrWhiteSpace(responseBodyJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(responseBodyJson);
            return doc.RootElement.TryGetProperty("runId", out var id) && Guid.TryParse(id.GetString(), out var parsed) ? parsed : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
