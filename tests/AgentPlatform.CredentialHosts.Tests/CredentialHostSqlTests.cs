// File: CredentialHostSqlTests.cs
// Control W5 (threat model connection-wizard.md 5.1.1): the storage rules of migration 0053 against the real SQL Server test database. The database enforces what a code
// bug could otherwise get wrong: adder <> approver, a foreign key to the platform scope catalog, at most 50 entries per scope, the binding created by the FIRST approval and
// never changed or removed by the shared app role, and no writes at all for the Runner/Broker restriction role. Role behaviour is proven by impersonating throwaway users
// (EXECUTE AS USER ... WITHOUT LOGIN) that are members of the real roles; the test connection itself is the database owner and bypasses DENYs.

using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.CredentialHosts.Tests.DbFixture;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>W5: migration 0053's tables, trigger, checks and grants.</summary>
public sealed class CredentialHostSqlTests
{
    private const int PermissionDenied = 229;
    private const int ColumnPermissionDenied = 230;

    private static Task InsertEntryAsync(Guid entryId, Guid tenant, string scope, string host, Guid adder, string targetType = "HttpApi") =>
        ExecAsync(
            "INSERT INTO security.CredentialScopeAllowedHosts (EntryId, TenantId, TargetType, ScopeName, HostPattern, Port, IsWildcard, Status, AddedBy) VALUES (@E, @T, @Ty, @S, @H, 443, @W, N'Pending', @A);",
            ("@E", entryId), ("@T", tenant), ("@Ty", targetType), ("@S", scope), ("@H", host), ("@W", host.StartsWith("*.", StringComparison.Ordinal) ? 1 : 0), ("@A", adder));

    private static Task ApproveAsync(Guid entryId, Guid approver) =>
        ExecAsync("UPDATE security.CredentialScopeAllowedHosts SET Status = N'Active', ApprovedBy = @A, ApprovedAt = SYSUTCDATETIME() WHERE EntryId = @E;", ("@E", entryId), ("@A", approver));

    /// <summary>W5: the approver cannot be the adder (CHECK), and Pending rows carry no approval.</summary>
    [Fact]
    public async Task ApproverEqualsAdder_Rejected()
    {
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = await NewUserAsync();
        var entry = Guid.NewGuid();
        await InsertEntryAsync(entry, tenant, scope, "api.example.com", adder);

        var error = await Assert.ThrowsAsync<SqlException>(() => ApproveAsync(entry, adder));
        Assert.Equal(547, error.Number);

        // a Pending row cannot carry an approver
        var otherUser = await NewUserAsync();
        var pendingWithApprover = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(
            "UPDATE security.CredentialScopeAllowedHosts SET ApprovedBy = @A, ApprovedAt = SYSUTCDATETIME() WHERE EntryId = @E;", ("@E", entry), ("@A", otherUser)));
        Assert.Equal(547, pendingWithApprover.Number);

