// File: DatabaseRoleSeparationTests.cs
// C40 (N9) proof for migration 0045: database users WITHOUT LOGIN stand in for the Platform API and Runner logins. Each is made a
// member of app_role plus one restriction role, then EXECUTE AS USER shows what it can and cannot write. Statements that must
// succeed run inside a transaction that is rolled back, so nothing is left behind; the users are dropped at the end.
// The test connection itself is the database owner and bypasses DENYs, which is why a user is impersonated.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;
using static AgentPlatform.AgentCatalog.Tests.Integration.ConnectorFrameworkSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>Role separation tests for platform_api_restrictions, runner_restrictions and the append-only access log.</summary>
public sealed class DatabaseRoleSeparationTests
{
    /// <summary>SQL error number for a denied permission.</summary>
    private const int PermissionDenied = 229;

    /// <summary>SQL error number for a denied column-level permission.</summary>
    private const int ColumnPermissionDenied = 230;

    /// <summary>Runs <paramref name="body"/> with a freshly created user in the given roles, then drops the user.</summary>
    /// <param name="roles">Roles to add the user to.</param>
    /// <param name="body">Receives the user name.</param>
    /// <remarks>Steps: (1) create a user without login; (2) add to roles; (3) run the body; (4) always drop the user (roles memberships go with it).</remarks>
    private static async Task WithUserAsync(string[] roles, Func<string, Task> body)
    {
        var user = "t_cfw_" + Guid.NewGuid().ToString("N")[..12];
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

    /// <summary>Executes a batch as the user inside a transaction that is always rolled back.</summary>
    /// <param name="user">The impersonated user.</param>
    /// <param name="sql">The statement(s).</param>
    /// <param name="parameters">Parameters.</param>
    private static Task AsUserAsync(string user, string sql, params (string Name, object? Value)[] parameters) =>
        ExecAsync(
            $"EXECUTE AS USER = '{user}'; BEGIN TRY BEGIN TRANSACTION; {sql} ROLLBACK; END TRY BEGIN CATCH IF @@TRANCOUNT > 0 ROLLBACK; REVERT; THROW; END CATCH; REVERT;",
            parameters);

    /// <summary>Asserts the statement is refused for the user with a permission error.</summary>
    private static async Task DeniedAsync(string user, string sql, params (string Name, object? Value)[] parameters)
    {
        var error = await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(user, sql, parameters));
        Assert.True(error.Number is PermissionDenied or ColumnPermissionDenied, $"expected 229/230 but got {error.Number}: {error.Message} | {sql}");
    }

