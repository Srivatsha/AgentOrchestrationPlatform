// File: ServiceAccountsMigrationTests.cs
// Schema tests for migration 0040_Tenancy_ServiceAccounts.sql (build-platform-api-consolidation): the three service
// tables exist, exactly the two seeded accounts hold exactly their least-privilege codes, no permission code is in
// both the user catalogue (tenancy.Permissions) and the service catalogue (tenancy.ServicePermissions), and the
// script is idempotent (it is executed again here and nothing changes). Read-only apart from that re-run.

namespace AgentPlatform.IdentityAccess.Tests.Integration;

using System.Text.RegularExpressions;

using Microsoft.Data.SqlClient;

using Xunit;

/// <summary>Asserts the shape and seed of the service account tables.</summary>
public sealed class ServiceAccountsMigrationTests
{
    private const string RunnerId = "3F0A7C10-0000-4000-8000-000000000001";
    private const string SchedulerId = "3F0A7C10-0000-4000-8000-000000000002";

    private static async Task<List<string>> QueryStringsAsync(string sql)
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

    /// <summary>All three tables exist.</summary>
    [Fact]
    public async Task ServiceTables_Exist()
    {
        var rows = await QueryStringsAsync(
            "SELECT name FROM sys.tables WHERE SCHEMA_NAME(schema_id) = 'tenancy' AND name IN ('ServiceAccounts','ServicePermissions','ServiceAccountPermissions') ORDER BY name;");
        Assert.Equal(new[] { "ServiceAccountPermissions", "ServiceAccounts", "ServicePermissions" }, rows);
    }

    /// <summary>The two seeded accounts exist with their fixed ids and are active.</summary>
    [Fact]
    public async Task SeededAccounts_HaveFixedIds()
    {
        var rows = await QueryStringsAsync(
            "SELECT CONVERT(varchar(36), ServiceAccountId) + '|' + ClientId + '|' + CONVERT(varchar(1), IsActive) FROM tenancy.ServiceAccounts WHERE ClientId IN ('agent-runner','trigger-scheduler') ORDER BY ClientId;");
        Assert.Equal(new[] { $"{RunnerId}|agent-runner|1", $"{SchedulerId}|trigger-scheduler|1" }, rows);
    }

    /// <summary>Each seeded account holds exactly its least-privilege codes.</summary>
    [Fact]
    public async Task SeededAccounts_HoldExactlyTheirCodes()
    {
        var rows = await QueryStringsAsync(
            "SELECT a.ClientId, x.PermissionCode FROM tenancy.ServiceAccountPermissions x JOIN tenancy.ServiceAccounts a ON a.ServiceAccountId = x.ServiceAccountId WHERE a.ClientId IN ('agent-runner','trigger-scheduler') ORDER BY a.ClientId, x.PermissionCode;");
        Assert.Equal(new[]
        {
            "agent-runner|svc.approval-tasks.cancel-for-run",
            "agent-runner|svc.approval-tasks.create",
            // build-connector-credentials (migration 0049): the Runner leases and revokes connector credentials at the Credential Broker; migration 0051 adds the run-less probe lease of a connection test.
            "agent-runner|svc.credentials.lease",
            "agent-runner|svc.credentials.probe",
            "agent-runner|svc.credentials.revoke",
            // queue dispatch (migration 0075, QD-C01): the Runner adds items to, and reads items of, a queue of the run's own project; migration 0076 grants no further code.
            "agent-runner|svc.queues.add-from-run",
            "agent-runner|svc.queues.read-from-run",
            "trigger-scheduler|svc.runs.start-for-trigger",
        }, rows);
    }

    /// <summary>No code is in both catalogues, and every service code carries the svc. prefix.</summary>
    [Fact]
    public async Task Catalogues_ShareNoCode_AndServiceCodesArePrefixed()
    {
        var shared = await QueryStringsAsync(
            "SELECT p.Code FROM tenancy.Permissions p JOIN tenancy.ServicePermissions s ON s.PermissionCode = p.Code;");
        Assert.Empty(shared);

        var userSideSvc = await QueryStringsAsync("SELECT Code FROM tenancy.Permissions WHERE Code LIKE 'svc.%';");
        Assert.Empty(userSideSvc);

        var unprefixed = await QueryStringsAsync("SELECT PermissionCode FROM tenancy.ServicePermissions WHERE PermissionCode NOT LIKE 'svc.%';");
        Assert.Empty(unprefixed);
    }

    /// <summary>Executing the migration script again changes no row counts.</summary>
    [Fact]
    public async Task Script_IsIdempotent()
    {
        var dir = AppContext.BaseDirectory;
        string? path = null;
        while (dir is not null && path is null)
        {
            var candidate = Path.Combine(dir, "src", "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema", "0040_Tenancy_ServiceAccounts.sql");
            if (File.Exists(candidate))
            {
                path = candidate;
            }

            dir = Path.GetDirectoryName(dir);
        }

        Assert.NotNull(path);
        const string counts = "SELECT (SELECT COUNT(*) FROM tenancy.ServiceAccounts), (SELECT COUNT(*) FROM tenancy.ServicePermissions), (SELECT COUNT(*) FROM tenancy.ServiceAccountPermissions);";
        var before = await QueryStringsAsync(counts);

        var batches = Regex.Split(await File.ReadAllTextAsync(path!), @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        foreach (var batch in batches.Where(b => !string.IsNullOrWhiteSpace(b)))
        {
            await using var command = connection.CreateCommand();
            command.CommandText = batch;
            await command.ExecuteNonQueryAsync();
        }

        Assert.Equal(before, await QueryStringsAsync(counts));
    }

    /// <summary>Migration 0041: app_role is DENIED insert, update and delete on each of the three service tables (and keeps SELECT).</summary>
    [Fact]
    public async Task AppRole_IsDeniedWrites_OnTheServiceTables()
    {
        var rows = await QueryStringsAsync(
            @"SELECT OBJECT_NAME(p.major_id) + '|' + p.permission_name + '|' + p.state_desc
              FROM sys.database_permissions p
              WHERE p.class = 1 AND p.grantee_principal_id = DATABASE_PRINCIPAL_ID('app_role')
                AND OBJECT_SCHEMA_NAME(p.major_id) = 'tenancy'
                AND OBJECT_NAME(p.major_id) IN ('ServiceAccounts','ServicePermissions','ServiceAccountPermissions')
                AND p.permission_name IN ('INSERT','UPDATE','DELETE')
              ORDER BY 1;");
        var expected = new[] { "ServiceAccountPermissions", "ServiceAccounts", "ServicePermissions" }
            .SelectMany(t => new[] { "DELETE", "INSERT", "UPDATE" }.Select(perm => $"{t}|{perm}|DENY"))
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(expected, rows.OrderBy(x => x, StringComparer.Ordinal).ToList());
    }
}
