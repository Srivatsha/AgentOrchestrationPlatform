// File: CredentialPresenceChecksSqlTests.cs
// [DB] build-project-connections revision 3 (R3-B3, SE-R02): migration 0071 and the Platform API's side of the vault check queue, proven in SQL Server itself. The Platform API's store inserts a
// Pending row and reuses the one Pending row of a pair (a filtered unique index); the latest row is read for the caller's tenant only. The grants are by DENY only: app_role keeps SELECT, INSERT and
// UPDATE (no DENY on app_role); platform_api_restrictions DENY UPDATE and DELETE; runner_restrictions (the Runner and the Credential Broker) DENY INSERT and DELETE and DENY UPDATE on the key columns,
// so the Broker can answer a row (Status, Result, CheckedAt, ClaimedAt) and nothing else. The CHECK keeps Pending, Done and Failed rows consistent. Principals are database users WITHOUT LOGIN made
// members of the roles and impersonated with EXECUTE AS USER; the test connection is the database owner and bypasses DENYs.

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Infrastructure;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.CredentialHosts.Tests.DbFixture;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>Integration tests of security.CredentialPresenceChecks and its Platform API store.</summary>
public sealed class CredentialPresenceChecksSqlTests
{
    private const int PermissionDenied = 229;
    private const int ColumnPermissionDenied = 230;

    private static SqlCredentialPresenceChecks Checks() => new(() => ConnectionString);

    private static string NewName() => "c" + Guid.NewGuid().ToString("N")[..14];

    /// <summary>Queues one row, then a second request for the same pair returns the SAME Pending id (one Pending row per tenant and pair); after it is closed a new row can be queued.</summary>
    [Fact]
    public async Task Queue_ReusesThePendingRow_AndAllowsANewOneAfterItIsClosed()
    {
        var tenant = await NewTenantAsync();
        var user = await NewUserAsync();
        var scope = NewName();
        var checks = Checks();

        var first = await checks.QueueAsync(tenant, user, "Browser", scope, CancellationToken.None);
        var second = await checks.QueueAsync(tenant, user, "Browser", scope, CancellationToken.None);

        Assert.True(first.Created);
        Assert.False(second.Created);
        Assert.Equal(first.CheckId, second.CheckId);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM security.CredentialPresenceChecks WHERE TenantId = @T AND ScopeName = @S;", ("@T", tenant), ("@S", scope)));

        await ExecAsync("UPDATE security.CredentialPresenceChecks SET [Status] = N'Done', Result = N'Present', CheckedAt = SYSUTCDATETIME() WHERE CheckId = @I;", ("@I", first.CheckId));
        var third = await checks.QueueAsync(tenant, user, "Browser", scope, CancellationToken.None);

        Assert.True(third.Created);
        Assert.NotEqual(first.CheckId, third.CheckId);
    }

    /// <summary>The same pair in another tenant is its own row and never shares the Pending slot.</summary>
    [Fact]
    public async Task Queue_IsPerTenant()
    {
        var a = await NewTenantAsync();
        var b = await NewTenantAsync();
        var user = await NewUserAsync();
        var scope = NewName();

        var one = await Checks().QueueAsync(a, user, "Relational", scope, CancellationToken.None);
        var two = await Checks().QueueAsync(b, user, "Relational", scope, CancellationToken.None);

        Assert.True(one.Created && two.Created);
        Assert.NotEqual(one.CheckId, two.CheckId);
    }

    /// <summary>The latest row is read for the caller's tenant only: notChecked, Pending, then Done with the result; another tenant never sees it.</summary>
    [Fact]
    public async Task Latest_ReadsTheNewestRow_ForTheCallersTenantOnly()
    {
        var tenant = await NewTenantAsync();
        var other = await NewTenantAsync();
        var user = await NewUserAsync();
        var scope = NewName();
        var checks = Checks();

        Assert.Equal("notChecked", (await checks.LatestAsync(tenant, "Mailbox", scope, CancellationToken.None)).Status);

        var queued = await checks.QueueAsync(tenant, user, "Mailbox", scope, CancellationToken.None);
        var pending = await checks.LatestAsync(tenant, "Mailbox", scope, CancellationToken.None);
        Assert.Equal(("Pending", null, queued.CheckId), (pending.Status, pending.Result, pending.CheckId));

        await ExecAsync("UPDATE security.CredentialPresenceChecks SET [Status] = N'Done', Result = N'Absent', CheckedAt = SYSUTCDATETIME() WHERE CheckId = @I;", ("@I", queued.CheckId));
        var done = await checks.LatestAsync(tenant, "Mailbox", scope, CancellationToken.None);
        Assert.Equal(("Done", "Absent"), (done.Status, done.Result));
        Assert.NotNull(done.CheckedAt);
        Assert.Equal("notChecked", (await checks.LatestAsync(other, "Mailbox", scope, CancellationToken.None)).Status);
    }

