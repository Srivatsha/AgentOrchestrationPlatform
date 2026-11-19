// File: DbFixture.cs
// Small shared helpers of the [DB] tests: throwaway tenants, users and catalog scopes on the real test database named by AGENTPLATFORM_TEST_DATABASE (TestDatabase), plus
// impersonation of a role member (EXECUTE AS USER ... WITHOUT LOGIN) to prove what the shared app role and the Runner/Broker role may and may not do.

using Microsoft.Data.SqlClient;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>Database setup helpers.</summary>
internal static class DbFixture
{
    /// <summary>The test database connection string.</summary>
    public static string ConnectionString => TestDatabase.ConnectionString();

    /// <summary>Runs a statement with parameters.</summary>
    /// <param name="sql">The SQL.</param>
    /// <param name="parameters">Name and value pairs.</param>
    public static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Runs a scalar query.</summary>
    /// <param name="sql">The SQL.</param>
    /// <param name="parameters">Name and value pairs.</param>
    /// <returns>The first column of the first row, or null.</returns>
    public static async Task<object?> ScalarAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteScalarAsync();
    }

    /// <summary>Creates a throwaway tenant.</summary>
    /// <returns>The tenant id.</returns>
    public static async Task<Guid> NewTenantAsync()
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES (@T, @N, 'US');", ("@T", id), ("@N", "CredentialHostsTests " + id.ToString("N")));
        return id;
    }

    /// <summary>Creates a throwaway user.</summary>
    /// <returns>The user id.</returns>
    public static async Task<Guid> NewUserAsync()
    {
        var id = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName) VALUES (@U, @E, @S, 'CredentialHosts Test User');",
            ("@U", id), ("@E", id.ToString("N") + "@credentialhosts.tests.local"), ("@S", "credentialhosts-test-" + id.ToString("N")));
        return id;
    }

    /// <summary>Adds a unique HttpApi scope to the platform catalog (platform-wide rows are never removed by tests; the name is unique per call).</summary>
    /// <param name="targetType">The target type (default HttpApi).</param>
    /// <returns>The scope name.</returns>
    public static async Task<string> NewScopeAsync(string targetType = "HttpApi")
    {
        var scope = "w" + Guid.NewGuid().ToString("N")[..12];
        await ExecAsync("INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (@T, @S);", ("@T", targetType), ("@S", scope));
        return scope;
    }

    /// <summary>Runs <paramref name="body"/> as a database user without a login that is a member of the given roles; the user is dropped afterwards.</summary>
    /// <param name="roles">The roles to join.</param>
    /// <param name="body">Receives the user name.</param>
    public static async Task WithRoleUserAsync(string[] roles, Func<string, Task> body)
    {
        var user = "t_ch_" + Guid.NewGuid().ToString("N")[..12];
        await ExecAsync($"CREATE USER [{user}] WITHOUT LOGIN;");
        try
        {
            foreach (var role in roles)
            {
                await ExecAsync($"ALTER ROLE [{role}] ADD MEMBER [{user}];");
            }

            await body(user);
        }
        finally
        {
            foreach (var role in roles)
            {
                await ExecAsync($"ALTER ROLE [{role}] DROP MEMBER [{user}];");
            }

            await ExecAsync($"DROP USER [{user}];");
        }
    }

    /// <summary>Executes a batch as the impersonated user inside a transaction that is always rolled back.</summary>
    /// <param name="user">The user.</param>
    /// <param name="sql">The statements.</param>
    /// <param name="parameters">Parameters.</param>
    public static Task AsUserAsync(string user, string sql, params (string Name, object? Value)[] parameters) =>
        ExecAsync(
            $"EXECUTE AS USER = '{user}'; BEGIN TRY BEGIN TRANSACTION; {sql} ROLLBACK; END TRY BEGIN CATCH IF @@TRANCOUNT > 0 ROLLBACK; REVERT; THROW; END CATCH; REVERT;",
            parameters);
}
