// File: LastAdminGuardIntegrationTests.cs
// Real-database proof of this chunk's own Definition of Done: "Last-Admin guard tested directly:
// revoking the sole Admin-persona assignment in a tenant is rejected with a named exception;
// revoking one of two is allowed." These tests exercise the REAL EfPersonaAssignmentStore against
// the real tenancy.TenantUserRoles table - including a genuine concurrency proof of the
// UPDLOCK/HOLDLOCK discipline EfPersonaAssignmentStore.cs's own header documents, using two
// independent SqlConnections (two separate DbContexts), not two calls on the same context, so the
// two RevokeAsync calls can genuinely interleave at the database level the way two different
// concurrent requests would.

namespace AgentPlatform.IdentityAccess.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using Xunit;

public sealed class LastAdminGuardIntegrationTests
{
    [Fact]
    public async Task RevokeAsync_SoleRemainingAdmin_IsRejected_AndTheRowIsNotRemoved()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT LastAdmin Sole {Guid.NewGuid():N}");
        var soleAdminId = await TestSupport.SeedUserAsync(connection, tenantId, "Sole Admin");
        var adminRoleId = await TestSupport.GetRoleIdAsync(connection, "Admin");
        await TestSupport.SeedAssignmentAsync(connection, tenantId, soleAdminId, adminRoleId);

        await using var db = TestSupport.BuildContext();
        var store = new EfPersonaAssignmentStore(db);

        var outcome = await store.RevokeAsync(tenantId, soleAdminId, adminRoleId);

