// File: RunsCancelPermissionGrantTests.cs
// Proves the 'runs.cancel' permission that run operations (migration 0030) grants to Admin, Project Owner and
// Author. Roles and the permission are looked up BY NAME, never by a fixed GUID, so the test passes on any
// database the migrations created (including a freshly created one) and does not depend on dev seed data.
//
// Note: the grant statements live in 0030_RunOperations_CancellationAndRerun.sql (step 4 of its header); the
// sibling 0030_RunOperations_SecurityGrants.sql only holds the table grant for execution.RunCancellationRequests.

namespace AgentPlatform.IdentityAccess.Tests.Integration;

using System.Text.RegularExpressions;

using Microsoft.Data.SqlClient;

using Xunit;

/// <summary>The runs.cancel role grants made by migration 0030.</summary>
public sealed class RunsCancelPermissionGrantTests
{
    private const string Permission = "runs.cancel";

    private static async Task<List<string>> RolesHoldingAsync(string permissionCode)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT r.Name
            FROM tenancy.RolePermissions rp
            JOIN tenancy.Roles r ON r.RoleId = rp.RoleId
            JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId
            WHERE p.Code = @Code
            ORDER BY r.Name;";
        command.Parameters.AddWithValue("@Code", permissionCode);
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        return names;
    }

    /// <summary>The permission row exists exactly once.</summary>
    [Fact]
    public async Task RunsCancel_PermissionExistsOnce()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM tenancy.Permissions WHERE Code = @Code;";
        command.Parameters.AddWithValue("@Code", Permission);

        Assert.Equal(1, (int)(await command.ExecuteScalarAsync())!);
    }

    /// <summary>Admin, Project Owner and Author hold runs.cancel, each exactly once (the grant is idempotent).</summary>
    [Theory]
    [InlineData("Admin")]
    [InlineData("Project Owner")]
    [InlineData("Author")]
    public async Task RunsCancel_IsGrantedToTheNamedRole_Once(string roleName)
    {
        var holders = await RolesHoldingAsync(Permission);

        Assert.Single(holders, name => name == roleName);
    }

    /// <summary>The grant is exactly these roles (Operator joined in 0080): nobody else was given the ability to cancel runs.</summary>
    [Fact]
    public async Task RunsCancel_IsGrantedToExactlyAdminProjectOwnerAndAuthor()
    {
        var holders = await RolesHoldingAsync(Permission);

        Assert.Equal(new[] { "Admin", "Author", "Operator", "Project Owner" }, holders);
    }

    /// <summary>The migration finds roles by name, not by a hard-coded id, so it works on a database created from scratch.</summary>
    [Fact]
    public void MigrationScript_ResolvesRolesByName_NotByGuid()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        string? script = null;
        for (; directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "DataModel", "AgentPlatform.DataModel.Migrations", "Scripts", "Schema", "0030_RunOperations_CancellationAndRerun.sql");
            if (File.Exists(candidate))
            {
                script = File.ReadAllText(candidate);
                break;
            }
        }

        Assert.NotNull(script);
        var grant = script![script.IndexOf("INSERT INTO tenancy.RolePermissions", StringComparison.Ordinal)..];
        Assert.Contains("r.Name IN ('Admin', 'Project Owner', 'Author')", grant, StringComparison.Ordinal);
        Assert.False(Regex.IsMatch(grant, "[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}"), "The grant must not hard-code a role or permission GUID.");
    }
}
