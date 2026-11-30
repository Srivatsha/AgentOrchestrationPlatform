// File: FixedTestDataTests.cs
// Real-database proof of tests/Shared/FixedTestData (queue step 16): the seed is idempotent, the fixed users and service accounts exist with the right personas
// and permission codes, the cross-process application lock serializes two holders and resets the mutable tenant at acquire and release, UniqueName and the
// per-test scope work, and the sweep removes old test-prefixed projects. Everything runs against the database named by AGENTPLATFORM_TEST_DATABASE.

namespace AgentPlatform.WebApiGateway.Tests.Integration;

using Microsoft.Data.SqlClient;

using Xunit;

/// <summary>Tests of the linked FixedTestData helper, piloted in the Gateway test project.</summary>
public sealed class FixedTestDataTests
{
    private static readonly string[] FixedUserIds = Enumerable.Range(1, 25).Select(n => $"44444444-4444-4444-4444-{n:D12}").ToArray();

    /// <summary>Runs a query and returns its first column as strings.</summary>
    /// <param name="sql">The query.</param>
    /// <param name="parameters">Parameters.</param>
    /// <returns>The values in row order.</returns>
    private static async Task<List<string>> QueryAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(Convert.ToString(reader.GetValue(0)) ?? string.Empty);
        }

        return rows;
    }

    /// <summary>Counts the fixed tenants, users and service accounts.</summary>
    /// <returns>A "tenants|users|accounts|roles|memberships|accountPermissions" string.</returns>
    private static async Task<string> CountsAsync() => (await QueryAsync(@"SELECT
        CONVERT(varchar(10), (SELECT COUNT(*) FROM tenancy.Tenants WHERE TenantId LIKE '33333333-3333-3333-3333-%')) + '|' +
        CONVERT(varchar(10), (SELECT COUNT(*) FROM tenancy.Users WHERE UserId LIKE '44444444-4444-4444-4444-%')) + '|' +
        CONVERT(varchar(10), (SELECT COUNT(*) FROM tenancy.ServiceAccounts WHERE ServiceAccountId LIKE '55555555-5555-5555-5555-%')) + '|' +
        CONVERT(varchar(10), (SELECT COUNT(*) FROM tenancy.TenantUserRoles WHERE UserId LIKE '44444444-4444-4444-4444-%')) + '|' +
        CONVERT(varchar(10), (SELECT COUNT(*) FROM tenancy.TenantUsers WHERE UserId LIKE '44444444-4444-4444-4444-%')) + '|' +
        CONVERT(varchar(10), (SELECT COUNT(*) FROM tenancy.ServiceAccountPermissions WHERE ServiceAccountId LIKE '55555555-5555-5555-5555-%'))"))[0];

    /// <summary>Seeding twice (and a forced reseed) leaves exactly 3 tenants, 25 users, 5 accounts, and the same grants.</summary>
    /// <remarks>
    /// Steps:
    /// 1. EnsureAsync, count. 2. Force the seed section again twice, count again.
    /// 3. Expect 3 tenants, 25 users, 5 accounts, 25 persona grants, 24 tenant memberships and 6 service permission rows.
    /// </remarks>
    [Fact]
    public async Task EnsureAsync_IsIdempotent()
    {
        // The persona grants of the Settings and Isolation users are changed by other tests under their locks, so this reads them under both (Settings first).
        await using var settings = await FixedTestData.LockAsync(FixedTestData.TestSettings);
        await using var isolation = await FixedTestData.LockAsync(FixedTestData.TestIsolation);
        await FixedTestData.EnsureAsync();
        var first = await CountsAsync();
        await FixedTestData.ReseedAsync();
        await FixedTestData.ReseedAsync();
        var second = await CountsAsync();

        Assert.Equal(first, second);
        Assert.Equal("3|25|5|25|24|6", second);
    }

    /// <summary>Every fixed user holds exactly the persona set of its role; the No Access user and the Outsider hold none.</summary>
    /// <remarks>Steps: 1. Ensure. 2. For each (user id, tenant id, personas) read the persona names the database holds and compare, ignoring order.</remarks>
    [Fact]
    public async Task FixedUsers_HoldTheirPersonas()
    {
        // The persona grants of the Settings and Isolation users are changed by other tests under their locks, so this reads them under both (Settings first).
        await using var settings = await FixedTestData.LockAsync(FixedTestData.TestSettings);
        await using var isolation = await FixedTestData.LockAsync(FixedTestData.TestIsolation);
        await FixedTestData.EnsureAsync();
        var expected = new (Guid User, Guid Tenant, string[] Personas)[]
        {
            (FixedTestData.Users.MainAdmin, FixedTestData.TestMain, new[] { "Admin" }),
            (FixedTestData.Users.MainProjectOwner, FixedTestData.TestMain, new[] { "Project Owner" }),
            (FixedTestData.Users.MainMaker, FixedTestData.TestMain, new[] { "Author" }),
            (FixedTestData.Users.MainMakerTwo, FixedTestData.TestMain, new[] { "Author" }),
            (FixedTestData.Users.MainChecker, FixedTestData.TestMain, new[] { "Approver" }),
            (FixedTestData.Users.MainCheckerTwo, FixedTestData.TestMain, new[] { "Approver" }),
            (FixedTestData.Users.MainMakerChecker, FixedTestData.TestMain, new[] { "Approver", "Author" }),
            (FixedTestData.Users.MainAdminApprover, FixedTestData.TestMain, new[] { "Admin", "Approver" }),
            (FixedTestData.Users.MainViewer, FixedTestData.TestMain, new[] { "Viewer" }),
            (FixedTestData.Users.MainNoAccess, FixedTestData.TestMain, Array.Empty<string>()),
            (FixedTestData.Users.MainOperator, FixedTestData.TestMain, new[] { "Operator" }),
            (FixedTestData.Users.MainProjectOwnerTwo, FixedTestData.TestMain, new[] { "Project Owner" }),
            (FixedTestData.Users.SettingsAdmin, FixedTestData.TestSettings, new[] { "Admin" }),
            (FixedTestData.Users.SettingsAuthor, FixedTestData.TestSettings, new[] { "Author" }),
            (FixedTestData.Users.SettingsApprover, FixedTestData.TestSettings, new[] { "Approver" }),
            (FixedTestData.Users.SettingsViewer, FixedTestData.TestSettings, new[] { "Viewer" }),
            (FixedTestData.Users.SettingsProjectOwner, FixedTestData.TestSettings, new[] { "Project Owner" }),
            (FixedTestData.Users.SettingsOperator, FixedTestData.TestSettings, new[] { "Operator" }),
            (FixedTestData.Users.SettingsNoAccess, FixedTestData.TestSettings, Array.Empty<string>()),
            (FixedTestData.Users.SettingsMakerChecker, FixedTestData.TestSettings, new[] { "Approver", "Author" }),
            (FixedTestData.Users.IsolationProjectOwner, FixedTestData.TestIsolation, new[] { "Project Owner" }),
            (FixedTestData.Users.IsolationAdmin, FixedTestData.TestIsolation, new[] { "Admin" }),
            (FixedTestData.Users.IsolationAuthor, FixedTestData.TestIsolation, new[] { "Author" }),
            (FixedTestData.Users.AcmeAdmin, FixedTestData.AcmeCorp, new[] { "Admin" }),
        };

        foreach (var (user, tenant, personas) in expected)
        {
            var held = await QueryAsync(
                "SELECT r.Name FROM tenancy.TenantUserRoles tur JOIN tenancy.Roles r ON r.RoleId = tur.RoleId WHERE tur.TenantId = @T AND tur.UserId = @U ORDER BY r.Name;",
                ("@T", tenant), ("@U", user));
            Assert.Equal(personas.OrderBy(x => x), held);
            var member = await QueryAsync("SELECT COUNT(*) FROM tenancy.TenantUsers WHERE TenantId = @T AND UserId = @U;", ("@T", tenant), ("@U", user));
            Assert.Equal("1", member[0]);
        }

        var outsiderTenants = await QueryAsync("SELECT COUNT(*) FROM tenancy.TenantUsers WHERE UserId = @U;", ("@U", FixedTestData.Users.Outsider));
        Assert.Equal("0", outsiderTenants[0]);
        var users = await QueryAsync("SELECT COUNT(*) FROM tenancy.Users WHERE UserId = @U;", ("@U", FixedTestData.Users.Outsider));
        Assert.Equal("1", users[0]);
        Assert.Equal(25, FixedUserIds.Length);
    }

    /// <summary>RevokeAllPersonasAsync strips every persona grant of the locked tenant at once and the release restores the fixed grants.</summary>
    /// <remarks>Steps: 1. Lock Test Settings, revoke all, expect no grant rows in the tenant. 2. Dispose the lock. 3. Expect the 7 fixed Settings users' grants (Admin, Author, Approver, Viewer, Project Owner, Operator, Author+Approver = 8 rows) back.</remarks>
    [Fact]
    public async Task RevokeAllPersonas_StripsGrants_AndReleaseRestoresThem()
    {
        var lockScope = await FixedTestData.LockAsync(FixedTestData.TestSettings);
        try
        {
            await lockScope.RevokeAllPersonasAsync();
            Assert.Equal("0", (await QueryAsync("SELECT COUNT(*) FROM tenancy.TenantUserRoles WHERE TenantId = @T;", ("@T", FixedTestData.TestSettings)))[0]);
        }
        finally
        {
            await lockScope.DisposeAsync();
        }

        Assert.Equal("8", (await QueryAsync("SELECT COUNT(*) FROM tenancy.TenantUserRoles WHERE TenantId = @T;", ("@T", FixedTestData.TestSettings)))[0]);
    }

    /// <summary>The Operator persona the fixed Operator user holds carries exactly the five agreed codes.</summary>
    [Fact]
    public async Task FixedOperator_HoldsExactlyTheOperatorCodes()
    {
        await FixedTestData.EnsureAsync();
        var codes = await QueryAsync(@"SELECT p.Code FROM tenancy.TenantUserRoles tur
            JOIN tenancy.RolePermissions rp ON rp.RoleId = tur.RoleId
            JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId
            WHERE tur.UserId = @U ORDER BY p.Code;", ("@U", FixedTestData.Users.MainOperator));
        Assert.Equal(new[] { "queues.manage", "runs.cancel", "runs.start", "runs.view", "workflows.view" }, codes);
    }

    /// <summary>The five fixed service accounts exist with the right active flag and permission codes, and none holds a persona.</summary>
    [Fact]
    public async Task FixedServiceAccounts_HaveTheirShapes()
    {
        await FixedTestData.EnsureAsync();
        var expected = new (Guid Id, string ClientId, bool Active, string[] Codes)[]
        {
            (FixedTestData.ServiceAccounts.NoPermission, FixedTestData.ServiceAccounts.NoPermissionClientId, true, Array.Empty<string>()),
            (FixedTestData.ServiceAccounts.Inactive, FixedTestData.ServiceAccounts.InactiveClientId, false, new[] { "svc.credentials.lease", "svc.credentials.revoke" }),
            (FixedTestData.ServiceAccounts.LeaseOnly, FixedTestData.ServiceAccounts.LeaseOnlyClientId, true, new[] { "svc.credentials.lease" }),
            (FixedTestData.ServiceAccounts.RevokeOnly, FixedTestData.ServiceAccounts.RevokeOnlyClientId, true, new[] { "svc.credentials.revoke" }),
            (FixedTestData.ServiceAccounts.LeaseAndRevoke, FixedTestData.ServiceAccounts.LeaseAndRevokeClientId, true, new[] { "svc.credentials.lease", "svc.credentials.revoke" }),
        };

        foreach (var (id, clientId, active, codes) in expected)
        {
            var row = await QueryAsync("SELECT ClientId + '|' + CONVERT(varchar(1), IsActive) FROM tenancy.ServiceAccounts WHERE ServiceAccountId = @I;", ("@I", id));
            Assert.Equal($"{clientId}|{(active ? 1 : 0)}", Assert.Single(row));
            var held = await QueryAsync("SELECT PermissionCode FROM tenancy.ServiceAccountPermissions WHERE ServiceAccountId = @I ORDER BY PermissionCode;", ("@I", id));
            Assert.Equal(codes, held);
        }
    }

    /// <summary>Two concurrent holders of the Test Settings lock never overlap, and a holder starts from the fixed state.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Two tasks each take the lock, mark themselves inside, wait 300 ms, and leave; the highest number inside at once must be 1.
    /// 2. The first holder dirties the quota row and a user's display name inside its lock; the next holder, and the state after release, must see both reset.
    /// </remarks>
    [Fact]
    public async Task LockAsync_SerializesHolders_AndResetsTheTenant()
    {
        var inside = 0;
        var maxInside = 0;
        async Task HoldAsync()
        {
            await using var scope = await FixedTestData.LockAsync(FixedTestData.TestSettings);
            var now = Interlocked.Increment(ref inside);
            lock (this)
            {
                maxInside = Math.Max(maxInside, now);
            }

            await Task.Delay(300);
            Interlocked.Decrement(ref inside);
        }

        await Task.WhenAll(HoldAsync(), HoldAsync());
        Assert.Equal(1, maxInside);

        await using (var dirty = await FixedTestData.LockAsync(FixedTestData.TestSettings))
        {
            await using var connection = new SqlConnection(TestDatabase.ConnectionString());
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"UPDATE tenancy.TenantQuotas SET MaxActiveRuns = 1 WHERE TenantId = @T;
                UPDATE tenancy.Users SET DisplayName = N'changed' WHERE UserId = @U;
                DELETE FROM tenancy.TenantUserRoles WHERE TenantId = @T AND UserId = @U;";
            command.Parameters.AddWithValue("@T", FixedTestData.TestSettings);
            command.Parameters.AddWithValue("@U", FixedTestData.Users.SettingsAuthor);
            await command.ExecuteNonQueryAsync();
        }

        var quota = await QueryAsync("SELECT MaxActiveRuns FROM tenancy.TenantQuotas WHERE TenantId = @T;", ("@T", FixedTestData.TestSettings));
        Assert.Equal("50", quota[0]);
        var name = await QueryAsync("SELECT DisplayName FROM tenancy.Users WHERE UserId = @U;", ("@U", FixedTestData.Users.SettingsAuthor));
        Assert.Equal("Test Settings Author", name[0]);
        var roles = await QueryAsync(
            "SELECT r.Name FROM tenancy.TenantUserRoles t JOIN tenancy.Roles r ON r.RoleId = t.RoleId WHERE t.TenantId = @T AND t.UserId = @U;",
            ("@T", FixedTestData.TestSettings), ("@U", FixedTestData.Users.SettingsAuthor));
        Assert.Equal("Author", Assert.Single(roles));
    }

    /// <summary>Test Main's run quota is seeded high (Gateway-started runs never complete in the test host); the two lockable tenants keep the defaults.</summary>
    /// <remarks>Steps: 1. Ensure the seed ran (it updates an existing Main row). 2. Main allows 100000 active runs. 3. Settings and Isolation hold 50 / 5000000 / 500 / 5.</remarks>
    [Fact]
    public async Task Seed_GivesTestMainAHighRunQuota_AndTheLockableTenantsTheDefaults()
    {
        await FixedTestData.EnsureAsync();
        var main = await QueryAsync("SELECT MaxActiveRuns FROM tenancy.TenantQuotas WHERE TenantId = @T;", ("@T", FixedTestData.TestMain));
        Assert.Equal("100000", main[0]);
        foreach (var tenant in new[] { FixedTestData.TestSettings, FixedTestData.TestIsolation })
        {
            await using var held = await FixedTestData.LockAsync(tenant); // no other test is mid-change while the values are read
            var row = await QueryAsync("SELECT CONCAT(MaxActiveRuns, '/', MaxTokensPerDay, '/', MaxCredentialLeasesPerHour, '/', MaxQueueTriggerConcurrency) FROM tenancy.TenantQuotas WHERE TenantId = @T;", ("@T", tenant));
            Assert.Equal("50/5000000/500/5", row[0]);
        }
    }

    /// <summary>Only Test Settings and Test Isolation can be locked.</summary>
    [Fact]
    public async Task LockAsync_RefusesOtherTenants()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => FixedTestData.LockAsync(FixedTestData.TestMain));
    }

    /// <summary>UniqueName carries the sweep prefix and is unique; a scope's project and members are removed when it is disposed.</summary>
    /// <remarks>Steps: 1. Two names differ and start with "tst-". 2. Create a project with two members in a scope; it exists. 3. Dispose; it and its memberships are gone.</remarks>
    [Fact]
    public async Task Scope_CreatesAndRemovesItsProject()
    {
        Assert.StartsWith("tst-", FixedTestData.UniqueName("a b"));
        Assert.NotEqual(FixedTestData.UniqueName("x"), FixedTestData.UniqueName("x"));

        Guid projectId;
        var scope = FixedTestData.CreateScope();
        try
        {
            projectId = await scope.CreateProjectAsync(
                FixedTestData.TestMain, FixedTestData.Users.MainProjectOwner, "scope",
                (FixedTestData.Users.MainProjectOwner, FixedTestData.Personas.ProjectOwner), (FixedTestData.Users.MainViewer, FixedTestData.Personas.Viewer));
            var members = await QueryAsync("SELECT COUNT(*) FROM projects.ProjectMembers WHERE ProjectId = @P;", ("@P", projectId));
            Assert.Equal("2", members[0]);
        }
        finally
        {
            await scope.DisposeAsync();
        }

        Assert.Empty(scope.CleanupFailures);
        Assert.Equal("0", (await QueryAsync("SELECT COUNT(*) FROM projects.Projects WHERE ProjectId = @P;", ("@P", projectId)))[0]);
        Assert.Equal("0", (await QueryAsync("SELECT COUNT(*) FROM projects.ProjectMembers WHERE ProjectId = @P;", ("@P", projectId)))[0]);
    }

    /// <summary>The sweep removes a test-prefixed project older than an hour and keeps a fresh one and an unprefixed old one.</summary>
    /// <remarks>Steps: 1. Insert three projects in Test Main (old prefixed, fresh prefixed, old unprefixed). 2. Sweep. 3. Check each; remove the survivors by id.</remarks>
    [Fact]
    public async Task SweepAsync_RemovesOnlyOldTestPrefixedProjects()
    {
        await FixedTestData.EnsureAsync();
        var oldPrefixed = Guid.NewGuid();
        var freshPrefixed = Guid.NewGuid();
        var oldPlain = Guid.NewGuid();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        async Task InsertAsync(Guid id, string name, int ageHours)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, DATEADD(HOUR, -@H, SYSUTCDATETIME()));";
            command.Parameters.AddWithValue("@P", id);
            command.Parameters.AddWithValue("@T", FixedTestData.TestMain);
            command.Parameters.AddWithValue("@N", name);
            command.Parameters.AddWithValue("@U", FixedTestData.Users.MainAdmin);
            command.Parameters.AddWithValue("@H", ageHours);
            await command.ExecuteNonQueryAsync();
        }

        await InsertAsync(oldPrefixed, FixedTestData.UniqueName("sweep-old"), 3);
        await InsertAsync(freshPrefixed, FixedTestData.UniqueName("sweep-fresh"), 0);
        await InsertAsync(oldPlain, "sweep-plain-" + oldPlain.ToString("N"), 3);
        try
        {
            await FixedTestData.SweepAsync();
            Assert.Equal("0", (await QueryAsync("SELECT COUNT(*) FROM projects.Projects WHERE ProjectId = @P;", ("@P", oldPrefixed)))[0]);
            Assert.Equal("1", (await QueryAsync("SELECT COUNT(*) FROM projects.Projects WHERE ProjectId = @P;", ("@P", freshPrefixed)))[0]);
            Assert.Equal("1", (await QueryAsync("SELECT COUNT(*) FROM projects.Projects WHERE ProjectId = @P;", ("@P", oldPlain)))[0]);
        }
        finally
        {
            await using var cleanup = connection.CreateCommand();
            cleanup.CommandText = "DELETE FROM projects.Projects WHERE ProjectId IN (@A, @B, @C);";
            cleanup.Parameters.AddWithValue("@A", oldPrefixed);
            cleanup.Parameters.AddWithValue("@B", freshPrefixed);
            cleanup.Parameters.AddWithValue("@C", oldPlain);
            await cleanup.ExecuteNonQueryAsync();
        }
    }
}
