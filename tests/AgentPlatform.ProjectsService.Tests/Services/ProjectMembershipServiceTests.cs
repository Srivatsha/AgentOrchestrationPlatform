// File: ProjectMembershipServiceTests.cs
// Unit tests for the concrete ProjectMembershipService, isolated from EF Core via
// FakeProjectMemberStore/FakePermissionChecker. THE key proof here (mirrored for real against a
// live database in Integration/ProjectMembershipAuthorizationIntegrationTests.cs) is
// component-technical-specification.md §15's Security checklist: an unauthorized caller is
// rejected server-side, and - just as importantly - the store is never mutated and never even
// asked whether the target project exists, matching this file's own EnsureCallerCanManageAsync
// check-order documentation.

namespace AgentPlatform.ProjectsService.Tests.Services;

using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.ProjectsService.Application.Services;
using AgentPlatform.ProjectsService.Domain.Exceptions;
using AgentPlatform.ProjectsService.Tests.Fakes;

using Xunit;

/// <summary>Unit tests for the concrete <see cref="ProjectMembershipService"/>, isolated from EF Core via <see cref="FakeProjectMemberStore"/>/<see cref="FakePermissionChecker"/>. See this file's header for the key proof.</summary>
public sealed class ProjectMembershipServiceTests
{
    private readonly FakeProjectMemberStore _store = new();
    private readonly FakePermissionChecker _permissionChecker = new();
    private readonly FakeProjectAccessPolicy _access = new();
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _callerId = Guid.NewGuid();
    private readonly Guid _projectId = Guid.NewGuid();
    private readonly Guid _targetUserId = Guid.NewGuid();
    private readonly Guid _personaRoleId = Guid.NewGuid();

    /// <summary>Builds a <see cref="ProjectMembershipService"/> wired to this test's fakes/fixed accessors.</summary>
    private ProjectMembershipService CreateSut() => new(
        _store,
        _permissionChecker,
        _access,
        new FixedTenantContextAccessor(_tenantId),
        new FixedCallerContextAccessor(_callerId),
        TimeProvider.System,
        NullLogger<ProjectMembershipService>.Instance);

    /// <summary>An unauthorized caller's AddMemberAsync throws ProjectAuthorizationException carrying the tenant/caller, and the store is never mutated.</summary>
    [Fact]
    public async Task AddMemberAsync_UnauthorizedCaller_ThrowsProjectAuthorizationException_AndNeverMutatesTheStore()
    {
        _permissionChecker.GrantAll = false;
        var sut = CreateSut();

        var ex = await Assert.ThrowsAsync<ProjectAuthorizationException>(
            () => sut.AddMemberAsync(_projectId, _targetUserId, _personaRoleId));

        Assert.Equal(_tenantId, ex.TenantId);
        Assert.Equal(_callerId, ex.UserId);
        Assert.Empty(_store.Upserted);
    }

    /// <summary>Proves the documented check order: permission is evaluated before any existence check, so an unauthorized caller's denial is never preempted by a ProjectNotFoundException.</summary>
    [Fact]
    public async Task AddMemberAsync_UnauthorizedCaller_NeverEvenChecksProjectExistence()
    {
        // Proves the documented check order: permission is evaluated BEFORE any existence check,
        // so an unauthorized caller learns nothing about whether _projectId exists anywhere.
        _permissionChecker.GrantAll = false;
        _store.ProjectExists = false; // irrelevant - the authorization check must short-circuit first
        var sut = CreateSut();

        await Assert.ThrowsAsync<ProjectAuthorizationException>(
            () => sut.AddMemberAsync(_projectId, _targetUserId, _personaRoleId));

        // If the service had checked existence first, this would have surfaced as
        // ProjectNotFoundException instead - it did not, proving the permission check ran first.
    }

    /// <summary>An authorized caller targeting an existing project has the grant upserted into the store, with the permission check run against the caller's own ambient tenant/identity.</summary>
    [Fact]
    public async Task AddMemberAsync_AuthorizedCaller_ProjectExists_UpsertsTheGrant()
    {
        _permissionChecker.GrantAll = true;
        _store.ProjectExists = true;
        var sut = CreateSut();

        await sut.AddMemberAsync(_projectId, _targetUserId, _personaRoleId);

        var upserted = Assert.Single(_store.Upserted);
        Assert.Equal(_projectId, upserted.ProjectId);
        Assert.Equal(_targetUserId, upserted.UserId);
        Assert.Equal(_personaRoleId, upserted.PersonaRoleId);

        var check = Assert.Single(_permissionChecker.Checks);
        Assert.Equal(_tenantId, check.TenantId);
        Assert.Equal(_callerId, check.UserId);
        Assert.Equal("projects.manage", check.PermissionCode);
    }

    /// <summary>An authorized caller targeting a ProjectId that does not exist in their own tenant gets ProjectNotFoundException, and the store is never mutated.</summary>
    [Fact]
    public async Task AddMemberAsync_AuthorizedCaller_ProjectDoesNotExistInTenant_ThrowsProjectNotFoundException()
    {
        _permissionChecker.GrantAll = true;
        _store.ProjectExists = false;
        var sut = CreateSut();

        var ex = await Assert.ThrowsAsync<ProjectNotFoundException>(
            () => sut.AddMemberAsync(_projectId, _targetUserId, _personaRoleId));

        Assert.Equal(_projectId, ex.ProjectId);
        Assert.Empty(_store.Upserted);
    }