    /// <summary>The Platform API role: no catalog or artifact-row writes, no result columns on connection tests, but reads and its own writes work.</summary>
    [Fact]
    public async Task C40_PlatformApiRole_CannotWriteCatalogOrArtifactsOrTestResults()
    {
        await EnsureDefinitionOperationAsync();
        var f = await NewFixtureAsync();
        var d = await NewDefinitionAsync(f.TenantId, f.Maker);
        var c = await NewConnectionAsync(f.TenantId, d, f.Maker);
        var r = await NewRevisionAsync(f.TenantId, c, f.Maker);
        var run = await NewRunAsync(f.TenantId, f.Maker);
        var artifact = await NewPendingArtifactAsync(f.TenantId, null, run);
        var test = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.ConnectionTests (TestId, TenantId, ConnectionId, RevisionId, RequestedBy) VALUES (@I, @T, @C, @R, @U);", ("@I", test), ("@T", f.TenantId), ("@C", c), ("@R", r), ("@U", f.Maker));
        // completed, so the API's own request insert below does not hit the one-open-test index
        await ExecAsync("UPDATE connectors.ConnectionTests SET Status = N'Completed', ClaimedAt = SYSUTCDATETIME(), CompletedAt = SYSUTCDATETIME(), ResultCode = N'OK' WHERE TestId = @I;", ("@I", test));

        await WithUserAsync(new[] { "app_role", "platform_api_restrictions" }, async user =>
        {
            const string newOperation = "INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source) VALUES (N'HttpApi', N'zz_probe', N'p', N'c', N'd', N'{}', N'{}', N'Read', N'Normal', N'Available', N'1.0.0', 99, 1, N'Builtin');";
            await DeniedAsync(user, newOperation);
            await DeniedAsync(user, "UPDATE connectors.ConnectorOperations SET Status = N'Planned' WHERE ConnectorType = N'HttpApi' AND OperationKey = N'definition';");
            await DeniedAsync(user, "DELETE FROM connectors.ConnectorOperations WHERE OperationKey = N'zz_probe';");
            await DeniedAsync(user, "UPDATE connectors.ConnectorRegistry SET DisplayName = DisplayName WHERE ConnectorType = N'HttpApi';");
            await DeniedAsync(user, "DELETE FROM connectors.ConnectorCapabilities WHERE 1 = 0;");
            await DeniedAsync(user, "INSERT INTO artifacts.Artifacts (TenantId, RunId, NodeKey, SizeBytes, RecordCount, ExpiresAt) VALUES (@T, @R, NEWID(), 1, 1, DATEADD(DAY, 1, SYSUTCDATETIME()));", ("@T", f.TenantId), ("@R", run));
            await DeniedAsync(user, "UPDATE artifacts.Artifacts SET DeletedAt = NULL WHERE ArtifactId = @A;", ("@A", artifact));
            await DeniedAsync(user, "DELETE FROM artifacts.Artifacts WHERE ArtifactId = @A;", ("@A", artifact));
            await DeniedAsync(user, "UPDATE connectors.ConnectionTests SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'x' WHERE TestId = @I;", ("@I", test));
            await DeniedAsync(user, "UPDATE connectors.ConnectionTests SET ResultCode = N'OK' WHERE TestId = @I;", ("@I", test));

            // what the API must keep: reads, definitions and connections, test requests, access log, retention setting
            await AsUserAsync(user, "SELECT COUNT(*) FROM connectors.ConnectorOperations; SELECT COUNT(*) FROM artifacts.Artifacts;");
            await AsUserAsync(user, "UPDATE connectors.ConnectorDefinitions SET DisplayName = N'renamed' WHERE DefinitionId = @D;", ("@D", d));
            await AsUserAsync(user, "UPDATE connectors.Connections SET Description = N'x' WHERE ConnectionId = @C;", ("@C", c));
            await AsUserAsync(user, "INSERT INTO connectors.ConnectionTests (TenantId, ConnectionId, RevisionId, RequestedBy) SELECT TenantId, ConnectionId, RevisionId, RequestedBy FROM connectors.ConnectionTests WHERE TestId = @I; ", ("@I", test));
            await AsUserAsync(user, "INSERT INTO artifacts.ArtifactAccessLog (ArtifactId, TenantId, UserId, Outcome) VALUES (@A, @T, @U, N'Granted');", ("@A", artifact), ("@T", f.TenantId), ("@U", f.Maker));
            await AsUserAsync(user, "INSERT INTO artifacts.TenantArtifactSettings (TenantId, RetentionDays) VALUES (@T, 10);", ("@T", f.TenantId));
        });
    }

    /// <summary>The Runner role: no definition, connection, revision or retention writes and no test requests, but catalog, artifacts and test results work.</summary>
    [Fact]
    public async Task C40_RunnerRole_CannotWriteDefinitionsConnectionsOrRetention_ButKeepsCatalogAndArtifacts()
    {
        await EnsureDefinitionOperationAsync();
        var f = await NewFixtureAsync();
        var (d, v) = await PublishedDefinitionAsync(f);
        var c = await NewConnectionAsync(f.TenantId, d, f.Maker);
        var r = await NewRevisionAsync(f.TenantId, c, f.Maker);
        var run = await NewRunAsync(f.TenantId, f.Maker);
        var test = Guid.NewGuid();
        await ExecAsync("INSERT INTO connectors.ConnectionTests (TestId, TenantId, ConnectionId, RevisionId, RequestedBy) VALUES (@I, @T, @C, @R, @U);", ("@I", test), ("@T", f.TenantId), ("@C", c), ("@R", r), ("@U", f.Maker));

        await WithUserAsync(new[] { "app_role", "runner_restrictions" }, async user =>
        {
            await DeniedAsync(user, "UPDATE connectors.ConnectorDefinitionVersions SET StatusChangedAt = SYSUTCDATETIME(), StatusChangedBy = @U WHERE DefinitionVersionId = @V;", ("@U", f.Checker), ("@V", v));
            await DeniedAsync(user, "UPDATE connectors.ConnectorDefinitions SET DisplayName = N'x' WHERE DefinitionId = @D;", ("@D", d));
            await DeniedAsync(user, "INSERT INTO connectors.ConnectorDefinitionVersions (DefinitionId, TenantId, VersionNumber, ManifestJson, AuthoredBy) VALUES (@D, @T, 50, N'{}', @U);", ("@D", d), ("@T", f.TenantId), ("@U", f.Maker));
            await DeniedAsync(user, "DELETE FROM connectors.ConnectionRevisions WHERE RevisionId = @R;", ("@R", r));
            await DeniedAsync(user, "UPDATE connectors.Connections SET Name = N'x' WHERE ConnectionId = @C;", ("@C", c));
            await DeniedAsync(user, "UPDATE connectors.ConnectionRevisions SET BaseUrl = N'https://evil.example.test' WHERE RevisionId = @R;", ("@R", r));
            await DeniedAsync(user, "INSERT INTO artifacts.TenantArtifactSettings (TenantId, RetentionDays) VALUES (@T, 10);", ("@T", f.TenantId));
            await DeniedAsync(user, "INSERT INTO connectors.ConnectionTests (TenantId, ConnectionId, RevisionId, RequestedBy) SELECT TenantId, ConnectionId, RevisionId, RequestedBy FROM connectors.ConnectionTests WHERE TestId = @I;", ("@I", test));

            // what the Runner must keep
            const string newOperation = "INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source) VALUES (N'HttpApi', N'zz_probe', N'p', N'c', N'd', N'{}', N'{}', N'Read', N'Normal', N'Available', N'1.0.0', 99, 1, N'Builtin');";
            await AsUserAsync(user, newOperation);
            await AsUserAsync(user, "SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions; SELECT COUNT(*) FROM connectors.ConnectionRevisions;");
            await AsUserAsync(user, "UPDATE connectors.ConnectionTests SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'runner-1' WHERE TestId = @I;", ("@I", test));
            await AsUserAsync(user, "INSERT INTO artifacts.Artifacts (TenantId, RunId, NodeKey, SizeBytes, RecordCount, ExpiresAt) VALUES (@T, @R, NEWID(), 1, 1, DATEADD(DAY, 1, SYSUTCDATETIME()));", ("@T", f.TenantId), ("@R", run));
        });
    }

