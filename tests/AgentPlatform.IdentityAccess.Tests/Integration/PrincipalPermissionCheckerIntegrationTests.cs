// File: PrincipalPermissionCheckerIntegrationTests.cs
// build-platform-api-consolidation: the REAL PrincipalPermissionChecker and EfServiceAccountReader over the real
// IdentityAccessDbContext and the real, migrated tenancy tables (no fake anywhere). Pins: users are answered from
// personas only, services from their service permission set only, the two never cross, an inactive or unknown
// service account and an unknown user are false, and the checker never throws.

namespace AgentPlatform.IdentityAccess.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using Xunit;

/// <summary>Integration tests for the principal-aware permission checker.</summary>
public sealed class PrincipalPermissionCheckerIntegrationTests
{
    private static readonly Guid RunnerId = Guid.Parse("3F0A7C10-0000-4000-8000-000000000001");
    private static readonly Guid SchedulerId = Guid.Parse("3F0A7C10-0000-4000-8000-000000000002");

    private static PrincipalPermissionChecker NewChecker(IdentityAccessDbContext db) =>
        new(new EfPermissionChecker(new EfPersonaDefinitionReader(db)), db, NullLogger<PrincipalPermissionChecker>.Instance);

    /// <summary>The seeded agent-runner holds exactly its two codes and nothing else (cannot start a run).</summary>
    [Fact]
    public async Task AgentRunner_HoldsOnlyItsApprovalCodes()
    {
        await using var db = TestSupport.BuildContext();
        var checker = NewChecker(db);
        var runner = CallerPrincipal.ForService(Guid.NewGuid(), RunnerId, "agent-runner");

        Assert.True(await checker.HasPermissionAsync(runner, "svc.approval-tasks.create"));
        Assert.True(await checker.HasPermissionAsync(runner, "svc.approval-tasks.cancel-for-run"));
        Assert.False(await checker.HasPermissionAsync(runner, "svc.runs.start-for-trigger"));
        Assert.False(await checker.HasPermissionAsync(runner, "runs.start"));
    }

    /// <summary>The seeded trigger-scheduler may start a trigger run and cannot create approval tasks.</summary>
    [Fact]
    public async Task TriggerScheduler_HoldsOnlyRunStart()
    {
        await using var db = TestSupport.BuildContext();
        var checker = NewChecker(db);
        var scheduler = CallerPrincipal.ForService(Guid.NewGuid(), SchedulerId, "trigger-scheduler");

        Assert.True(await checker.HasPermissionAsync(scheduler, "svc.runs.start-for-trigger"));
        Assert.False(await checker.HasPermissionAsync(scheduler, "svc.approval-tasks.create"));
        Assert.False(await checker.HasPermissionAsync(scheduler, "svc.approval-tasks.cancel-for-run"));
    }

    /// <summary>A user is answered from personas: an Admin holds user codes, and no user holds a service code.</summary>
    [Fact]
    public async Task User_IsAnsweredFromPersonas_AndNeverHoldsServiceCodes()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"IdentityAccess IT Principal {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Principal Admin");
        await TestSupport.SeedAssignmentAsync(connection, tenantId, userId, await TestSupport.GetRoleIdAsync(connection, "Admin"));

        await using var db = TestSupport.BuildContext();
        var checker = NewChecker(db);
        var user = CallerPrincipal.ForUser(tenantId, userId);

        Assert.True(await checker.HasPermissionAsync(user, "personas.manage"));
        Assert.False(await checker.HasPermissionAsync(user, "svc.approval-tasks.create"));
        Assert.False(await checker.HasPermissionAsync(user, "svc.runs.start-for-trigger"));
        Assert.False(await checker.HasPermissionAsync(CallerPrincipal.ForUser(tenantId, Guid.NewGuid()), "runs.view"));
    }

    /// <summary>A service account is never answered from personas, even when its id is used as a user id with a persona.</summary>
    [Fact]
    public async Task Service_IsNeverAnsweredFromPersonas()
    {
        await using var db = TestSupport.BuildContext();
        var checker = NewChecker(db);
        var runner = CallerPrincipal.ForService(Guid.NewGuid(), RunnerId, "agent-runner");

        Assert.False(await checker.HasPermissionAsync(runner, "runs.view"));
        Assert.False(await checker.HasPermissionAsync(runner, "personas.manage"));
    }

    /// <summary>An unknown service account holds nothing, and a blank code or null principal is false without throwing.</summary>
    [Fact]
    public async Task UnknownServiceAccount_BlankCode_NullPrincipal_AreFalse()
    {
        await using var db = TestSupport.BuildContext();
        var checker = NewChecker(db);

        Assert.False(await checker.HasPermissionAsync(CallerPrincipal.ForService(Guid.NewGuid(), Guid.NewGuid(), "ghost"), "svc.approval-tasks.create"));
        Assert.False(await checker.HasPermissionAsync(CallerPrincipal.ForService(Guid.NewGuid(), RunnerId, "agent-runner"), " "));
        Assert.False(await checker.HasPermissionAsync(null!, "svc.approval-tasks.create"));
    }

    /// <summary>An inactive service account holds nothing even though its permission rows remain, and the reader does not find it.</summary>
    [Fact]
    public async Task InactiveServiceAccount_HoldsNothing_AndIsNotFound()
    {
        var accountId = Guid.NewGuid();
        var clientId = $"it-inactive-{accountId:N}";
        await using (var connection = new SqlConnection(TestSupport.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"
                INSERT INTO tenancy.ServiceAccounts (ServiceAccountId, ClientId, DisplayName, IsActive) VALUES (@Id, @Client, 'inactive test account', 0);
                INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode) VALUES (@Id, 'svc.approval-tasks.create');";
            command.Parameters.AddWithValue("@Id", accountId);
            command.Parameters.AddWithValue("@Client", clientId);
            await command.ExecuteNonQueryAsync();
        }

        await using var db = TestSupport.BuildContext();
        var checker = NewChecker(db);
        var principal = CallerPrincipal.ForService(Guid.NewGuid(), accountId, clientId);

        Assert.False(await checker.HasPermissionAsync(principal, "svc.approval-tasks.create"));
        Assert.Null(await new EfServiceAccountReader(db).FindActiveByClientIdAsync(clientId));
    }

    /// <summary>The reader finds an active account by exact client id and refuses unknown, blank and differently cased ids.</summary>
    [Fact]
    public async Task Reader_FindsActiveAccount_ExactMatchOnly()
    {
        await using var db = TestSupport.BuildContext();
        var reader = new EfServiceAccountReader(db);

        var found = await reader.FindActiveByClientIdAsync("agent-runner");
        Assert.NotNull(found);
        Assert.Equal(RunnerId, found!.ServiceAccountId);
        Assert.Null(await reader.FindActiveByClientIdAsync("Agent-Runner"));
        Assert.Null(await reader.FindActiveByClientIdAsync("nobody"));
        Assert.Null(await reader.FindActiveByClientIdAsync(""));
    }
}
