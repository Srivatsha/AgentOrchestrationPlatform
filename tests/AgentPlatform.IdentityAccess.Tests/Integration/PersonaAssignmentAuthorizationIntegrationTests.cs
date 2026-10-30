// File: PersonaAssignmentAuthorizationIntegrationTests.cs
// Real-database proof of component-technical-specification.md §18's Security checklist:
// "AssignAsync/RevokeAsync themselves require the caller to hold personas.manage - checked through
// IPermissionChecker itself, so persona management is self-hosting rather than exempt from its own
// model" - this chunk's own Definition of Done: "AssignAsync/RevokeAsync reject an unauthorized
// caller server-side, proven with a real unauthorized-caller test."
//
// UNLIKE build-projects-service's own analogous test (which had to fake IPermissionChecker, since
// its canonical implementation didn't exist yet), this test composes the ENTIRE real stack: the real
// EfPersonaAssignmentStore, the real EfPersonaDefinitionReader, the real EfPermissionChecker, and the
// real PersonaAssignmentService, all against the real, DbUp-migrated tables - proving persona
// management is genuinely self-hosting, not just documented as such.

namespace AgentPlatform.IdentityAccess.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.IdentityAccess.Application.Services;
using AgentPlatform.IdentityAccess.Domain.Exceptions;
using AgentPlatform.IdentityAccess.Infrastructure.Persistence;
using AgentPlatform.IdentityAccess.Tests.Fakes;

using Xunit;

public sealed class PersonaAssignmentAuthorizationIntegrationTests
{
    [Fact]
    public async Task AssignAsync_CallerWithoutPersonasManage_IsRejectedServerSide_AndNoRowIsPersisted()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT AssignAuthz Unauthorized {Guid.NewGuid():N}");
        var unauthorizedCallerId = await TestSupport.SeedUserAsync(connection, tenantId, "Viewer-Only Caller");
        var targetUserId = await TestSupport.SeedUserAsync(connection, tenantId, "Target User");
        var viewerRoleId = await TestSupport.GetRoleIdAsync(connection, "Viewer");
        var approverRoleId = await TestSupport.GetRoleIdAsync(connection, "Approver");

        // The caller holds Viewer only - no personas.manage anywhere in that persona's grant set.
        await TestSupport.SeedAssignmentAsync(connection, tenantId, unauthorizedCallerId, viewerRoleId);

        var service = BuildRealService(unauthorizedCallerId, out var db);
        await using var _ = db;

        await Assert.ThrowsAsync<PersonaAuthorizationException>(
            () => service.AssignAsync(tenantId, targetUserId, approverRoleId));

        Assert.Equal(0, await TestSupport.CountAssignmentsAsync(connection, tenantId, approverRoleId));
    }

    [Fact]
    public async Task AssignAsync_CallerWithAdminPersona_IsAuthorized_AndPersistsARealRow()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT AssignAuthz Authorized {Guid.NewGuid():N}");
        var authorizedCallerId = await TestSupport.SeedUserAsync(connection, tenantId, "Admin Caller");
        var targetUserId = await TestSupport.SeedUserAsync(connection, tenantId, "Target User");
        var adminRoleId = await TestSupport.GetRoleIdAsync(connection, "Admin");
        var approverRoleId = await TestSupport.GetRoleIdAsync(connection, "Approver");

        // Admin grants personas.manage per the reconciled table in
        // 0015_IdentityAccess_PermissionsAndRolePermissions.sql.
        await TestSupport.SeedAssignmentAsync(connection, tenantId, authorizedCallerId, adminRoleId);

        var service = BuildRealService(authorizedCallerId, out var db);
        await using var _ = db;

        await service.AssignAsync(tenantId, targetUserId, approverRoleId);

        Assert.Equal(1, await TestSupport.CountAssignmentsAsync(connection, tenantId, approverRoleId));
    }

    [Fact]
    public async Task RevokeAsync_CallerWithoutPersonasManage_IsRejectedServerSide_AndNoRowIsRemoved()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT RevokeAuthz Unauthorized {Guid.NewGuid():N}");
        var unauthorizedCallerId = await TestSupport.SeedUserAsync(connection, tenantId, "Viewer-Only Caller");
        var targetUserId = await TestSupport.SeedUserAsync(connection, tenantId, "Target User");
        var viewerRoleId = await TestSupport.GetRoleIdAsync(connection, "Viewer");
        var approverRoleId = await TestSupport.GetRoleIdAsync(connection, "Approver");

        await TestSupport.SeedAssignmentAsync(connection, tenantId, unauthorizedCallerId, viewerRoleId);
        await TestSupport.SeedAssignmentAsync(connection, tenantId, targetUserId, approverRoleId);

        var service = BuildRealService(unauthorizedCallerId, out var db);
        await using var _ = db;

        await Assert.ThrowsAsync<PersonaAuthorizationException>(
            () => service.RevokeAsync(tenantId, targetUserId, approverRoleId));

        Assert.Equal(1, await TestSupport.CountAssignmentsAsync(connection, tenantId, approverRoleId));
    }

    /// <summary>Composes the REAL stack (EfPersonaAssignmentStore, EfPersonaDefinitionReader,
    /// EfPermissionChecker, PersonaAssignmentService) - no fake anywhere - with the given caller
    /// fixed as the ambient actor.</summary>
    private static PersonaAssignmentService BuildRealService(Guid callerId, out IdentityAccessDbContext db)
    {
        db = TestSupport.BuildContext();
        var definitionReader = new EfPersonaDefinitionReader(db);
        var assignmentStore = new EfPersonaAssignmentStore(db);
        var permissionChecker = new EfPermissionChecker(definitionReader);

        return new PersonaAssignmentService(
            assignmentStore,
            definitionReader,
            permissionChecker,
            new FixedCallerContextAccessor(callerId),
            NullLogger<PersonaAssignmentService>.Instance);
    }
}
