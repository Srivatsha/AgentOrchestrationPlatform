// File: IntakeHostAdapters.cs
// The Platform API's adapters for email intake (build-email-intake; threat model 5.6; controls EI-C36, EI-C37, EI-C39):
//   * PlatformIntakeCallerContext: the route caller from the validated CALLER PRINCIPAL (ICallerPrincipalAccessor; user principals only, the controller refuses services),
//     project reachability through the one seam IProjectAccessPolicy (member or tenant Admin), persona permissions through IPrincipalPermissionChecker.
//   * IntakeServicePermission: the registered service account email-intake (migration 0059) as CallerPrincipal.ForService for the MESSAGE's tenant; the database-backed
//     IPrincipalPermissionChecker answers per message, so revoking svc.queues.add-for-intake or svc.runs.start-for-intake (or deactivating the account) stops delivery.
//   * InProcessIntakeRunStarter: starts the intake's workflow over the Gateway's run-start service, in a fresh DI scope inside the tenant scope (as InProcessWorkflowRunTrigger),
//     reserving the idempotency key email-<MessageId> so a retry after a started run starts nothing; the run row records IntakeMessageId (Q1) and no StartedByUserId.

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
    private readonly IPrincipalPermissionChecker _permissions;

    /// <summary>Creates the context.</summary>
    public PlatformIntakeCallerContext(ICallerPrincipalAccessor principal, IProjectAccessPolicy projects, IPrincipalPermissionChecker permissions)
    {
        _principal = principal;
        _projects = projects;
        _permissions = permissions;
    }

    /// <inheritdoc/>
    public Guid TenantId => Principal.TenantId;

    /// <inheritdoc/>
    public Guid UserId => Principal.UserId ?? throw new UnauthorizedAccessException("Intake routes need a user principal.");

    /// <summary>The validated user principal.</summary>
    private CallerPrincipal Principal => _principal.Current is { Kind: PrincipalKind.User } p ? p : throw new UnauthorizedAccessException("Intake routes need a user principal.");

    /// <inheritdoc/>
    public async Task<bool> CanAccessProjectAsync(Guid projectId, CancellationToken cancellationToken) =>
        (await _projects.GetAccessScopeAsync(TenantId, UserId, cancellationToken).ConfigureAwait(false)).Allows(projectId);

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

/// <summary>Starts intake runs in process, idempotently.</summary>
public sealed class InProcessIntakeRunStarter : IIntakeRunStarter
{
    private const string IdempotencyEndpoint = "IN-PROCESS intake run start";

    private readonly IServiceScopeFactory _scopes;
    private readonly ITenantScopeRunner _tenantScope;
    private readonly ILogger<InProcessIntakeRunStarter> _logger;

    /// <summary>Creates the starter.</summary>
    public InProcessIntakeRunStarter(IServiceScopeFactory scopes, ITenantScopeRunner tenantScope, ILogger<InProcessIntakeRunStarter> logger)
    {
        _scopes = scopes;
        _tenantScope = tenantScope;
        _logger = logger;
    }

    /// <summary>The idempotency key of a message.</summary>
    /// <param name="messageId">The message.</param>
    /// <returns>email-&lt;id&gt;.</returns>
    public static string KeyFor(Guid messageId) => "email-" + messageId.ToString("N");

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. In a fresh scope inside the tenant scope: reserve email-&lt;MessageId&gt;. An existing completed reservation returns its run id (nothing is started);
    ///    one in flight is a transient failure (the message stays Stored and is retried).
    /// 2. Start the run with the payload as input, IntakeMessageId set and no user; complete the reservation with the run id.
    /// 3. A start failure releases the reservation; a missing promoted version is NO_PROMOTED_VERSION; anything else propagates (retried next pass).
    /// </remarks>
    public async Task<Guid> StartAsync(Guid tenantId, Guid workflowId, Guid messageId, string payloadJson, CancellationToken cancellationToken)
    {
        var key = KeyFor(messageId);
        var bodyHash = SHA256.HashData(Encoding.UTF8.GetBytes(workflowId.ToString("N") + "|" + messageId.ToString("N")));
        var gatewayTenant = new GatewayIds.TenantId(tenantId);
        return await _tenantScope.RunAsync(new MultiTenancyIds.TenantId(tenantId), async () =>
        {
            using var scope = _scopes.CreateScope();
            var runs = scope.ServiceProvider.GetRequiredService<IWorkflowRunService>();
            var idempotency = scope.ServiceProvider.GetRequiredService<IIdempotencyStore>();
            var reservation = await idempotency.TryReserveAsync(gatewayTenant, IdempotencyEndpoint, key, bodyHash, cancellationToken).ConfigureAwait(false);
            if (!reservation.Reserved)
            {
                if (reservation.Existing!.ResponseStatusCode == IIdempotencyStore.InFlightStatusCode || reservation.Existing.ResponseBodyJson is null)
                {
                    throw new InvalidOperationException("The run of this intake message is being started by a concurrent attempt.");
                }

                using var stored = JsonDocument.Parse(reservation.Existing.ResponseBodyJson);
                return stored.RootElement.GetProperty("runId").GetGuid();
            }

            try
            {
                var started = await runs.StartRunAsync(
                    new StartRunRequest(new GatewayIds.WorkflowId(workflowId), payloadJson, StartedByUserId: null, IntakeMessageId: messageId),
                    gatewayTenant).ConfigureAwait(false);
                await idempotency.CompleteAsync(gatewayTenant, IdempotencyEndpoint, key, 202, JsonSerializer.Serialize(new { runId = started.Value }), cancellationToken).ConfigureAwait(false);
                _logger.LogInformation("Service {Client} started run {RunId} of workflow {WorkflowId} for intake message {MessageId} in tenant {TenantId}.", IntakeServicePermission.EmailIntakeClientId, started.Value, workflowId, messageId, tenantId);
                return started.Value;
            }
            catch (Exception ex)
            {
                await idempotency.ReleaseAsync(gatewayTenant, IdempotencyEndpoint, key, CancellationToken.None).ConfigureAwait(false);
                if (ex is AgentPlatform.WebApiGateway.Domain.Exceptions.WorkflowNotPromotedException)
                {
                    throw new IntakeDispatchException(IntakeDispatcherService.NoPromotedVersion);
                }

                throw;
            }
        }).ConfigureAwait(false);
    }
}