    /// <summary>An unauthorized caller's RemoveMemberAsync throws ProjectAuthorizationException, and no removal is attempted against the store.</summary>
    [Fact]
    public async Task RemoveMemberAsync_UnauthorizedCaller_ThrowsProjectAuthorizationException_AndNeverMutatesTheStore()
    {
        _permissionChecker.GrantAll = false;
        var sut = CreateSut();

        await Assert.ThrowsAsync<ProjectAuthorizationException>(() => sut.RemoveMemberAsync(_projectId, _targetUserId));

        Assert.Empty(_store.RemovalAttempts);
    }

    /// <summary>An authorized caller's RemoveMemberAsync forwards the exact (ProjectId, UserId) pair to the store's RemoveAsync.</summary>
    [Fact]
    public async Task RemoveMemberAsync_AuthorizedCaller_RemovesTheGrant()
    {
        _permissionChecker.GrantAll = true;
        _store.ProjectExists = true;
        var sut = CreateSut();

        await sut.RemoveMemberAsync(_projectId, _targetUserId);

        var attempt = Assert.Single(_store.RemovalAttempts);
        Assert.Equal((_projectId, _targetUserId), attempt);
    }

    /// <summary>Removing a user who was never a member is a benign no-op - the store reporting "nothing removed" does not surface as an exception.</summary>
    [Fact]
    public async Task RemoveMemberAsync_RemovingANonMember_IsIdempotent_DoesNotThrow()
    {
        _permissionChecker.GrantAll = true;
        _store.ProjectExists = true;
        _store.RemoveResultToReturn = false; // nothing was actually deleted
        var sut = CreateSut();

        await sut.RemoveMemberAsync(_projectId, _targetUserId);

        // No exception thrown - removing a non-member is a benign no-op.
    }

    /// <summary>ListMembersAsync never consults the permission checker - reads are ungated, per §15's checklist naming only the two write methods.</summary>
    [Fact]
    public async Task ListMembersAsync_DoesNotRequirePermission_OnlyExistence()
    {
        _permissionChecker.GrantAll = false; // unauthorized for WRITES, but reads are ungated
        _store.ProjectExists = true;
        _store.MembersToReturn = new() { new(_projectId, _targetUserId, _personaRoleId, DateTimeOffset.UtcNow) };
        var sut = CreateSut();

        var members = await sut.ListMembersAsync(_projectId);

        Assert.Single(members);
        Assert.Empty(_permissionChecker.Checks);
    }

    /// <summary>A persona outside the member allow-list (for example Admin) is refused with ProjectMemberPersonaNotAllowedException and nothing is stored.</summary>
    [Fact]
    public async Task AddMemberAsync_PersonaNotInAllowList_ThrowsProjectMemberPersonaNotAllowedException_AndNeverMutatesTheStore()
    {
        _permissionChecker.GrantAll = true;
        _store.PersonaAssignable = false;
        var sut = CreateSut();

        var ex = await Assert.ThrowsAsync<ProjectMemberPersonaNotAllowedException>(
            () => sut.AddMemberAsync(_projectId, _targetUserId, _personaRoleId));

        Assert.Equal(_personaRoleId, ex.PersonaRoleId);
        Assert.Empty(_store.Upserted);
    }

    /// <summary>ListMembersPageAsync asks the store for exactly one page (page 2 of 25 over 150 members), never the full list.</summary>
    [Fact]
    public async Task ListMembersPageAsync_Page2Size25_Of150_UsesThePagedStoreCall_NeverTheFullList()
    {
        _store.MembersToReturn = Enumerable.Range(0, 150).Select(i => new AgentPlatform.ProjectsService.Application.Models.ProjectMember(_projectId, Guid.NewGuid(), _personaRoleId, DateTimeOffset.UtcNow.AddSeconds(i))).ToList();
        var sut = CreateSut();

        var page = await sut.ListMembersPageAsync(_projectId, 2, 25);

        Assert.Equal(25, page.Items.Count);
        Assert.Equal(150, page.TotalCount);
        Assert.Equal(_store.MembersToReturn[25].UserId, page.Items[0].UserId);
        Assert.Equal(new[] { (2, 25) }, _store.PageRequests.ToArray());
        Assert.Equal(0, _store.FullListCalls);
    }

    /// <summary>A caller with no access to the project gets the not-found answer BEFORE the store counts or reads anything.</summary>
    [Fact]
    public async Task ListMembersPageAsync_CallerWithoutProjectAccess_IsNotFound_BeforeAnyCountOrRead()
    {
        _access.IsAdmin = false;
        _store.MembersToReturn = Enumerable.Range(0, 150).Select(i => new AgentPlatform.ProjectsService.Application.Models.ProjectMember(_projectId, Guid.NewGuid(), _personaRoleId, DateTimeOffset.UtcNow)).ToList();
        var sut = CreateSut();

        await Assert.ThrowsAsync<ProjectNotFoundException>(() => sut.ListMembersPageAsync(_projectId, 1, 25));

        Assert.Empty(_store.PageRequests);
        Assert.Equal(0, _store.FullListCalls);
    }

    /// <summary>ListMembersAsync throws ProjectNotFoundException when the target project is not visible to the ambient tenant (nonexistent or belonging to a different tenant).</summary>
    [Fact]
    public async Task ListMembersAsync_ProjectNotVisibleToTenant_ThrowsProjectNotFoundException()
    {
        _store.ProjectExists = false;
        var sut = CreateSut();

        await Assert.ThrowsAsync<ProjectNotFoundException>(() => sut.ListMembersAsync(_projectId));
    }
}