    /// <summary>The set-based read returns the newest row of every pair of the target type in one query, for the caller's tenant only.</summary>
    [Fact]
    public async Task LatestForTarget_ReturnsTheNewestRowOfEachScope_ForTheCallersTenantOnly()
    {
        var tenant = await NewTenantAsync();
        var other = await NewTenantAsync();
        var user = await NewUserAsync();
        var one = NewName();
        var two = NewName();
        var checks = Checks();
        var first = await checks.QueueAsync(tenant, user, "Mailbox", one, CancellationToken.None);
        await ExecAsync("UPDATE security.CredentialPresenceChecks SET [Status] = N'Done', Result = N'Absent', CheckedAt = SYSUTCDATETIME() WHERE CheckId = @I;", ("@I", first.CheckId));
        var newest = await checks.QueueAsync(tenant, user, "Mailbox", one, CancellationToken.None);
        await checks.QueueAsync(tenant, user, "Mailbox", two, CancellationToken.None);
        await checks.QueueAsync(tenant, user, "Browser", NewName(), CancellationToken.None);

        var latest = await checks.LatestForTargetAsync(tenant, "Mailbox", CancellationToken.None);

        Assert.Equal(2, latest.Count);
        Assert.Equal(("Pending", newest.CheckId), (latest[one].Status, latest[one].CheckId));
        Assert.Equal("Pending", latest[two].Status);
        Assert.Empty(await checks.LatestForTargetAsync(other, "Mailbox", CancellationToken.None));
    }

    /// <summary>The CHECK keeps the states consistent: Pending has no result, Done has one, Failed is Unknown; a target outside the three login types is refused.</summary>
    [Fact]
    public async Task Constraints_KeepTheStatesConsistent()
    {
        var tenant = await NewTenantAsync();
        var user = await NewUserAsync();
        const string insert = "INSERT INTO security.CredentialPresenceChecks (TenantId, TargetType, ScopeName, RequestedBy, [Status], Result, CheckedAt) VALUES (@T, @Ty, @S, @U, @St, @R, @At);";

        async Task<int> FailsAsync(string target, string status, string? result, bool checkedAt)
        {
            var error = await Assert.ThrowsAsync<SqlException>(() => ExecAsync(insert, ("@T", tenant), ("@Ty", target), ("@S", NewName()), ("@U", user), ("@St", status), ("@R", result), ("@At", checkedAt ? DateTime.UtcNow : null)));
            return error.Number;
        }

        Assert.Equal(547, await FailsAsync("Browser", "Pending", "Present", false));
        Assert.Equal(547, await FailsAsync("Browser", "Done", null, true));
        Assert.Equal(547, await FailsAsync("Browser", "Done", "Present", false));
        Assert.Equal(547, await FailsAsync("Browser", "Failed", "Present", true));
        Assert.Equal(547, await FailsAsync("HttpApi", "Pending", null, false));
        Assert.Equal(547, await FailsAsync("Browser", "Finished", null, false));
        await ExecAsync(insert, ("@T", tenant), ("@Ty", "Browser"), ("@S", NewName()), ("@U", user), ("@St", "Failed"), ("@R", "Unknown"), ("@At", DateTime.UtcNow));
    }

    /// <summary>app_role alone keeps SELECT, INSERT and UPDATE (no DENY on it): the grants are by DENY on the restricted roles only.</summary>
    [Fact]
    public async Task AppRole_KeepsSelectInsertAndUpdate()
    {
        var tenant = await NewTenantAsync();
        var user = await NewUserAsync();
        await WithRoleUserAsync(new[] { "app_role" }, async principal =>
        {
            await AsUserAsync(
                principal,
                "INSERT INTO security.CredentialPresenceChecks (TenantId, TargetType, ScopeName, RequestedBy) VALUES (@T, N'Browser', @S, @U); " +
                "UPDATE security.CredentialPresenceChecks SET ClaimedAt = SYSUTCDATETIME() WHERE TenantId = @T AND ScopeName = @S; " +
                "SELECT COUNT(*) FROM security.CredentialPresenceChecks WHERE TenantId = @T;",
                ("@T", tenant), ("@S", NewName()), ("@U", user));
        });
    }

