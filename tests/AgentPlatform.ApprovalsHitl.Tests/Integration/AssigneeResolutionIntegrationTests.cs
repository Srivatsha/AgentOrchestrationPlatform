// File: AssigneeResolutionIntegrationTests.cs
// Real-database proof of EfAssigneeResolutionService against the actual tenancy.Users/
// tenancy.TenantUserRoles/tenancy.Roles schema (data-model-specification.md) - including the real,
// pre-seeded Roles rows (Admin/Approver/Author/Viewer) build-data-model-migrations' own --seed
// fixtures already applied, confirmed live on .\SRI/the test database before this suite runs.
//
// Seeding uses a shared IClassFixture, not per-class IAsyncLifetime - see
// ApprovalTaskStoreIntegrationTests.cs's header for why (xUnit's one-instance-per-[Fact] behavior
// would otherwise mean 4 independent seed round-trips instead of 1).

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using Xunit;

/// <summary>Seeds, once per test run, a tenant with one "Approver"-role user and one non-approver, plus a second, unrelated tenant.</summary>
public sealed class AssigneeResolutionIntegrationFixture : IAsyncLifetime
{
    /// <summary>The tenant every "positive" resolution test runs against.</summary>
    public Guid TenantId { get; private set; }

    /// <summary>A second, unrelated tenant - proves role membership is genuinely per-tenant.</summary>
    public Guid OtherTenantId { get; private set; }

    /// <summary>A real user holding the real "Approver" role in <see cref="TenantId"/>.</summary>
    public Guid ApproverUserId { get; private set; }

    /// <summary>A real user in <see cref="TenantId"/> who does NOT hold the "Approver" role.</summary>
    public Guid NonApproverUserId { get; private set; }

    private IAsyncDisposable _hold = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _hold = await TestSupport.HoldTenantsAsync(withOther: true);
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        TenantId = await TestSupport.SeedTenantAsync(connection, "AssigneeRes");
        OtherTenantId = await TestSupport.SeedOtherTenantAsync(connection);

        ApproverUserId = await TestSupport.SeedUserAsync(connection, TenantId, "Real Approver");
        await TestSupport.GrantRoleAsync(connection, TenantId, ApproverUserId, "Approver");

        NonApproverUserId = await TestSupport.SeedUserAsync(connection, TenantId, "Real Non-Approver");
    }

    /// <summary>Releases the tenant hold (its reset removes the persona grant made here).</summary>
    public async Task DisposeAsync() => await _hold.DisposeAsync();
}

/// <summary>Real-database tests for <see cref="EfAssigneeResolutionService"/>.</summary>
public sealed class AssigneeResolutionIntegrationTests : IClassFixture<AssigneeResolutionIntegrationFixture>
{
    private readonly AssigneeResolutionIntegrationFixture _fixture;

    /// <summary>Creates the test class, receiving the once-per-run seeded fixture from xUnit.</summary>
    public AssigneeResolutionIntegrationTests(AssigneeResolutionIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>A "role:Approver" rule resolves to exactly the real user holding that role in that tenant, with real contact details.</summary>
    [Fact]
    public async Task ResolveAsync_RoleRule_ReturnsRealUsersHoldingThatRoleInTenant()
    {
        await using var db = TestSupport.BuildTenantScopedContext(_fixture.TenantId);
        var service = new EfAssigneeResolutionService(db);

        var resolved = await service.ResolveAsync(AssigneeRule.Role("Approver"), _fixture.TenantId, CancellationToken.None);

        var match = Assert.Single(resolved);
        Assert.Equal(_fixture.ApproverUserId, match.UserId.Value);
        Assert.Equal("fixed-settings-approver@test.agentplatform.local", match.Email); // the fixed user's real address (FixedTestData.sql: fixed-<slug>@test.agentplatform.local)
    }

    /// <summary>A "role:Approver" rule scoped to a DIFFERENT tenant (that the same user is not a member of) resolves to nobody - role membership is genuinely per-tenant, not global.</summary>
    [Fact]
    public async Task ResolveAsync_RoleRule_ScopedToUnrelatedTenant_ResolvesToNobody()
    {
        await using var db = TestSupport.BuildTenantScopedContext(_fixture.OtherTenantId);
        var service = new EfAssigneeResolutionService(db);

        var resolved = await service.ResolveAsync(AssigneeRule.Role("Approver"), _fixture.OtherTenantId, CancellationToken.None);

        Assert.Empty(resolved);
    }

    /// <summary>A "user:&lt;guid&gt;" rule resolves to exactly that user.</summary>
    [Fact]
    public async Task ResolveAsync_UserRule_ReturnsThatSpecificUser()
    {
        await using var db = TestSupport.BuildTenantScopedContext(_fixture.TenantId);
        var service = new EfAssigneeResolutionService(db);

        var resolved = await service.ResolveAsync(AssigneeRule.ForUser(new UserId(_fixture.NonApproverUserId)), _fixture.TenantId, CancellationToken.None);

        var match = Assert.Single(resolved);
        Assert.Equal(_fixture.NonApproverUserId, match.UserId.Value);
    }

    /// <summary>IsMemberAsync correctly distinguishes the role holder from a real user who is NOT a member of that role.</summary>
    [Fact]
    public async Task IsMemberAsync_DistinguishesRoleHolderFromNonHolder()
    {
        await using var db = TestSupport.BuildTenantScopedContext(_fixture.TenantId);
        var service = new EfAssigneeResolutionService(db);
        var rule = AssigneeRule.Role("Approver");

        Assert.True(await service.IsMemberAsync(rule, _fixture.TenantId, new UserId(_fixture.ApproverUserId), CancellationToken.None));
        Assert.False(await service.IsMemberAsync(rule, _fixture.TenantId, new UserId(_fixture.NonApproverUserId), CancellationToken.None));
    }
}
