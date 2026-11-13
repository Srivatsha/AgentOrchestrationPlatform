// File: ProjectServiceTests.cs
// Unit tests for the concrete ProjectService, isolated from EF Core via FakeProjectStore -
// mirroring build-approvals-hitl's ApprovalTaskServiceTests.cs precedent.

namespace AgentPlatform.ProjectsService.Tests.Services;

using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Application.Services;
using AgentPlatform.ProjectsService.Domain.Exceptions;
using AgentPlatform.ProjectsService.Tests.Fakes;

using Xunit;

/// <summary>Unit tests for the concrete <see cref="ProjectService"/>, isolated from EF Core via <see cref="FakeProjectStore"/>.</summary>
public sealed class ProjectServiceTests
{
    private readonly FakeProjectStore _store = new();
    private readonly FakePermissionChecker _permissionChecker = new() { GrantAll = true };
    private readonly FakeProjectAccessPolicy _access = new();
    private readonly Guid _tenantId = Guid.NewGuid();
    private readonly Guid _callerId = Guid.NewGuid();
    private readonly DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Builds a <see cref="ProjectService"/> wired to this test's fakes/fixed accessors/deterministic clock. Defaults to an authorized caller (<see cref="FakePermissionChecker.GrantAll"/> true) - the authorization-denial tests below override this per-test.</summary>
    private ProjectService CreateSut() => new(
        _store,
        _permissionChecker,
        _access,
        new FixedTenantContextAccessor(_tenantId),
        new FixedCallerContextAccessor(_callerId),
        new ManualTimeProvider(_now),
        NullLogger<ProjectService>.Instance);

    /// <summary>CreateAsync reads TenantId/CreatedBy from the ambient tenant/caller accessors, not from any explicit parameter - the fixed interface method carries neither.</summary>
    [Fact]
    public async Task CreateAsync_ReadsTenantAndCallerFromAmbientAccessors_NotFromParameters()
    {
        var sut = CreateSut();

        var projectId = await sut.CreateAsync("Invoice Automation", "desc");

        var inserted = Assert.Single(_store.Inserted);
        Assert.Equal(projectId, inserted.ProjectId.Value);
        Assert.Equal(_tenantId, inserted.TenantId);
        Assert.Equal(_callerId, inserted.CreatedBy);
        Assert.Equal("Invoice Automation", inserted.Name);
        Assert.Equal("desc", inserted.Description);
        Assert.Equal(_now, inserted.CreatedAt);
    }

    /// <summary>When the store reports Archived, ArchiveAsync completes without throwing, having forwarded the requested ProjectId to the store.</summary>
    [Fact]
    public async Task ArchiveAsync_StoreReportsArchived_CompletesWithoutThrowing()
    {
        _store.ArchiveOutcomeToReturn = ProjectArchiveOutcome.Archived;
        var sut = CreateSut();
        var projectId = Guid.NewGuid();

        await sut.ArchiveAsync(projectId);

        Assert.Equal(projectId, _store.LastArchiveRequestedProjectId);
    }

    /// <summary>When the store reports AlreadyArchived, ArchiveAsync treats it as a success - archiving is idempotent, not a double-fault.</summary>
    [Fact]
    public async Task ArchiveAsync_StoreReportsAlreadyArchived_IsIdempotent_DoesNotThrow()
    {
        _store.ArchiveOutcomeToReturn = ProjectArchiveOutcome.AlreadyArchived;
        var sut = CreateSut();

        await sut.ArchiveAsync(Guid.NewGuid());

        // No exception thrown - archiving twice is a success, not a double-fault.
    }

    /// <summary>When the store reports NotFound, ArchiveAsync throws ProjectNotFoundException carrying the requested ProjectId.</summary>
    [Fact]
    public async Task ArchiveAsync_StoreReportsNotFound_ThrowsProjectNotFoundException()
    {
        _store.ArchiveOutcomeToReturn = ProjectArchiveOutcome.NotFound;
        var sut = CreateSut();
        var projectId = Guid.NewGuid();

        var ex = await Assert.ThrowsAsync<ProjectNotFoundException>(() => sut.ArchiveAsync(projectId));
        Assert.Equal(projectId, ex.ProjectId);
    }

