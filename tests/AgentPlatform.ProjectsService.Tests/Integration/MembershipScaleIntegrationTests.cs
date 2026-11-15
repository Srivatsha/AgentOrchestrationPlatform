// File: MembershipScaleIntegrationTests.cs
// build-membership-hardening, "no parameter ceiling": real-database proof that the Projects Service's own membership
// reads cope with a user who is a member of MORE than 2,100 projects (SQL Server's per-command parameter limit is about
// 2,100). EfProjectReader.ListAsync filters by the caller's scope inside the query and must bind the project ids as ONE
// parameter (EF Core 8 sends a captured list as a single OPENJSON parameter); the REAL SqlProjectAccessPolicy reads the
// member and owned project ids with one tenant/user-filtered query. One throwaway tenant: a user in 2,300 projects
// (set-based seed, Project Owner persona) and one project they are not in. Every assertion reads real rows.

using Microsoft.Data.SqlClient;
using Xunit;

using AgentPlatform.ProjectsService.Infrastructure.Persistence;

namespace AgentPlatform.ProjectsService.Tests.Integration;

/// <summary>Projects Service membership reads for a user in more than 2,100 projects; see this file's header.</summary>
public sealed class MembershipScaleIntegrationTests : IAsyncLifetime
{
    private MassMembershipSeed _seed = null!;
    private Guid _user;

    /// <summary>Seeds the tenant and the 2,300 member projects.</summary>
    public async Task InitializeAsync()
    {
        var (seed, users) = await MassMembershipSeed.CreateAsync(TestSupport.ConnectionString, "Project Owner");
        _seed = seed;
        _user = users["Project Owner"];
    }

    /// <summary>Removes the seeded rows.</summary>
    public Task DisposeAsync() => _seed.CleanupAsync(new[] { _user });

    /// <summary>The project list for the member scope (policy scope, then EfProjectReader.ListAsync) returns exactly the 2,300 member projects.</summary>
    [Fact]
    public async Task ProjectList_ForUserIn2300Projects_ReturnsExactlyTheMemberProjects()
    {
        var policy = TestSupport.AccessPolicy(grantAll: false);
        var scope = await policy.GetAccessScopeAsync(_seed.TenantId, _user, CancellationToken.None);
        Assert.False(scope.Unrestricted);
        Assert.Equal(MassMembershipSeed.MemberProjectCount, scope.ProjectIds.Count);

        await using var db = TestSupport.BuildTenantScopedContext(_seed.TenantId);
        var listed = await new EfProjectReader(db).ListAsync(scope, archived: false);

        Assert.Equal(MassMembershipSeed.MemberProjectCount, listed.Count);
        Assert.True(listed.Select(p => p.ProjectId).ToHashSet().SetEquals(_seed.MemberProjectIds));
        Assert.DoesNotContain(listed, p => p.ProjectId == _seed.NonMemberProjectId);
    }

    /// <summary>The single-project checks and the owned-project list stay correct for a user with 2,300 memberships.</summary>
    [Fact]
    public async Task AccessChecks_ForUserIn2300Projects_AreCorrect()
    {
        var policy = TestSupport.AccessPolicy(grantAll: false);
        var ct = CancellationToken.None;

        Assert.True(await policy.CanAccessProjectAsync(_seed.TenantId, _user, _seed.MemberProjectIds[^1], ct));
        Assert.False(await policy.CanAccessProjectAsync(_seed.TenantId, _user, _seed.NonMemberProjectId, ct));
        Assert.True(await policy.CanAdministerProjectAsync(_seed.TenantId, _user, _seed.MemberProjectIds[0], ct));
        Assert.False(await policy.CanAdministerProjectAsync(_seed.TenantId, _user, _seed.NonMemberProjectId, ct));
        Assert.Equal(MassMembershipSeed.MemberProjectCount, (await policy.ListOwnedProjectIdsAsync(_seed.TenantId, _user, ct)).Count);
    }
}
