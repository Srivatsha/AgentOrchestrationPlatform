// File: EfPermissionCheckerIntegrationTests.cs
// architect.md 6a: "IPermissionChecker tested against the real tenancy.RolePermissions table via
// the real implementation, not only a fake substituted in test setup... this interface is the
// platform's new authorization seam, so this is exactly the check that mattered when
// EfPromotionPolicyProvider shipped broken." Every test here composes the REAL EfPermissionChecker
// over the REAL EfPersonaDefinitionReader over the REAL IdentityAccessDbContext against the real,
// DbUp-migrated tenancy.Permissions/RolePermissions/TenantUserRoles tables - no fake, anywhere, in
// this file.

namespace AgentPlatform.IdentityAccess.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using Xunit;

public sealed class EfPermissionCheckerIntegrationTests
{
    [Fact]
    public async Task HasPermissionAsync_AdminPersona_GrantsPersonasManage_True()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT PermChecker Admin {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Admin User");
        var adminRoleId = await TestSupport.GetRoleIdAsync(connection, "Admin");
        await TestSupport.SeedAssignmentAsync(connection, tenantId, userId, adminRoleId);

        await using var db = TestSupport.BuildContext();
        var checker = new EfPermissionChecker(new EfPersonaDefinitionReader(db));

        Assert.True(await checker.HasPermissionAsync(tenantId, userId, "personas.manage"));
        Assert.True(await checker.HasPermissionAsync(tenantId, userId, "runs.start"));
    }

    [Fact]
    public async Task HasPermissionAsync_ViewerPersona_DoesNotGrantRunsStart_False()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT PermChecker Viewer {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Viewer User");
        var viewerRoleId = await TestSupport.GetRoleIdAsync(connection, "Viewer");
        await TestSupport.SeedAssignmentAsync(connection, tenantId, userId, viewerRoleId);

        await using var db = TestSupport.BuildContext();
        var checker = new EfPermissionChecker(new EfPersonaDefinitionReader(db));

        Assert.True(await checker.HasPermissionAsync(tenantId, userId, "runs.view"));
        Assert.False(await checker.HasPermissionAsync(tenantId, userId, "runs.start"));
        Assert.False(await checker.HasPermissionAsync(tenantId, userId, "personas.manage"));
    }

    [Fact]
    public async Task HasPermissionAsync_UnknownUserOrUnknownCode_ReturnsFalse_NeverThrows()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT PermChecker Unknown {Guid.NewGuid():N}");
        var realUserId = await TestSupport.SeedUserAsync(connection, tenantId, "Real User");
        var adminRoleId = await TestSupport.GetRoleIdAsync(connection, "Admin");
        await TestSupport.SeedAssignmentAsync(connection, tenantId, realUserId, adminRoleId);

        await using var db = TestSupport.BuildContext();
        var checker = new EfPermissionChecker(new EfPersonaDefinitionReader(db));

        // Unknown user entirely.
        Assert.False(await checker.HasPermissionAsync(tenantId, Guid.NewGuid(), "runs.view"));

        // Unknown permission code.
        Assert.False(await checker.HasPermissionAsync(tenantId, realUserId, "not.a.real.code"));

        // Unknown tenant.
        Assert.False(await checker.HasPermissionAsync(Guid.NewGuid(), realUserId, "runs.view"));
    }

    [Fact]
    public async Task HasPermissionAsync_CachesWithinOneInstance_ButANewInstanceSeesAFreshAnswer()
    {
        // Proves BOTH halves of component spec §18's checklist in one test: "cacheable per
        // (tenantId, userId) for the lifetime of a single request" (the first checker instance
        // keeps answering `true` even after the grant is revoked out from under it) and "never
        // cross-request" (a brand-new checker instance - standing in for the next request's own
        // DI scope - immediately reflects the real, current state).
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT PermChecker Cache {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Cache User");
        var adminRoleId = await TestSupport.GetRoleIdAsync(connection, "Admin");
        await TestSupport.SeedAssignmentAsync(connection, tenantId, userId, adminRoleId);

        await using var firstRequestDb = TestSupport.BuildContext();
        var firstRequestChecker = new EfPermissionChecker(new EfPersonaDefinitionReader(firstRequestDb));

        Assert.True(await firstRequestChecker.HasPermissionAsync(tenantId, userId, "personas.manage"));

        // Revoke directly via SQL, bypassing this component's own store entirely, so the DB's real
        // state has genuinely changed underneath the already-cached answer.
        await using (var revokeCommand = connection.CreateCommand())
        {
            revokeCommand.CommandText = "DELETE FROM tenancy.TenantUserRoles WHERE TenantId = @TenantId AND UserId = @UserId AND RoleId = @RoleId;";
            revokeCommand.Parameters.AddWithValue("@TenantId", tenantId);
            revokeCommand.Parameters.AddWithValue("@UserId", userId);
            revokeCommand.Parameters.AddWithValue("@RoleId", adminRoleId);
            await revokeCommand.ExecuteNonQueryAsync();
        }

        // Same instance (same simulated request/DI scope): still returns the cached `true`.
        Assert.True(await firstRequestChecker.HasPermissionAsync(tenantId, userId, "personas.manage"));

        // A brand-new instance (simulating the NEXT request's own DI scope, per EfPermissionChecker's
        // own required Scoped registration) sees the real, now-revoked state immediately.
        await using var secondRequestDb = TestSupport.BuildContext();
        var secondRequestChecker = new EfPermissionChecker(new EfPersonaDefinitionReader(secondRequestDb));
        Assert.False(await secondRequestChecker.HasPermissionAsync(tenantId, userId, "personas.manage"));
    }
}
