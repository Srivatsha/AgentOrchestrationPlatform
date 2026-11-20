// File: IntakeHostAdapters.cs
// The Platform API's adapters for email intake (build-email-intake; threat model 5.6; controls EI-C36, EI-C37, EI-C39):
//   * PlatformIntakeCallerContext: the route caller from the validated CALLER PRINCIPAL (ICallerPrincipalAccessor; user principals only, the controller refuses services),
//     project reachability: the project must exist in the tenant (IProjectReader) and the caller pass the one seam IProjectAccessPolicy (member or tenant Admin; QA-H2),
//     persona permissions through IPrincipalPermissionChecker.
//   * IntakeServicePermission: the registered service account email-intake (migration 0059) as CallerPrincipal.ForService for the MESSAGE's tenant; the database-backed
//     IPrincipalPermissionChecker answers per message, so revoking svc.queues.add-for-intake or svc.runs.start-for-intake (or deactivating the account) stops delivery.
//   * InProcessIntakeRunStarter: starts the intake's workflow over the Gateway's run-start service, in a fresh DI scope inside the tenant scope (as InProcessWorkflowRunTrigger);
//     the run row records IntakeMessageId (Q1), the preset run id the delivery audit named, and no StartedByUserId. One message, one run (EI-R03): the run is looked up by
//     message first, the UNIQUE index UX_RunHistory_IntakeMessage refuses a second row, and the idempotency reservation email-<MessageId> is never released once a run
//     row exists (only spared work depends on it). The tenant's run quota becomes a wait (the message stays Stored), not a failure; EnsureCapacityAsync answers it
//     before the dispatcher writes any audit record (EI-R13).
//     EI-R12: a run of the message that exists but was never handed to the engine (the start failed after the run row was inserted and before the claim or the
//     dispatch completed) is claimed and dispatched here (still Queued: claim, then dispatch; Dispatched with no engine instance: dispatch again), so the message is
//     never marked Delivered with a run nobody will dispatch. A dispatch that fails again propagates: the message stays Stored and the next pass retries.

namespace AgentPlatform.PlatformApi.InProcess;

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.PlatformApi.Security.Principals;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;

using GatewayIds = AgentPlatform.WebApiGateway.Domain.ValueObjects;
using MultiTenancyIds = AgentPlatform.MultiTenancy.Domain.ValueObjects;

/// <summary>The route caller of an intake request.</summary>
public sealed class PlatformIntakeCallerContext : IIntakeCallerContext
{
    private readonly ICallerPrincipalAccessor _principal;
    private readonly IProjectAccessPolicy _projects;
    private readonly IProjectReader _projectReader;
    private readonly IPrincipalPermissionChecker _permissions;

    /// <summary>Creates the context.</summary>
    public PlatformIntakeCallerContext(ICallerPrincipalAccessor principal, IProjectAccessPolicy projects, IProjectReader projectReader, IPrincipalPermissionChecker permissions)
    {
        _principal = principal;
        _projects = projects;
        _projectReader = projectReader;
        _permissions = permissions;
    }

    /// <inheritdoc/>
    public Guid TenantId => Principal.TenantId;

    /// <inheritdoc/>
    public Guid UserId => Principal.UserId ?? throw new UnauthorizedAccessException("Intake routes need a user principal.");

    /// <summary>The validated user principal.</summary>
    private CallerPrincipal Principal => _principal.Current is { Kind: PrincipalKind.User } p ? p : throw new UnauthorizedAccessException("Intake routes need a user principal.");

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (QA-H2): the project must exist in the caller's tenant (IProjectReader, ambient tenant filter: a random or another tenant's id is null, so a tenant Admin
    /// no longer gets an empty list for a project that does not exist); then the one membership seam, IProjectAccessPolicy (member or tenant Admin). Every miss is
    /// the same false, so the route answers the same 404.
    /// </remarks>
    public async Task<bool> CanAccessProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        if (projectId == Guid.Empty || await _projectReader.FindAsync(projectId).ConfigureAwait(false) is not { } project || project.TenantId != TenantId)
        {
            return false;
        }

        return await _projects.CanAccessProjectAsync(TenantId, UserId, projectId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken cancellationToken) => _permissions.HasPermissionAsync(Principal, permissionCode);
}

/// <summary>The dispatcher account's database-backed permission check.</summary>
public sealed class IntakeServicePermission : IIntakeServicePermission
{
    /// <summary>The email-intake service account (migration 0059).</summary>
    public static readonly Guid EmailIntakeAccountId = new("3F0A7C10-0000-4000-8000-000000000005");

