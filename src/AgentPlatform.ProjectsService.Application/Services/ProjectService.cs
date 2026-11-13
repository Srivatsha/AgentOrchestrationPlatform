// File: ProjectService.cs
// The concrete IProjectService. See IProjectService.cs's and ICallerContextAccessor.cs's headers
// for why CreateAsync reads TenantId/CreatedBy from ambient accessors rather than explicit
// parameters - component-technical-specification.md §15's fixed signature carries neither.
//
// ArchiveAsync never loads-mutates-saves: it delegates the actual one-way transition entirely to
// IProjectStore.TryArchiveAsync's single conditional UPDATE, exactly mirroring
// build-approvals-hitl's ApprovalTaskService.ResolveAsync -> EfApprovalTaskStore.TryResolveAsync
// split. AlreadyArchived is treated as a success (archiving is idempotent, not a double-fault), per
// IProjectService.ArchiveAsync's own "soft" framing and this chunk's Do-not list ("archive is the
// only lifecycle transition past Active" - calling it twice must never throw).
//
// Corrected 2026-10-02 (post-completion escalation E1): both methods now require projects.manage,
// checked through IPermissionChecker, before touching the store - mirroring
// ProjectMembershipService.EnsureCallerCanManageAsync's exact pattern. Originally this interface
// was left ungated on the theory that the hosting *.Api layer would check instead, but that makes
// this library a confused deputy the moment a host forgets to gate archive - see §15's corrected
// Security checklist and this chunk's Do-not list.

namespace AgentPlatform.ProjectsService.Application.Services;

using Microsoft.Extensions.Logging;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Domain.Entities;
using AgentPlatform.ProjectsService.Domain.Exceptions;

/// <summary>The concrete <see cref="IProjectService"/>.</summary>
public sealed class ProjectService : IProjectService
{
    /// <summary>The permission code gating both methods on this service - see
    /// data-model-specification.md §4.1's seeded permission-code list.</summary>
    private const string ProjectsManagePermissionCode = "projects.manage";