        // a different person can approve
        await ApproveAsync(entry, await NewUserAsync());
        Assert.Equal("Active", (string)(await ScalarAsync("SELECT Status FROM security.CredentialScopeAllowedHosts WHERE EntryId = @E;", ("@E", entry)))!);
    }

    /// <summary>W5: a scope that is not in registry.AllowedCredentialScopes cannot hold entries (foreign key).</summary>
    [Fact]
    public async Task UnknownScope_FkError()
    {
        var tenant = await NewTenantAsync();
        var adder = await NewUserAsync();
        var error = await Assert.ThrowsAsync<SqlException>(() => InsertEntryAsync(Guid.NewGuid(), tenant, "no-such-scope-" + Guid.NewGuid().ToString("N")[..8], "api.example.com", adder));
        Assert.Equal(547, error.Number);
    }

    /// <summary>W5: the first approval creates the binding (BoundBy = the approver); later approvals add no second one; a scope with only Pending entries is not bound.</summary>
    [Fact]
    public async Task FirstApproval_CreatesBinding()
    {
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = await NewUserAsync();
        var approver = await NewUserAsync();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await InsertEntryAsync(first, tenant, scope, "a.example.com", adder);
        await InsertEntryAsync(second, tenant, scope, "b.example.com", adder);
        Assert.Equal(0, (int)(await ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeHostBindings WHERE TenantId = @T AND ScopeName = @S;", ("@T", tenant), ("@S", scope)))!);

        await ApproveAsync(first, approver);
        await ApproveAsync(second, approver);

        Assert.Equal(1, (int)(await ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeHostBindings WHERE TenantId = @T AND ScopeName = @S;", ("@T", tenant), ("@S", scope)))!);
        Assert.Equal(approver, (Guid)(await ScalarAsync("SELECT BoundBy FROM security.CredentialScopeHostBindings WHERE TenantId = @T AND ScopeName = @S;", ("@T", tenant), ("@S", scope)))!);

        // another tenant's scope of the same name is a different binding
        var other = await NewTenantAsync();
        Assert.Equal(0, (int)(await ScalarAsync("SELECT COUNT(*) FROM security.CredentialScopeHostBindings WHERE TenantId = @T AND ScopeName = @S;", ("@T", other), ("@S", scope)))!);
    }

    /// <summary>W5: an entry's identity columns cannot change, Active cannot go back to Pending, at most 50 entries per scope, and an entry must be inserted Pending.</summary>
    [Fact]
    public async Task TriggerRules_ImmutableIdentity_NoReturnToPending_FiftyLimit()
    {
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = await NewUserAsync();
        var approver = await NewUserAsync();
        var entry = Guid.NewGuid();
        await InsertEntryAsync(entry, tenant, scope, "a.example.com", adder);
        await ApproveAsync(entry, approver);

        var rename = await Assert.ThrowsAsync<SqlException>(() => ExecAsync("UPDATE security.CredentialScopeAllowedHosts SET HostPattern = N'evil.example.com' WHERE EntryId = @E;", ("@E", entry)));
        Assert.Equal(50480, rename.Number);
        var repoint = await Assert.ThrowsAsync<SqlException>(() => ExecAsync("UPDATE security.CredentialScopeAllowedHosts SET Port = 8443 WHERE EntryId = @E;", ("@E", entry)));
        Assert.Equal(50480, repoint.Number);
        var back = await Assert.ThrowsAsync<SqlException>(() => ExecAsync("UPDATE security.CredentialScopeAllowedHosts SET Status = N'Pending', ApprovedBy = NULL, ApprovedAt = NULL WHERE EntryId = @E;", ("@E", entry)));
        Assert.Equal(50481, back.Number);

        var insertedActive = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(
            "INSERT INTO security.CredentialScopeAllowedHosts (TenantId, TargetType, ScopeName, HostPattern, Port, IsWildcard, Status, AddedBy, ApprovedBy, ApprovedAt) VALUES (@T, N'HttpApi', @S, N'x.example.com', 443, 0, N'Active', @A, @B, SYSUTCDATETIME());",
            ("@T", tenant), ("@S", scope), ("@A", adder), ("@B", approver)));
        Assert.Equal(50483, insertedActive.Number);

        // 49 more fill the scope to 50; the 51st is refused by the trigger
        for (var i = 0; i < 49; i++)
        {
            await InsertEntryAsync(Guid.NewGuid(), tenant, scope, $"h{i}.example.com", adder);
        }

        var over = await Assert.ThrowsAsync<SqlException>(() => InsertEntryAsync(Guid.NewGuid(), tenant, scope, "h51.example.com", adder));
        Assert.Equal(50482, over.Number);

        // the same host and port cannot be added twice
        var duplicate = await Assert.ThrowsAsync<SqlException>(() => InsertEntryAsync(Guid.NewGuid(), tenant, scope, "h0.example.com", adder));
        Assert.True(duplicate.Number is 2627 or 2601);
    }

    /// <summary>W5: the shared app role can add entries, approve and delete them, but can NEVER update or delete the binding row (binding is monotonic).</summary>
    [Fact]
    public async Task BindingRow_CannotBeDeletedOrUpdatedByAppRole()
    {
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = await NewUserAsync();
        var approver = await NewUserAsync();
        var entry = Guid.NewGuid();
        await InsertEntryAsync(entry, tenant, scope, "a.example.com", adder);
        await ApproveAsync(entry, approver);

        await WithRoleUserAsync(new[] { "app_role" }, async user =>
        {
            var delete = await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(user, "DELETE FROM security.CredentialScopeHostBindings WHERE TenantId = @T AND ScopeName = @S;", ("@T", tenant), ("@S", scope)));
            Assert.Equal(PermissionDenied, delete.Number);
            var update = await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(user, "UPDATE security.CredentialScopeHostBindings SET BoundBy = @B WHERE TenantId = @T AND ScopeName = @S;", ("@B", adder), ("@T", tenant), ("@S", scope)));
            Assert.True(update.Number is PermissionDenied or ColumnPermissionDenied);

            // what the app role must keep: read both tables, write entries, and update only the approval columns
            await AsUserAsync(user, "SELECT COUNT(*) FROM security.CredentialScopeHostBindings; SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts;");
            await AsUserAsync(user, "DELETE FROM security.CredentialScopeAllowedHosts WHERE EntryId = @E;", ("@E", entry));
            var identity = await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(user, "UPDATE security.CredentialScopeAllowedHosts SET HostPattern = N'x.example.com' WHERE EntryId = @E;", ("@E", entry)));
            Assert.True(identity.Number is PermissionDenied or ColumnPermissionDenied or 50480); // column grant or, when the schema-level grant applies, the trigger
        });
    }

    /// <summary>W5: a member of runner_restrictions (the Runner and the Broker) can read both tables and write neither.</summary>
    [Fact]
    public async Task RunnerRole_CannotWrite()
    {
        var tenant = await NewTenantAsync();
        var scope = await NewScopeAsync();
        var adder = await NewUserAsync();
        var approver = await NewUserAsync();
        var entry = Guid.NewGuid();
        await InsertEntryAsync(entry, tenant, scope, "a.example.com", adder);
        await ApproveAsync(entry, approver);

        await WithRoleUserAsync(new[] { "app_role", "runner_restrictions" }, async user =>
        {
            await AsUserAsync(user, "SELECT COUNT(*) FROM security.CredentialScopeHostBindings; SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts;");
            foreach (var sql in new[]
            {
                "INSERT INTO security.CredentialScopeAllowedHosts (TenantId, TargetType, ScopeName, HostPattern, Port, IsWildcard, Status, AddedBy) VALUES (@T, N'HttpApi', @S, N'evil.example.com', 443, 0, N'Pending', @A);",
                "UPDATE security.CredentialScopeAllowedHosts SET Status = N'Active' WHERE EntryId = @E;",
                "DELETE FROM security.CredentialScopeAllowedHosts WHERE EntryId = @E;",
                "INSERT INTO security.CredentialScopeHostBindings (TenantId, TargetType, ScopeName, BoundBy) VALUES (@T, N'HttpApi', @S, @A);",
                "DELETE FROM security.CredentialScopeHostBindings WHERE TenantId = @T;",
            })
            {
                var error = await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(user, sql, ("@T", tenant), ("@S", scope), ("@A", adder), ("@E", entry)));
                Assert.True(error.Number is PermissionDenied or ColumnPermissionDenied, $"expected a permission error but got {error.Number}: {sql}");
            }
        });
    }

    /// <summary>The Admin role holds credentials.hosts.manage and no other seeded role does (migration 0053 seeds it to Admin only).</summary>
    [Fact]
    public async Task Permission_IsSeededToAdminOnly()
    {
        var roles = new List<string>();
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT r.Name FROM tenancy.RolePermissions rp JOIN tenancy.Roles r ON r.RoleId = rp.RoleId JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId WHERE p.Code = 'credentials.hosts.manage';";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            roles.Add(reader.GetString(0));
        }

        Assert.Equal(new[] { "Admin" }, roles.Distinct().ToArray());
    }
}