        Assert.Equal(PersonaRevokeOutcome.RejectedLastAdminGuard, outcome);
        Assert.Equal(1, await TestSupport.CountAssignmentsAsync(connection, tenantId, adminRoleId));
    }

    [Fact]
    public async Task RevokeAsync_OneOfTwoAdmins_IsAllowed_AndOnlyThatRowIsRemoved()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT LastAdmin TwoAdmins {Guid.NewGuid():N}");
        var firstAdminId = await TestSupport.SeedUserAsync(connection, tenantId, "First Admin");
        var secondAdminId = await TestSupport.SeedUserAsync(connection, tenantId, "Second Admin");
        var adminRoleId = await TestSupport.GetRoleIdAsync(connection, "Admin");
        await TestSupport.SeedAssignmentAsync(connection, tenantId, firstAdminId, adminRoleId);
        await TestSupport.SeedAssignmentAsync(connection, tenantId, secondAdminId, adminRoleId);

        await using var db = TestSupport.BuildContext();
        var store = new EfPersonaAssignmentStore(db);

        var outcome = await store.RevokeAsync(tenantId, firstAdminId, adminRoleId);

        Assert.Equal(PersonaRevokeOutcome.Revoked, outcome);
        Assert.Equal(1, await TestSupport.CountAssignmentsAsync(connection, tenantId, adminRoleId));

        await using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = "SELECT UserId FROM tenancy.TenantUserRoles WHERE TenantId = @TenantId AND RoleId = @RoleId;";
        verifyCommand.Parameters.AddWithValue("@TenantId", tenantId);
        verifyCommand.Parameters.AddWithValue("@RoleId", adminRoleId);
        var remainingAdminId = (Guid)(await verifyCommand.ExecuteScalarAsync())!;
        Assert.Equal(secondAdminId, remainingAdminId);
    }

    [Fact]
    public async Task RevokeAsync_NonAdminRole_NoGuardApplied_SoleAssignmentIsStillRemovable()
    {
        // The Last-Admin guard is keyed on the literal role name "Admin" only - a tenant's sole
        // Viewer (or any other non-Admin persona) is freely revocable, proving the guard is not an
        // accident of the generic revoke path applying to every persona.
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT LastAdmin NonAdmin {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Sole Viewer");
        var viewerRoleId = await TestSupport.GetRoleIdAsync(connection, "Viewer");
        await TestSupport.SeedAssignmentAsync(connection, tenantId, userId, viewerRoleId);

        await using var db = TestSupport.BuildContext();
        var store = new EfPersonaAssignmentStore(db);

        var outcome = await store.RevokeAsync(tenantId, userId, viewerRoleId);

        Assert.Equal(PersonaRevokeOutcome.Revoked, outcome);
        Assert.Equal(0, await TestSupport.CountAssignmentsAsync(connection, tenantId, viewerRoleId));
    }

    [Fact]
    public async Task RevokeAsync_RoleNotCurrentlyAssigned_IsIdempotent_ReturnsNotAssigned()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT LastAdmin NotAssigned {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "No Roles");
        var approverRoleId = await TestSupport.GetRoleIdAsync(connection, "Approver");

        await using var db = TestSupport.BuildContext();
        var store = new EfPersonaAssignmentStore(db);

        var outcome = await store.RevokeAsync(tenantId, userId, approverRoleId);

        Assert.Equal(PersonaRevokeOutcome.NotAssigned, outcome);
    }

    [Fact]
    public async Task AssignAsync_CalledTwiceForTheSameTriple_IsIdempotent_OnlyOneRowExists()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT Assign Idempotent {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Assign Twice");
        var authorRoleId = await TestSupport.GetRoleIdAsync(connection, "Author");

        await using var db = TestSupport.BuildContext();
        var store = new EfPersonaAssignmentStore(db);

        await store.AssignAsync(tenantId, userId, authorRoleId);
        await store.AssignAsync(tenantId, userId, authorRoleId);

        Assert.Equal(1, await TestSupport.CountAssignmentsAsync(connection, tenantId, authorRoleId));
    }

    [Fact]
    public async Task RevokeAsync_ConcurrentRevokeOfBothAdmins_OnlyOneSucceeds_OneAdminAlwaysRemains()
    {
        // The real concurrency proof: two independent connections/DbContexts (standing in for two
        // genuinely concurrent requests) racing to revoke the two different Admins for the SAME
        // tenant at the same time. EfPersonaAssignmentStore.cs's own header documents why this
        // cannot leave zero Admins - this test proves it empirically, not just by code inspection.
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT LastAdmin Concurrent {Guid.NewGuid():N}");
        var firstAdminId = await TestSupport.SeedUserAsync(connection, tenantId, "Concurrent Admin One");
        var secondAdminId = await TestSupport.SeedUserAsync(connection, tenantId, "Concurrent Admin Two");
        var adminRoleId = await TestSupport.GetRoleIdAsync(connection, "Admin");
        await TestSupport.SeedAssignmentAsync(connection, tenantId, firstAdminId, adminRoleId);
        await TestSupport.SeedAssignmentAsync(connection, tenantId, secondAdminId, adminRoleId);

        await using var firstDb = TestSupport.BuildContext();
        await using var secondDb = TestSupport.BuildContext();
        var firstStore = new EfPersonaAssignmentStore(firstDb);
        var secondStore = new EfPersonaAssignmentStore(secondDb);

        var firstTask = firstStore.RevokeAsync(tenantId, firstAdminId, adminRoleId);
        var secondTask = secondStore.RevokeAsync(tenantId, secondAdminId, adminRoleId);

        var outcomes = await Task.WhenAll(firstTask, secondTask);

        // Exactly one call revoked, exactly one was rejected by the guard - never both revoked
        // (which would leave zero Admins) and never both rejected (the guard only fires when
        // revoking WOULD leave zero - with two Admins present, at least one revoke must succeed).
        Assert.Contains(PersonaRevokeOutcome.Revoked, outcomes);
        Assert.Contains(PersonaRevokeOutcome.RejectedLastAdminGuard, outcomes);
        Assert.Equal(1, await TestSupport.CountAssignmentsAsync(connection, tenantId, adminRoleId));
    }
}
