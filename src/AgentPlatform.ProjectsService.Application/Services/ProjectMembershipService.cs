// File: ProjectMembershipService.cs
// The concrete IProjectMembershipService, enforcing component-technical-specification.md §15's
// Security checklist: "IProjectMembershipService writes require the caller to hold projects.manage
// (§18) in the target project's tenant, re-checked server-side on every call."
//
// DELIBERATE CHECK ORDER - PERMISSION BEFORE EXISTENCE. Every write method checks
// EnsureCallerCanManageAsync() FIRST, against the caller's own ambient tenant, BEFORE ever asking
// IProjectMemberStore whether the target ProjectId exists. This is the same "collapse the
// cross-tenant and nonexistent cases" discipline IProjectReader.FindAsync applies to reads, pushed
// one step further here: an unauthorized caller is rejected before this component looks at the
// target project at all, so a caller lacking projects.manage can never use AddMemberAsync/
// RemoveMemberAsync to learn whether a given ProjectId exists in any tenant, including their own.
// Because every project is already invisible outside its own tenant (the global EF Core query
// filter on ProjectRecord), checking "does the caller hold projects.manage in their OWN ambient
// tenant" is equivalent to checking it in "the target project's tenant" for every project that
// could ever resolve - there is no real project this check evaluates against the wrong tenant.
//
// ListMembersAsync is read-only and, per §15's checklist (which names it only for the two WRITE
// methods), is not gated behind projects.manage - any caller who can resolve the ProjectId at all
// (i.e. a member of its tenant) may view its membership list.

namespace AgentPlatform.ProjectsService.Application.Services;

using Microsoft.Extensions.Logging;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Models;
using AgentPlatform.ProjectsService.Domain.Exceptions;

/// <summary>The concrete <see cref="IProjectMembershipService"/>.</summary>
public sealed class ProjectMembershipService : IProjectMembershipService
{
    /// <summary>The permission code gating every membership write - see
    /// data-model-specification.md §4.1's seeded permission-code list.</summary>
    private const string ProjectsManagePermissionCode = "projects.manage";

    private readonly IProjectMemberStore _store;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly ICallerContextAccessor _callerContext;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ProjectMembershipService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persistence port for <c>projects.ProjectMembers</c>.</param>
    /// <param name="permissionChecker">The platform's authorization seam (see IPermissionChecker.cs's header).</param>
    /// <param name="tenantContext">Ambient tenant accessor - the permission check's target tenant.</param>
    /// <param name="callerContext">Ambient caller accessor - the permission check's subject.</param>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public ProjectMembershipService(
        IProjectMemberStore store,
        IPermissionChecker permissionChecker,
        ITenantContextAccessor tenantContext,
        ICallerContextAccessor callerContext,
        TimeProvider timeProvider,
        ILogger<ProjectMembershipService> logger)
    {
        _store = store;
        _permissionChecker = permissionChecker;
        _tenantContext = tenantContext;
        _callerContext = callerContext;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller server-side unless they hold projects.manage in their own ambient
    ///    tenant - see this file's header for why this runs before any existence check.
    /// 2. Resolve the target project within the ambient tenant; ProjectNotFoundException if it
    ///    does not exist there.
    /// 3. Upsert the membership grant via a single atomic MERGE (IProjectMemberStore.UpsertAsync) -
    ///    additive/idempotent, never a project-local role of its own (this chunk's Do-not list).
    /// </remarks>
    public async Task AddMemberAsync(Guid projectId, Guid userId, Guid personaRoleId)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);

        if (!await _store.ProjectExistsInTenantAsync(projectId).ConfigureAwait(false))
        {
            throw new ProjectNotFoundException(projectId);
        }

        var member = new ProjectMember(projectId, userId, personaRoleId, _timeProvider.GetUtcNow());
        await _store.UpsertAsync(member).ConfigureAwait(false);

        _logger.LogInformation("User {UserId} granted persona {PersonaRoleId} on project {ProjectId}.", userId, personaRoleId, projectId);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller server-side unless they hold projects.manage in their own ambient
    ///    tenant.
    /// 2. Resolve the target project within the ambient tenant; ProjectNotFoundException if it
    ///    does not exist there.
    /// 3. Remove the membership grant via a single conditional DELETE
    ///    (IProjectMemberStore.RemoveAsync) - idempotent: removing a non-member is a benign no-op.
    /// </remarks>
    public async Task RemoveMemberAsync(Guid projectId, Guid userId)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);

        if (!await _store.ProjectExistsInTenantAsync(projectId).ConfigureAwait(false))
        {
            throw new ProjectNotFoundException(projectId);
        }

        var removed = await _store.RemoveAsync(projectId, userId).ConfigureAwait(false);
        _logger.LogInformation("Membership removal for user {UserId} on project {ProjectId}: {Outcome}.", userId, projectId, removed ? "removed" : "was already not a member");
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the target project within the ambient tenant; ProjectNotFoundException if it
    ///    does not exist there - a cross-tenant/nonexistent ProjectId is rejected the same way as
    ///    every other reader in this component.
    /// 2. Read-only, and per this file's header is deliberately NOT gated behind projects.manage -
    ///    any caller who can resolve the ProjectId at all (i.e. a member of its tenant) may view
    ///    its membership list.
    /// </remarks>
    public async Task<IReadOnlyList<ProjectMember>> ListMembersAsync(Guid projectId)
    {
        if (!await _store.ProjectExistsInTenantAsync(projectId).ConfigureAwait(false))
        {
            throw new ProjectNotFoundException(projectId);
        }

        return await _store.ListAsync(projectId).ConfigureAwait(false);
    }

    /// <summary>
    /// Throws <see cref="ProjectAuthorizationException"/> unless the ambient caller holds
    /// <c>projects.manage</c> in their own ambient tenant. See this file's header for why this is
    /// evaluated independently of any specific target ProjectId.
    /// </summary>
    private async Task EnsureCallerCanManageAsync()
    {
        var tenantId = _tenantContext.Current.Value;
        var callerId = _callerContext.CurrentUserId;

        if (!await _permissionChecker.HasPermissionAsync(tenantId, callerId, ProjectsManagePermissionCode).ConfigureAwait(false))
        {
            _logger.LogWarning("User {UserId} denied a projects.manage-gated membership write in tenant {TenantId}.", callerId, tenantId);
            throw new ProjectAuthorizationException(tenantId, callerId);
        }
    }
}
