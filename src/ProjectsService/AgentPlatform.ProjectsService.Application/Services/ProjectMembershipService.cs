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
    private readonly IProjectAccessPolicy _access;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly ICallerContextAccessor _callerContext;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ProjectMembershipService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persistence port for <c>projects.ProjectMembers</c>.</param>
    /// <param name="permissionChecker">The platform's authorization seam (see IPermissionChecker.cs's header).</param>
    /// <param name="access">The single project-access policy (build-admin-users): membership writes need an owner or Admin of the project, reads need access.</param>
    /// <param name="tenantContext">Ambient tenant accessor - the permission check's target tenant.</param>
    /// <param name="callerContext">Ambient caller accessor - the permission check's subject.</param>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public ProjectMembershipService(
        IProjectMemberStore store,
        IPermissionChecker permissionChecker,
        IProjectAccessPolicy access,
        ITenantContextAccessor tenantContext,
        ICallerContextAccessor callerContext,
        TimeProvider timeProvider,
        ILogger<ProjectMembershipService> logger)
    {
        _store = store;
        _permissionChecker = permissionChecker;
        _access = access;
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
    /// 3. Refuse a persona that is not Project Owner, Author, Approver, Viewer or Operator (never Admin).
    /// 4. Upsert the membership grant via a single atomic MERGE (IProjectMemberStore.UpsertAsync) -
    ///    additive/idempotent, never a project-local role of its own (this chunk's Do-not list).
    /// </remarks>
    public async Task AddMemberAsync(Guid projectId, Guid userId, Guid personaRoleId)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);

        if (!await _store.ProjectExistsInTenantAsync(projectId).ConfigureAwait(false))
        {
            throw new ProjectNotFoundException(projectId);
        }

        await EnsureCallerCanAdministerAsync(projectId).ConfigureAwait(false);

        // Allow-list (build-admin-users review N5): Project Owner, Author, Approver, Viewer or Operator by name; never Admin.
        if (!await _store.IsAssignableMemberPersonaAsync(personaRoleId).ConfigureAwait(false))
        {
            throw new ProjectMemberPersonaNotAllowedException(personaRoleId);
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

        await EnsureCallerCanAdministerAsync(projectId).ConfigureAwait(false);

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
        await EnsureCallerCanReadAsync(projectId).ConfigureAwait(false);
        return await _store.ListAsync(projectId).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Run the same existence and project-access checks as <see cref="ListMembersAsync"/> (404 before anything is counted).
    /// 2. Ask the store for one page; the count and the page both come from the database query.
    /// </remarks>
    public async Task<ProjectMemberPage> ListMembersPageAsync(Guid projectId, int page, int pageSize)
    {
        await EnsureCallerCanReadAsync(projectId).ConfigureAwait(false);
        return await _store.ListPageAsync(projectId, page, pageSize).ConfigureAwait(false);
    }

    /// <summary>Throws <see cref="ProjectNotFoundException"/> unless the project exists in the tenant and the caller may reach it.</summary>
    /// <param name="projectId">The project.</param>
    /// <remarks>
    /// Steps:
    /// 1. The project must resolve within the ambient tenant.
    /// 2. build-admin-users: reading the member list needs access to the project (member or Admin); anyone else sees the same 404.
    /// </remarks>
    private async Task EnsureCallerCanReadAsync(Guid projectId)
    {
        if (!await _store.ProjectExistsInTenantAsync(projectId).ConfigureAwait(false))
        {
            throw new ProjectNotFoundException(projectId);
        }

        if (!await _access.CanAccessProjectAsync(_tenantContext.Current.Value, _callerContext.CurrentUserId, projectId, CancellationToken.None).ConfigureAwait(false))
        {
            throw new ProjectNotFoundException(projectId);
        }
    }

    /// <summary>
    /// Per-project gate for membership writes (defense in depth; today any projects.manage holder could add
    /// themselves to any project, which would defeat membership). Steps: (1) no access to the project ->
    /// ProjectNotFoundException (same as missing); (2) a member who is neither tenant Admin nor owner of the
    /// project -> ProjectAuthorizationException.
    /// </summary>
    /// <param name="projectId">The project whose membership is being changed.</param>
    private async Task EnsureCallerCanAdministerAsync(Guid projectId)
    {
        var tenantId = _tenantContext.Current.Value;
        var callerId = _callerContext.CurrentUserId;

        if (!await _access.CanAccessProjectAsync(tenantId, callerId, projectId, CancellationToken.None).ConfigureAwait(false))
        {
            throw new ProjectNotFoundException(projectId);
        }

        if (!await _access.CanAdministerProjectAsync(tenantId, callerId, projectId, CancellationToken.None).ConfigureAwait(false))
        {
            _logger.LogWarning("User {UserId} is a member of project {ProjectId} but not its owner or a tenant Admin; membership write denied.", callerId, projectId);
            throw new ProjectAuthorizationException(tenantId, callerId);
        }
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
