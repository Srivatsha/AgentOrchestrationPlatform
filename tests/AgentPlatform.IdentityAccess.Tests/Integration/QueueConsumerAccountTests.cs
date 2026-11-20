// File: QueueConsumerAccountTests.cs
// Migration 0060 (build-queue-consumer): the queue-consumer service account is seeded with its fixed id, active, and holds exactly svc.queues.consume,
// svc.runs.start-for-trigger and svc.intake.grant-artifacts (the email attachment grant of queue-started runs; no other account holds it, and the Platform API role can neither
// update nor delete a grant row); the REAL principal-aware checker answers true for those and false for everything else (it cannot create approval tasks, it holds no persona
// permission), and a USER principal that happens to carry the account's id is never granted a svc. code (the two sets never cross). The runtime login (app_role) cannot
// write the service tables, so the account cannot be widened from the running API (0041). Read-only against the migrated test database.

namespace AgentPlatform.IdentityAccess.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using Xunit;

/// <summary>Tests of the seeded queue-consumer service account.</summary>
public sealed class QueueConsumerAccountTests
{
    private static readonly Guid ConsumerId = Guid.Parse("3F0A7C10-0000-4000-8000-000000000003");

    private static PrincipalPermissionChecker NewChecker(IdentityAccessDbContext db) =>
        new(new EfPermissionChecker(new EfPersonaDefinitionReader(db)), db, NullLogger<PrincipalPermissionChecker>.Instance);

    private static async Task<List<string>> QueryAsync(string sql)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(i => reader.GetValue(i).ToString())));
        }

        return rows;
    }

    /// <summary>The account exists, is active, and is not a user (no persona can ever be assigned to it).</summary>
    [Fact]
    public async Task Account_IsSeeded_Active_AndIsNotAUser()
    {
        Assert.Equal(new[] { $"{ConsumerId}|queue-consumer|True" }, await QueryAsync("SELECT ServiceAccountId, ClientId, IsActive FROM tenancy.ServiceAccounts WHERE ClientId = 'queue-consumer';"));
        Assert.Empty(await QueryAsync($"SELECT UserId FROM tenancy.Users WHERE UserId = '{ConsumerId}';"));
    }

    /// <summary>The account holds exactly its three service permissions.</summary>
    [Fact]
    public async Task Account_HoldsExactlyItsThreeServicePermissions()
    {
        var codes = await QueryAsync($"SELECT PermissionCode FROM tenancy.ServiceAccountPermissions WHERE ServiceAccountId = '{ConsumerId}' ORDER BY PermissionCode;");
        Assert.Equal(new[] { "svc.intake.grant-artifacts", "svc.queues.consume", "svc.runs.start-for-trigger" }, codes);
        Assert.All(await QueryAsync("SELECT PermissionCode FROM tenancy.ServicePermissions;"), c => Assert.StartsWith("svc.", c, StringComparison.Ordinal));
    }

    /// <summary>The real checker grants the two codes to the account in any tenant and nothing else; a user carrying the same id gets nothing.</summary>
    [Fact]
    public async Task Checker_GrantsOnlyTheTwoCodes_AndNeverToAUserWithTheSameId()
    {
        await using var db = TestSupport.BuildContext();
        var checker = NewChecker(db);
        var service = CallerPrincipal.ForService(Guid.NewGuid(), ConsumerId, "queue-consumer");

        Assert.True(await checker.HasPermissionAsync(service, "svc.queues.consume"));
        Assert.True(await checker.HasPermissionAsync(service, "svc.runs.start-for-trigger"));
        Assert.True(await checker.HasPermissionAsync(service, "svc.intake.grant-artifacts"));
        Assert.False(await checker.HasPermissionAsync(service, "svc.approval-tasks.create"));
        Assert.False(await checker.HasPermissionAsync(service, "queues.manage"));
        Assert.False(await checker.HasPermissionAsync(CallerPrincipal.ForUser(Guid.NewGuid(), ConsumerId), "svc.queues.consume"));
    }

    /// <summary>The runtime role cannot write the service tables (deny from 0041 covers the new rows).</summary>
    [Fact]
    public async Task RuntimeRole_CannotWriteTheServiceTables()
    {
        var denied = await QueryAsync(@"
            SELECT OBJECT_NAME(major_id) FROM sys.database_permissions
            WHERE grantee_principal_id = DATABASE_PRINCIPAL_ID('app_role') AND state_desc = 'DENY' AND permission_name IN ('INSERT','UPDATE','DELETE')
              AND OBJECT_NAME(major_id) IN ('ServiceAccounts','ServicePermissions','ServiceAccountPermissions')
            GROUP BY OBJECT_NAME(major_id) HAVING COUNT(DISTINCT permission_name) = 3 ORDER BY 1;");
        Assert.Equal(new[] { "ServiceAccountPermissions", "ServiceAccounts", "ServicePermissions" }, denied);
    }

    /// <summary>QC30: svc.intake.grant-artifacts exists and is held by the queue-consumer account ALONE (not the Runner, the trigger scheduler or the email-intake dispatcher).</summary>
    [Fact]
    public async Task GrantArtifactsPermission_IsHeldOnlyByTheQueueConsumer()
    {
        Assert.Equal(new[] { "svc.intake.grant-artifacts" }, await QueryAsync("SELECT PermissionCode FROM tenancy.ServicePermissions WHERE PermissionCode = 'svc.intake.grant-artifacts';"));
        Assert.Equal(new[] { "queue-consumer" }, await QueryAsync("SELECT a.ClientId FROM tenancy.ServiceAccountPermissions p JOIN tenancy.ServiceAccounts a ON a.ServiceAccountId = p.ServiceAccountId WHERE p.PermissionCode = 'svc.intake.grant-artifacts';"));
    }

    /// <summary>QC29: the Platform API's restriction role may not UPDATE or DELETE an artifact grant row (migration 0060; the rows go only by cascade with their message).</summary>
    [Fact]
    public async Task PlatformApiRestrictions_DenyUpdateAndDeleteOnArtifactGrants()
    {
        var denied = await QueryAsync(@"
            SELECT p.permission_name FROM sys.database_permissions p
            WHERE p.major_id = OBJECT_ID(N'intake.MessageArtifactGrants') AND p.grantee_principal_id = DATABASE_PRINCIPAL_ID('platform_api_restrictions') AND p.state_desc = 'DENY'
            ORDER BY 1;");
        Assert.Equal(new[] { "DELETE", "UPDATE" }, denied);
    }
}