    private readonly IProjectStore _store;
    private readonly IPermissionChecker _permissionChecker;
    private readonly IProjectAccessPolicy _access;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly ICallerContextAccessor _callerContext;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ProjectService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persistence port for <c>projects.Projects</c>.</param>
    /// <param name="permissionChecker">The platform's authorization seam (see IPermissionChecker.cs's header).</param>
    /// <param name="access">The single project-access policy: who may administer which project (build-admin-users).</param>
    /// <param name="tenantContext">Ambient tenant accessor - supplies the new project's TenantId and the permission check's target tenant.</param>
    /// <param name="callerContext">Ambient caller accessor - supplies the new project's CreatedBy and the permission check's subject.</param>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public ProjectService(
        IProjectStore store,
        IPermissionChecker permissionChecker,
        IProjectAccessPolicy access,
        ITenantContextAccessor tenantContext,
        ICallerContextAccessor callerContext,
        TimeProvider timeProvider,
        ILogger<ProjectService> logger)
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
    ///    tenant.
    /// 2. Read TenantId from the ambient tenant accessor and CreatedBy from the ambient caller
    ///    accessor - neither is a parameter of this fixed interface method.
    /// 3. Construct a new, Active Project aggregate (validates a non-blank name).
    /// 4. Insert it. The store also makes the creator a member with the Project Owner persona in the same
    ///    transaction (build-admin-users). A UNIQUE constraint collision on (TenantId, Name) surfaces from
    ///    the store as ProjectNameAlreadyExistsException - propagated, not caught here.
    /// 5. Return the new project's id.
    /// </remarks>
    public async Task<Guid> CreateAsync(string name, string? description)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);

        var tenantId = _tenantContext.Current.Value;
        var createdBy = _callerContext.CurrentUserId;
        var now = _timeProvider.GetUtcNow();

        var project = Project.Create(tenantId, name, description, createdBy, now);
        await _store.InsertAsync(project).ConfigureAwait(false);

        _logger.LogInformation("Project {ProjectId} '{Name}' created in tenant {TenantId}.", project.ProjectId, name, tenantId);
        return project.ProjectId.Value;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller server-side unless they hold projects.manage in their own ambient
    ///    tenant.
    /// 2. Delegate the one-way Active -> Archived transition entirely to
    ///    IProjectStore.TryArchiveAsync's single conditional UPDATE - see this file's header for
    ///    why this never loads-mutates-saves.
    /// 3. Archived: the transition genuinely happened on this call - log and return.
    /// 4. AlreadyArchived: treated as a success, not a double-fault - archiving is idempotent (this
    ///    chunk's Do-not list); log at Debug and return without throwing.
    /// 5. NotFound: no such project is visible to the ambient tenant at all - throw
    ///    ProjectNotFoundException.
    /// </remarks>
    public async Task ArchiveAsync(Guid projectId)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        await EnsureCallerCanAdministerProjectAsync(projectId).ConfigureAwait(false);

        var outcome = await _store.TryArchiveAsync(projectId).ConfigureAwait(false);

        switch (outcome)
        {
            case ProjectArchiveOutcome.Archived:
                _logger.LogInformation("Project {ProjectId} archived.", projectId);
                break;
            case ProjectArchiveOutcome.AlreadyArchived:
                _logger.LogDebug("Project {ProjectId} archive requested but was already archived; treated as a no-op.", projectId);
                break;
            case ProjectArchiveOutcome.NotFound:
                throw new ProjectNotFoundException(projectId);
            default:
                throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown ProjectArchiveOutcome.");
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Added 2026-11-01 (Edit Project UX gap). Steps:
    /// 1. Reject the caller server-side unless they hold projects.manage in their own ambient
    ///    tenant - identical gate to CreateAsync/ArchiveAsync.
    /// 2. Reject a null/blank name here, before ever reaching the store - mirrors the same rule
    ///    Project.Create's constructor already enforces for a brand-new project, since UpdateAsync
    ///    never routes through that constructor (see IProjectStore.UpdateAsync's own header for
    ///    why this never loads-mutates-saves through the Domain entity).
    /// 3. Delegate to IProjectStore.UpdateAsync. A UNIQUE constraint collision on (TenantId, Name)
    ///    surfaces from the store as ProjectNameAlreadyExistsException - propagated, not caught
    ///    here, exactly like CreateAsync's own InsertAsync call.
    /// 4. NotFound: no such project is visible to the ambient tenant at all - throw
    ///    ProjectNotFoundException.
    /// </remarks>
    public async Task UpdateAsync(Guid projectId, string name, string? description)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        await EnsureCallerCanAdministerProjectAsync(projectId).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("A project must have a non-blank name.", nameof(name));
        }

        var outcome = await _store.UpdateAsync(projectId, name, description).ConfigureAwait(false);

        switch (outcome)
        {
            case ProjectUpdateOutcome.Updated:
                _logger.LogInformation("Project {ProjectId} renamed to '{Name}'.", projectId, name);
                break;
            case ProjectUpdateOutcome.NotFound:
                throw new ProjectNotFoundException(projectId);
            default:
                throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown ProjectUpdateOutcome.");
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Added by build-admin-users. Steps:
    /// 1. Require projects.manage, then administration of this project (Admin or owner), as for Archive.
    /// 2. Delegate to IProjectStore.TryRestoreAsync - one atomic conditional UPDATE.
    /// 3. AlreadyActive is an idempotent no-op; NotFound throws ProjectNotFoundException.
    /// </remarks>
    public async Task RestoreAsync(Guid projectId)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        await EnsureCallerCanAdministerProjectAsync(projectId).ConfigureAwait(false);

        var outcome = await _store.TryRestoreAsync(projectId).ConfigureAwait(false);

        switch (outcome)
        {
            case ProjectRestoreOutcome.Restored:
                _logger.LogInformation("Project {ProjectId} restored.", projectId);
                break;
            case ProjectRestoreOutcome.AlreadyActive:
                _logger.LogDebug("Project {ProjectId} restore requested but it was already active; treated as a no-op.", projectId);
                break;
            case ProjectRestoreOutcome.NotFound:
                throw new ProjectNotFoundException(projectId);
            default:
                throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown ProjectRestoreOutcome.");
        }
    }

    /// <summary>
    /// Per-project gate for lifecycle writes (defense in depth, enforced here and not only in a controller).
    /// Steps: (1) a caller with no access to the project (missing, foreign tenant, not a member) gets
    /// ProjectNotFoundException so existence is never revealed; (2) a member who is neither a tenant Admin
    /// nor an owner of the project gets ProjectAuthorizationException.
    /// </summary>
    /// <param name="projectId">The project being changed.</param>
    private async Task EnsureCallerCanAdministerProjectAsync(Guid projectId)
    {
        var tenantId = _tenantContext.Current.Value;
        var callerId = _callerContext.CurrentUserId;

        if (!await _access.CanAccessProjectAsync(tenantId, callerId, projectId, CancellationToken.None).ConfigureAwait(false))
        {
            throw new ProjectNotFoundException(projectId);
        }

        if (!await _access.CanAdministerProjectAsync(tenantId, callerId, projectId, CancellationToken.None).ConfigureAwait(false))
        {
            _logger.LogWarning("User {UserId} is a member of project {ProjectId} but not its owner or a tenant Admin; project write denied.", callerId, projectId);
            throw new ProjectAuthorizationException(tenantId, callerId);
        }
    }

    /// <summary>
    /// Throws <see cref="ProjectAuthorizationException"/> unless the ambient caller holds
    /// <c>projects.manage</c> in their own ambient tenant. Mirrors
    /// <c>ProjectMembershipService.EnsureCallerCanManageAsync</c> exactly - see that file's header
    /// for why this is evaluated against the caller's own ambient tenant.
    /// </summary>
    private async Task EnsureCallerCanManageAsync()
    {
        var tenantId = _tenantContext.Current.Value;
        var callerId = _callerContext.CurrentUserId;

        if (!await _permissionChecker.HasPermissionAsync(tenantId, callerId, ProjectsManagePermissionCode).ConfigureAwait(false))
        {
            _logger.LogWarning("User {UserId} denied a projects.manage-gated project write in tenant {TenantId}.", callerId, tenantId);
            throw new ProjectAuthorizationException(tenantId, callerId);
        }
    }
}
