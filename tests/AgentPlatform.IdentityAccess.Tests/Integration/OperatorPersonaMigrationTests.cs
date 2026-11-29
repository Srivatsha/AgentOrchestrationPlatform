// File: OperatorPersonaMigrationTests.cs
// Proves migration 0078 (the Operator persona, build-standard-test-users): exactly one global Operator role exists, it holds exactly
// workflows.view, runs.view, runs.start, runs.cancel and queues.manage, and no authoring, approval, admin or assets code. The script
// is also re-run to prove it is idempotent. Role and permission ids are looked up by name, never by a fixed GUID.

namespace AgentPlatform.IdentityAccess.Tests.Integration;

using System.Text.RegularExpressions;

using Microsoft.Data.SqlClient;

using Xunit;

/// <summary>The Operator persona created by migration 0078.</summary>
public sealed class OperatorPersonaMigrationTests
{
    private static readonly string[] ExpectedCodes = { "queues.manage", "runs.cancel", "runs.start", "runs.view", "workflows.view" };

    /// <summary>Reads the codes the Operator holds, sorted.</summary>
    /// <param name="connection">An open connection to the test database.</param>
    /// <returns>The permission codes.</returns>
    /// <remarks>Steps: 1. Join Roles, RolePermissions and Permissions by role name. 2. Return the codes in code order.</remarks>
    private static async Task<List<string>> OperatorCodesAsync(SqlConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT p.Code FROM tenancy.Roles r
            JOIN tenancy.RolePermissions rp ON rp.RoleId = r.RoleId
            JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId
            WHERE r.Name = 'Operator' ORDER BY p.Code;";
        var codes = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            codes.Add(reader.GetString(0));
        }

        return codes;
    }

    /// <summary>The Operator role exists once and holds exactly the five listed codes.</summary>
    /// <remarks>Steps: 1. Count Operator rows (one). 2. Compare the held codes with the expected list, no more and no fewer.</remarks>
    [Fact]
    public async Task Operator_ExistsOnce_AndHoldsExactlyTheFiveCodes()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM tenancy.Roles WHERE Name = 'Operator';";
        Assert.Equal(1, (int)(await count.ExecuteScalarAsync())!);

        Assert.Equal(ExpectedCodes, await OperatorCodesAsync(connection));
    }

    /// <summary>Re-running the migration script changes nothing (one role, same five grants).</summary>
    /// <remarks>
    /// Steps:
    /// 1. Find 0078 in the repository and split it on GO lines.
    /// 2. Execute each batch against the test database (every statement is guarded by NOT EXISTS).
    /// 3. Assert the role count and the grants are unchanged, and the script holds no GUID literal.
    /// </remarks>
    [Fact]
    public async Task MigrationScript_IsIdempotent_AndHardCodesNoIds()
    {
        string? script = null;
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema", "0078_Security_OperatorPersona.sql");
            if (File.Exists(candidate))
            {
                script = File.ReadAllText(candidate);
                break;
            }
        }

        Assert.NotNull(script);
        Assert.False(Regex.IsMatch(script!, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}"));
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        foreach (var batch in Regex.Split(script!, @"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(batch))
            {
                continue;
            }

            await using var command = connection.CreateCommand();
            command.CommandText = batch;
            await command.ExecuteNonQueryAsync();
        }

        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM tenancy.Roles WHERE Name = 'Operator';";
        Assert.Equal(1, (int)(await count.ExecuteScalarAsync())!);
        Assert.Equal(ExpectedCodes, await OperatorCodesAsync(connection));
    }
}
