// File: PersonaAssignmentService.cs
// The concrete IPersonaAssignmentService, enforcing component-technical-specification.md §18's
// Security checklist: "AssignAsync/RevokeAsync themselves require the caller to hold
// personas.manage - checked through IPermissionChecker itself, so persona management is
// self-hosting rather than exempt from its own model."
//
// PERMISSION CHECK TARGET - THE EXPLICIT `tenantId` PARAMETER, NOT AN AMBIENT ONE. Unlike
// build-projects-service's ProjectService.CreateAsync (which had no tenantId parameter at all and
// had to read one from an ambient ITenantContextAccessor), every method here already receives
// `tenantId` explicitly - component spec §18's fixed signature. The permission check is therefore
// evaluated as "does the CALLER (resolved via ICallerContextAccessor - see that interface's own
// header for why a separate ambient port is needed at all) hold personas.manage in THIS EXPLICIT
// tenantId" - no ambient tenant accessor is referenced anywhere in this class, and this project
// carries no dependency on AgentPlatform.MultiTenancy at all (see this project's own .csproj header).
//
// CHECK ORDER - PERMISSION BEFORE ANY STORE CALL, EVERY TIME. Mirrors
// build-projects-service's ProjectMembershipService precedent: an unauthorized caller is rejected
// before the store is ever touched, so a caller lacking personas.manage can never use
// AssignAsync/RevokeAsync to learn anything about a tenant's real assignment state (e.g. whether a
// given user already holds Admin).
//
// ListAssignedAsync is read-only and, per §18's checklist (which names it only for the two WRITE
// methods), is not gated behind personas.manage - matching ProjectMembershipService.ListMembersAsync's
// identical, already-reviewed precedent for the analogous read method.

namespace AgentPlatform.IdentityAccess.Application.Services;

using Microsoft.Extensions.Logging;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.IdentityAccess.Domain.Exceptions;

/// <summary>The concrete <see cref="IPersonaAssignmentService"/>.</summary>
public sealed class PersonaAssignmentService : IPersonaAssignmentService
{
    /// <summary>The permission code gating every persona-assignment write - see
    /// data-model-specification.md §4.1's seeded permission-code list.</summary>
    private const string PersonasManagePermissionCode = "personas.manage";

    private readonly IPersonaAssignmentStore _assignmentStore;
    private readonly IPersonaDefinitionReader _definitionReader;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICallerContextAccessor _callerContext;
    private readonly ILogger<PersonaAssignmentService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="assignmentStore">Persistence port for <c>tenancy.TenantUserRoles</c> writes.</param>
    /// <param name="definitionReader">Read-only port used by <see cref="ListAssignedAsync"/>.</param>
    /// <param name="permissionChecker">The platform's authorization seam (this chunk's own canonical implementation, resolved through DI like any other consumer - self-hosting, per this file's header).</param>
    /// <param name="callerContext">Ambient caller accessor - the permission check's subject (distinct from each method's own `userId` parameter, which names the grant's target).</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public PersonaAssignmentService(
        IPersonaAssignmentStore assignmentStore,
        IPersonaDefinitionReader definitionReader,
        IPermissionChecker permissionChecker,
        ICallerContextAccessor callerContext,
        ILogger<PersonaAssignmentService> logger)
    {
        _assignmentStore = assignmentStore;
        _definitionReader = definitionReader;
        _permissionChecker = permissionChecker;
        _callerContext = callerContext;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller server-side unless they hold personas.manage in the given tenantId -
    ///    see this file's header for why this runs before any store call.
    /// 2. Idempotently grant the persona via IPersonaAssignmentStore.AssignAsync's single atomic
    ///    conditional insert - additive, never a single-slot "set the role" operation (this
    ///    chunk's own Do-not list).
    /// </remarks>
    public async Task AssignAsync(Guid tenantId, Guid userId, Guid personaRoleId)
    {
        await EnsureCallerCanManagePersonasAsync(tenantId).ConfigureAwait(false);

        await _assignmentStore.AssignAsync(tenantId, userId, personaRoleId).ConfigureAwait(false);

        _logger.LogInformation("User {UserId} granted persona {PersonaRoleId} in tenant {TenantId}.", userId, personaRoleId, tenantId);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller server-side unless they hold personas.manage in the given tenantId.
    /// 2. Delegate to IPersonaAssignmentStore.RevokeAsync, which atomically applies the Last-Admin
    ///    guard when personaRoleId is the role literally named Admin (see that store's own
    ///    implementation header for the transaction/locking discipline this guarantees).
    /// 3. Map PersonaRevokeOutcome.RejectedLastAdminGuard to a thrown LastAdminAssignmentException -
    ///    an explicit, named exception, never an accident of the generic revoke path. NotAssigned
    ///    is treated as a success (revocation is idempotent), mirroring
    ///    ProjectMembershipService.RemoveMemberAsync's identical "removing a non-member is a benign
    ///    no-op" precedent.
    /// </remarks>
    public async Task RevokeAsync(Guid tenantId, Guid userId, Guid personaRoleId)
    {
        await EnsureCallerCanManagePersonasAsync(tenantId).ConfigureAwait(false);

        var outcome = await _assignmentStore.RevokeAsync(tenantId, userId, personaRoleId).ConfigureAwait(false);

        switch (outcome)
        {
            case PersonaRevokeOutcome.Revoked:
                _logger.LogInformation("Persona {PersonaRoleId} revoked from user {UserId} in tenant {TenantId}.", personaRoleId, userId, tenantId);
                break;
            case PersonaRevokeOutcome.NotAssigned:
                _logger.LogDebug("Revoke requested for persona {PersonaRoleId}/user {UserId} in tenant {TenantId} but it was not assigned; treated as a no-op.", personaRoleId, userId, tenantId);
                break;
            case PersonaRevokeOutcome.RejectedLastAdminGuard:
                _logger.LogWarning("Rejected revoking the sole remaining Admin assignment for user {UserId} in tenant {TenantId}.", userId, tenantId);
                throw new LastAdminAssignmentException(tenantId, userId);
            default:
                throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown PersonaRevokeOutcome.");
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Persona>> ListAssignedAsync(Guid tenantId, Guid userId) =>
        _definitionReader.ListPersonasForUserAsync(tenantId, userId);

    /// <summary>
    /// Throws <see cref="PersonaAuthorizationException"/> unless the ambient caller holds
    /// <c>personas.manage</c> in <paramref name="tenantId"/>. See this file's header for why this is
    /// evaluated against the explicit tenantId parameter rather than an ambient one.
    /// </summary>
    private async Task EnsureCallerCanManagePersonasAsync(Guid tenantId)
    {
        var callerId = _callerContext.CurrentUserId;

        if (!await _permissionChecker.HasPermissionAsync(tenantId, callerId, PersonasManagePermissionCode).ConfigureAwait(false))
        {
            _logger.LogWarning("User {UserId} denied a personas.manage-gated write in tenant {TenantId}.", callerId, tenantId);
            throw new PersonaAuthorizationException(tenantId, callerId);
        }
    }
}