    /// <summary>The client id of the account.</summary>
    public const string EmailIntakeClientId = "email-intake";

    private readonly IPrincipalPermissionChecker _permissions;

    /// <summary>Creates the check.</summary>
    public IntakeServicePermission(IPrincipalPermissionChecker permissions) => _permissions = permissions;

    /// <inheritdoc/>
    public Task<bool> HasAsync(Guid tenantId, string permissionCode, CancellationToken cancellationToken) =>
        _permissions.HasPermissionAsync(CallerPrincipal.ForService(tenantId, EmailIntakeAccountId, EmailIntakeClientId), permissionCode);
}

/// <summary>Starts intake runs in process, at most one run per message.</summary>
public sealed class InProcessIntakeRunStarter : IIntakeRunStarter
{
    /// <summary>The idempotency endpoint discriminator of intake run starts.</summary>
    public const string IdempotencyEndpoint = "IN-PROCESS intake run start";

    private readonly IServiceScopeFactory _scopes;
    private readonly ITenantScopeRunner _tenantScope;
    private readonly IIntakeDispatchStore _store;
    private readonly ILogger<InProcessIntakeRunStarter> _logger;

    /// <summary>Creates the starter.</summary>
    /// <param name="scopes">A fresh DI scope per start (the Gateway's run-start service is scoped).</param>
    /// <param name="tenantScope">Runs the start inside the message's tenant scope.</param>
    /// <param name="store">Reads the run a message already started (UX_RunHistory_IntakeMessage).</param>
    /// <param name="logger">The logger.</param>
    public InProcessIntakeRunStarter(IServiceScopeFactory scopes, ITenantScopeRunner tenantScope, IIntakeDispatchStore store, ILogger<InProcessIntakeRunStarter> logger)
    {
        _scopes = scopes;
        _tenantScope = tenantScope;
        _store = store;
        _logger = logger;
    }