    /// <summary>Post-completion escalation E1: a caller lacking projects.manage is rejected before the store is ever touched - no row is inserted.</summary>
    [Fact]
    public async Task CreateAsync_CallerLacksProjectsManage_ThrowsProjectAuthorizationException_AndInsertsNothing()
    {
        _permissionChecker.GrantAll = false;
        var sut = CreateSut();

        await Assert.ThrowsAsync<ProjectAuthorizationException>(() => sut.CreateAsync("Should Never Exist", null));

        Assert.Empty(_store.Inserted);
        Assert.Contains((_tenantId, _callerId, "projects.manage"), _permissionChecker.Checks);
    }

    /// <summary>Post-completion escalation E1: a caller lacking projects.manage is rejected before ArchiveAsync ever calls the store.</summary>
    [Fact]
    public async Task ArchiveAsync_CallerLacksProjectsManage_ThrowsProjectAuthorizationException_AndNeverCallsTheStore()
    {
        _permissionChecker.GrantAll = false;
        var sut = CreateSut();

        await Assert.ThrowsAsync<ProjectAuthorizationException>(() => sut.ArchiveAsync(Guid.NewGuid()));

        Assert.Null(_store.LastArchiveRequestedProjectId);
    }

    /// <summary>Added 2026-11-01 (Edit Project UX gap). When the store reports Updated, UpdateAsync completes without throwing, having forwarded the requested (ProjectId, Name, Description) to the store.</summary>
    [Fact]
    public async Task UpdateAsync_StoreReportsUpdated_CompletesWithoutThrowing_AndForwardsRequestToTheStore()
    {
        _store.UpdateOutcomeToReturn = ProjectUpdateOutcome.Updated;
        var sut = CreateSut();
        var projectId = Guid.NewGuid();

        await sut.UpdateAsync(projectId, "Renamed Project", "New description");

        Assert.Equal((projectId, "Renamed Project", "New description"), _store.LastUpdateRequest);
    }

    /// <summary>Added 2026-11-01 (Edit Project UX gap). When the store reports NotFound, UpdateAsync throws ProjectNotFoundException carrying the requested ProjectId.</summary>
    [Fact]
    public async Task UpdateAsync_StoreReportsNotFound_ThrowsProjectNotFoundException()
    {
        _store.UpdateOutcomeToReturn = ProjectUpdateOutcome.NotFound;
        var sut = CreateSut();
        var projectId = Guid.NewGuid();

        var ex = await Assert.ThrowsAsync<ProjectNotFoundException>(() => sut.UpdateAsync(projectId, "Doesn't Matter", null));
        Assert.Equal(projectId, ex.ProjectId);
    }

    /// <summary>Added 2026-11-01 (Edit Project UX gap). A caller lacking projects.manage is rejected before UpdateAsync ever calls the store - mirrors CreateAsync/ArchiveAsync's identical gate.</summary>
    [Fact]
    public async Task UpdateAsync_CallerLacksProjectsManage_ThrowsProjectAuthorizationException_AndNeverCallsTheStore()
    {
        _permissionChecker.GrantAll = false;
        var sut = CreateSut();

        await Assert.ThrowsAsync<ProjectAuthorizationException>(() => sut.UpdateAsync(Guid.NewGuid(), "Should Never Apply", null));

        Assert.Null(_store.LastUpdateRequest);
    }

    /// <summary>Added 2026-11-01 (Edit Project UX gap). A blank name is rejected before the store is ever touched - mirrors Project.Create's own non-blank-name rule, since UpdateAsync never routes through that constructor.</summary>
    [Fact]
    public async Task UpdateAsync_BlankName_ThrowsArgumentException_AndNeverCallsTheStore()
    {
        var sut = CreateSut();

        await Assert.ThrowsAsync<ArgumentException>(() => sut.UpdateAsync(Guid.NewGuid(), "   ", null));

        Assert.Null(_store.LastUpdateRequest);
    }

    /// <summary>Deterministic <see cref="TimeProvider"/> fixed to a single instant, for assertions on CreatedAt.</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _fixedNow;

        /// <summary>Creates the provider, fixing every subsequent <see cref="GetUtcNow"/> call to <paramref name="fixedNow"/>.</summary>
        /// <param name="fixedNow">The instant this provider always reports.</param>
        public ManualTimeProvider(DateTimeOffset fixedNow) => _fixedNow = fixedNow;

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => _fixedNow;
    }
}