    /// <summary>The Platform API's principal (app_role and platform_api_restrictions) may read and insert, and is refused UPDATE and DELETE.</summary>
    [Fact]
    public async Task PlatformApiPrincipal_CanInsertAndRead_ButNotUpdateOrDelete()
    {
        var tenant = await NewTenantAsync();
        var user = await NewUserAsync();
        var scope = NewName();
        await ExecAsync("INSERT INTO security.CredentialPresenceChecks (TenantId, TargetType, ScopeName, RequestedBy) VALUES (@T, N'Browser', @S, @U);", ("@T", tenant), ("@S", scope), ("@U", user));
        await WithRoleUserAsync(new[] { "app_role", "platform_api_restrictions" }, async principal =>
        {
            await AsUserAsync(
                principal,
                "INSERT INTO security.CredentialPresenceChecks (TenantId, TargetType, ScopeName, RequestedBy) VALUES (@T, N'Relational', @S2, @U); SELECT COUNT(*) FROM security.CredentialPresenceChecks WHERE TenantId = @T;",
                ("@T", tenant), ("@S2", NewName()), ("@U", user));
            await DeniedAsync(principal, "UPDATE security.CredentialPresenceChecks SET ClaimedAt = SYSUTCDATETIME() WHERE TenantId = @T;", ("@T", tenant));
            await DeniedAsync(principal, "UPDATE security.CredentialPresenceChecks SET [Status] = N'Done', Result = N'Present', CheckedAt = SYSUTCDATETIME() WHERE TenantId = @T;", ("@T", tenant));
            await DeniedAsync(principal, "DELETE FROM security.CredentialPresenceChecks WHERE TenantId = @T;", ("@T", tenant));
        });
    }

    /// <summary>The Broker's and the Runner's principal (app_role and runner_restrictions): no INSERT, no DELETE, UPDATE only of Status, Result, CheckedAt and ClaimedAt (SE-R02).</summary>
    [Fact]
    public async Task BrokerPrincipal_CanAnswerARow_ButNotInsertDeleteOrReKey()
    {
        var tenant = await NewTenantAsync();
        var user = await NewUserAsync();
        var scope = NewName();
        await ExecAsync("INSERT INTO security.CredentialPresenceChecks (TenantId, TargetType, ScopeName, RequestedBy) VALUES (@T, N'Browser', @S, @U);", ("@T", tenant), ("@S", scope), ("@U", user));
        await WithRoleUserAsync(new[] { "app_role", "runner_restrictions" }, async principal =>
        {
            await AsUserAsync(
                principal,
                "UPDATE security.CredentialPresenceChecks SET ClaimedAt = SYSUTCDATETIME() WHERE TenantId = @T; " +
                "UPDATE security.CredentialPresenceChecks SET [Status] = N'Done', Result = N'Present', CheckedAt = SYSUTCDATETIME() WHERE TenantId = @T;",
                ("@T", tenant));
            await DeniedAsync(principal, "INSERT INTO security.CredentialPresenceChecks (TenantId, TargetType, ScopeName, RequestedBy) VALUES (@T, N'Browser', @S, @U);", ("@T", tenant), ("@S", NewName()), ("@U", user));
            await DeniedAsync(principal, "DELETE FROM security.CredentialPresenceChecks WHERE TenantId = @T;", ("@T", tenant));
            foreach (var column in new[] { "ScopeName = N'other'", "TargetType = N'Mailbox'", "RequestedBy = NEWID()", "RequestedAt = SYSUTCDATETIME()", "TenantId = NEWID()", "CheckId = NEWID()" })
            {
                await DeniedAsync(principal, $"UPDATE security.CredentialPresenceChecks SET {column} WHERE TenantId = @T;", ("@T", tenant));
            }
        });
    }

    /// <summary>Asserts the statement is refused for the user with a permission error (229 or 230).</summary>
    private static async Task DeniedAsync(string user, string sql, params (string Name, object? Value)[] parameters)
    {
        var error = await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(user, sql, parameters));
        Assert.True(error.Number is PermissionDenied or ColumnPermissionDenied, $"expected 229/230 but got {error.Number}: {error.Message} | {sql}");
    }
}