    /// <summary>A user in app_role only is not restricted from the new objects but can only append to the access log (C48).</summary>
    [Fact]
    public async Task C48_AppRole_CanAppendButNotUpdateOrDeleteAccessLog()
    {
        var f = await NewFixtureAsync();
        var run = await NewRunAsync(f.TenantId, f.Maker);
        var artifact = await NewPendingArtifactAsync(f.TenantId, null, run);
        await ExecAsync("INSERT INTO artifacts.ArtifactAccessLog (ArtifactId, TenantId, UserId, Outcome) VALUES (@A, @T, @U, N'Granted');", ("@A", artifact), ("@T", f.TenantId), ("@U", f.Maker));

        await WithUserAsync(new[] { "app_role" }, async user =>
        {
            await AsUserAsync(user, "INSERT INTO artifacts.ArtifactAccessLog (ArtifactId, TenantId, UserId, Outcome) VALUES (@A, @T, @U, N'Denied');", ("@A", artifact), ("@T", f.TenantId), ("@U", f.Maker));
            await AsUserAsync(user, "SELECT COUNT(*) FROM artifacts.ArtifactAccessLog;");
            await DeniedAsync(user, "UPDATE artifacts.ArtifactAccessLog SET Outcome = N'Granted' WHERE ArtifactId = @A;", ("@A", artifact));
            await DeniedAsync(user, "DELETE FROM artifacts.ArtifactAccessLog WHERE ArtifactId = @A;", ("@A", artifact));
            await AsUserAsync(user, "INSERT INTO artifacts.TenantArtifactSettings (TenantId, RetentionDays) VALUES (@T, 10);", ("@T", f.TenantId));
        });
    }

    /// <summary>The role memberships and the DENY-only shape are in place: the roles exist and hold no GRANT.</summary>
    [Fact]
    public async Task C40_RestrictionRoles_ExistAndHoldNoGrants()
    {
        foreach (var role in new[] { "platform_api_restrictions", "runner_restrictions" })
        {
            Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM sys.database_principals WHERE name = @N AND type = 'R';", ("@N", role)));
            Assert.Equal(0, await ScalarAsync("SELECT COUNT(*) FROM sys.database_permissions p INNER JOIN sys.database_principals r ON r.principal_id = p.grantee_principal_id WHERE r.name = @N AND p.state IN ('G', 'W');", ("@N", role)));
            Assert.True(await ScalarAsync("SELECT COUNT(*) FROM sys.database_permissions p INNER JOIN sys.database_principals r ON r.principal_id = p.grantee_principal_id WHERE r.name = @N AND p.state = 'D';", ("@N", role)) > 0);
        }
    }
}