    /// <summary>The idempotency key of a message.</summary>
    /// <param name="messageId">The message.</param>
    /// <returns>email-&lt;id&gt;.</returns>
    public static string KeyFor(Guid messageId) => "email-" + messageId.ToString("N");

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (EI-R13): in a fresh scope inside the tenant scope, let the Gateway's quota guard reconcile a tenant that looks full (a finished run nobody read holds no
    /// slot), then ask it for capacity; a refusal (RunQuotaExceededException) is a wait (RUN_QUOTA). This is a check, not a reservation: the run start re-checks
    /// inside its per-tenant gate, and a start that loses the race still becomes the same wait.
    /// </remarks>
    public async Task EnsureCapacityAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var gatewayTenant = new GatewayIds.TenantId(tenantId);
        await _tenantScope.RunAsync(new MultiTenancyIds.TenantId(tenantId), async () =>
        {
            using var scope = _scopes.CreateScope();
            var quota = scope.ServiceProvider.GetRequiredService<IRunQuotaGuard>();
            try
            {
                await quota.ReconcileIfAtCapacityAsync(gatewayTenant, cancellationToken).ConfigureAwait(false);
                await quota.EnsureCapacityAsync(gatewayTenant, cancellationToken).ConfigureAwait(false);
            }
            catch (AgentPlatform.WebApiGateway.Domain.Exceptions.RunQuotaExceededException)
            {
                throw new IntakeDispatchWaitException(IntakeDispatcherService.RunQuotaWait);
            }

            return true;
        }).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (EI-R03: one message, one run; the UNIQUE index UX_RunHistory_IntakeMessage is the guarantee, the reservation only spares duplicate work):
    /// 1. A run already recorded for the message (a crash after the run row, a lost CompleteAsync): finish the reservation if it is still in flight, make sure the run
    ///    was handed to the engine (EnsureDispatchedAsync, EI-R12) and return it.
    /// 2. Reserve email-&lt;MessageId&gt; in a fresh scope inside the tenant scope. A completed reservation returns its run id. One in flight with NO run row is an
    ///    orphan of a crash before the insert (or a concurrent attempt about to insert, which the unique index then stops): it is released and the message retried.
    /// 3. Start the run with the payload, IntakeMessageId set, the preset run id and no user; complete the reservation (a failure of CompleteAsync is logged and the
    ///    run id returned: the reservation is never released once the run row exists).
    /// 4. A start failure: if the run row exists (a failure after the insert, or the unique index stopped a second insert) the reservation is completed with that run,
    ///    the run is claimed and dispatched if that never happened (EI-R12; a failure there propagates and the message is retried) and the run returned. Only when no
    ///    run row exists is the reservation released; a missing promoted version is NO_PROMOTED_VERSION (the message fails), the
    ///    tenant's run quota is a wait (RUN_QUOTA), anything else propagates (the dispatcher defers the message).
    /// </remarks>
    public async Task<Guid> StartAsync(Guid tenantId, Guid workflowId, Guid messageId, string payloadJson, Guid runId, CancellationToken cancellationToken)
    {
        var key = KeyFor(messageId);
        var bodyHash = SHA256.HashData(Encoding.UTF8.GetBytes(workflowId.ToString("N") + "|" + messageId.ToString("N")));
        var gatewayTenant = new GatewayIds.TenantId(tenantId);
        return await _tenantScope.RunAsync(new MultiTenancyIds.TenantId(tenantId), async () =>
        {
            using var scope = _scopes.CreateScope();
            var runs = scope.ServiceProvider.GetRequiredService<IWorkflowRunService>();
            var idempotency = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();

            if (await _store.FindRunForMessageAsync(tenantId, messageId, cancellationToken).ConfigureAwait(false) is { } recorded)
            {
                await CompleteQuietlyAsync(idempotency, gatewayTenant, key, bodyHash, recorded, reserveFirst: true).ConfigureAwait(false);
                await EnsureDispatchedAsync(scope.ServiceProvider, gatewayTenant, recorded, payloadJson, cancellationToken).ConfigureAwait(false);
                return recorded;
            }

            var reservation = await idempotency.TryReserveAsync(gatewayTenant, IdempotencyEndpoint, key, bodyHash, cancellationToken).ConfigureAwait(false);
            if (!reservation.Reserved)
            {
                if (reservation.Existing!.ResponseStatusCode != IIdempotencyStore.InFlightStatusCode && reservation.Existing.ResponseBodyJson is { } body)
                {
                    using var stored = JsonDocument.Parse(body);
                    return stored.RootElement.GetProperty("runId").GetGuid();
                }

                if (await _store.FindRunForMessageAsync(tenantId, messageId, cancellationToken).ConfigureAwait(false) is { } raced)
                {
                    await CompleteQuietlyAsync(idempotency, gatewayTenant, key, bodyHash, raced, reserveFirst: false).ConfigureAwait(false);
                    await EnsureDispatchedAsync(scope.ServiceProvider, gatewayTenant, raced, payloadJson, cancellationToken).ConfigureAwait(false);
                    return raced;
                }

                await idempotency.ReleaseAsync(gatewayTenant, IdempotencyEndpoint, key, CancellationToken.None).ConfigureAwait(false);
                throw new InvalidOperationException("An in-flight reservation of this intake message had no run; it was released and the message is retried.");
            }

            Guid started;
            try
            {
                started = (await runs.StartRunAsync(
                    new StartRunRequest(new GatewayIds.WorkflowId(workflowId), payloadJson, StartedByUserId: null, IntakeMessageId: messageId, PresetRunId: runId),
                    gatewayTenant).ConfigureAwait(false)).Value;
            }
            catch (Exception ex)
            {
                Guid? existing = null;
                try
                {
                    existing = await _store.FindRunForMessageAsync(tenantId, messageId, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception lookupEx) when (lookupEx is not OutOfMemoryException)
                {
                    _logger.LogWarning("Intake message {MessageId}: the run lookup after a failed start raised {FailureType}; the reservation is kept and the message retried.", messageId, lookupEx.GetType().Name);
                    throw;
                }

                if (existing is { } afterInsert)
                {
                    _logger.LogWarning("Intake message {MessageId}: the run start raised {FailureType} after run {RunId} was recorded; that run is kept and no second run starts.", messageId, ex.GetType().Name, afterInsert);
                    await CompleteQuietlyAsync(idempotency, gatewayTenant, key, bodyHash, afterInsert, reserveFirst: false).ConfigureAwait(false);
                    await EnsureDispatchedAsync(scope.ServiceProvider, gatewayTenant, afterInsert, payloadJson, cancellationToken).ConfigureAwait(false);
                    return afterInsert;
                }

                await idempotency.ReleaseAsync(gatewayTenant, IdempotencyEndpoint, key, CancellationToken.None).ConfigureAwait(false);
                throw ex switch
                {
                    AgentPlatform.WebApiGateway.Domain.Exceptions.WorkflowNotPromotedException => new IntakeDispatchException(IntakeDispatcherService.NoPromotedVersion),
                    AgentPlatform.WebApiGateway.Domain.Exceptions.RunQuotaExceededException => new IntakeDispatchWaitException(IntakeDispatcherService.RunQuotaWait),
                    _ => ex,
                };
            }

            await CompleteQuietlyAsync(idempotency, gatewayTenant, key, bodyHash, started, reserveFirst: false).ConfigureAwait(false);
            _logger.LogInformation("Service {Client} started run {RunId} of workflow {WorkflowId} for intake message {MessageId} in tenant {TenantId}.", IntakeServicePermission.EmailIntakeClientId, started, workflowId, messageId, tenantId);
            return started;
        }).ConfigureAwait(false);
    }

    /// <summary>EI-R12: makes sure an existing run of the message was handed to the engine.</summary>
    /// <param name="services">The scope's services (the Gateway's run repository and dispatcher).</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="runId">The run.</param>
    /// <param name="payloadJson">The message payload (used only when the run's stored input cannot be read).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the run (tenant-scoped). Missing, or past Dispatched (a worker has it, or it is over): nothing to do.
    /// 2. Queued (never claimed): claim it with the Gateway's one conditional update (Queued to Dispatched, refused when a cancellation was requested first: then the
    ///    run is Cancelled and nothing is dispatched). Dispatched: ask the engine; an instance exists: nothing to do. (The dispatcher runs under its SQL lease, so no
    ///    other start of this message is between its claim and its dispatch at this moment.)
    /// 3. Dispatch it with its stored input and the version recorded on the row; a cancellation requested meanwhile is signalled, as WorkflowRunService does.
    ///    Any failure propagates: the caller keeps the message Stored and retries.
    /// </remarks>
    private async Task EnsureDispatchedAsync(IServiceProvider services, GatewayIds.TenantId tenant, Guid runId, string payloadJson, CancellationToken cancellationToken)
    {
        var repository = services.GetRequiredService<IWorkflowRunRepository>();
        var dispatcher = services.GetRequiredService<IWorkflowRunDispatcher>();
        var id = new GatewayIds.RunId(runId);
        var run = await repository.GetByIdAsync(id, tenant, cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return;
        }

        if (run.Status == AgentPlatform.WebApiGateway.Domain.Enums.RunStatus.Queued)
        {
            if (!await repository.TryClaimForDispatchAsync(id, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            _logger.LogWarning("Intake run {RunId} was recorded but never dispatched; it is claimed and dispatched now.", runId);
        }
        else if (run.Status == AgentPlatform.WebApiGateway.Domain.Enums.RunStatus.Dispatched)
        {
            if ((await dispatcher.GetStatusAsync(id, cancellationToken).ConfigureAwait(false)).Status is not null)
            {
                return;
            }

            _logger.LogWarning("Intake run {RunId} was claimed but the engine has no instance; it is dispatched now.", runId);
        }
        else
        {
            return;
        }

        var input = await repository.GetInputPayloadAsync(id, tenant, cancellationToken).ConfigureAwait(false) ?? payloadJson;
        await dispatcher.DispatchAsync(id, run.WorkflowVersionId, input, cancellationToken).ConfigureAwait(false);
        if (await repository.IsCancellationRequestedAsync(id, cancellationToken).ConfigureAwait(false))
        {
            await dispatcher.TryRaiseCancelAsync(id, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Completes the message's reservation with the run id; never throws (the run row, not the reservation, is what prevents a second run).</summary>
    /// <param name="idempotency">The idempotency store of the scope.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="key">The key.</param>
    /// <param name="bodyHash">The body hash.</param>
    /// <param name="runId">The run.</param>
    /// <param name="reserveFirst">True when this call does not hold the reservation yet (it reserves, then completes; an existing completed one is left as is).</param>
    /// <returns>A task.</returns>
    private async Task CompleteQuietlyAsync(IIdempotencyStore idempotency, GatewayIds.TenantId tenant, string key, byte[] bodyHash, Guid runId, bool reserveFirst)
    {
        try
        {
            if (reserveFirst)
            {
                var reservation = await idempotency.TryReserveAsync(tenant, IdempotencyEndpoint, key, bodyHash, CancellationToken.None).ConfigureAwait(false);
                if (!reservation.Reserved && reservation.Existing!.ResponseStatusCode != IIdempotencyStore.InFlightStatusCode)
                {
                    return;
                }
            }

            await idempotency.CompleteAsync(tenant, IdempotencyEndpoint, key, 202, JsonSerializer.Serialize(new { runId }), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning("Completing the reservation of an intake run start raised {FailureType}; the run row keeps the message at one run.", ex.GetType().Name);
        }
    }
}
