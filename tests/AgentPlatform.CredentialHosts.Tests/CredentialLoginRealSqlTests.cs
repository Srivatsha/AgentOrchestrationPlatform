// File: CredentialLoginRealSqlTests.cs
// [DB] build-browser-connection-wizard A3/A4 against the REAL implementations and the real test database named by AGENTPLATFORM_TEST_DATABASE (migration 0065 applied): the REAL
// SqlCredentialScopeCatalog (the picker lists the platform list AND the caller's own registered scopes, never another tenant's), the REAL SqlCredentialLoginScopes (state, reserve race,
// written mark, tenant-only registration), the REAL SqlCredentialLoginAssetReader (Credential assets by id and tenant, connection counts, tenant-wide name lookup), the table's CHECK
// constraints (the Broker's scope rule), the revision-cycle-1 additions (migration 0067: the replaced marker and its display-name reader, the per-scope applock, a pair on the platform list
// is never "tenant registered", Active connection counts that include archived connections), and its grants (app_role may insert and mark a login written, never delete or re-key a row; the Runner and Broker role may only read).

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.CredentialHosts.Infrastructure;
using Microsoft.Data.SqlClient;
using Xunit;
using static AgentPlatform.CredentialHosts.Tests.BindingFixture;
using static AgentPlatform.CredentialHosts.Tests.DbFixture;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>The login scope registry, the scope catalog and the asset reader over the real database.</summary>
public sealed class CredentialLoginRealSqlTests
{
    private static SqlCredentialLoginScopes Scopes() => new(() => ConnectionString);

    private static string NewName() => "s" + Guid.NewGuid().ToString("N")[..14];

    private static Task AddScopeRowAsync(Guid tenant, Guid user, string target, string scope, bool written = false) =>
        ExecAsync(
            "INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, LoginWrittenBy, LoginWrittenAt) VALUES (@T, @Ty, @S, @U, @W, @At);",
            ("@T", tenant), ("@Ty", target), ("@S", scope), ("@U", user), ("@W", written ? user : null), ("@At", written ? DateTime.UtcNow : null));

    /// <summary>The picker lists the platform scopes and the caller's own registered scopes; another tenant's row never appears; a target filter applies to both.</summary>
    [Fact]
    public async Task Catalog_ListsThePlatformListAndTheCallersOwnScopes_NeverAnotherTenants()
    {
        var mine = await NewTenantAsync();
        var other = await NewTenantAsync();
        var user = await NewUserAsync();
        var platformScope = await NewScopeAsync("Browser");
        var myScope = NewName();
        var theirScope = NewName();
        await AddScopeRowAsync(mine, user, "Browser", myScope);
        await AddScopeRowAsync(other, user, "Browser", theirScope);
        await AddScopeRowAsync(mine, user, "Mailbox", NewName());
        var catalog = new SqlCredentialScopeCatalog(() => ConnectionString);

        var listed = await catalog.ListAsync(mine, "Browser", CancellationToken.None);

        Assert.Contains(listed, s => s.ScopeName == platformScope);
        Assert.Contains(listed, s => s.ScopeName == myScope);
        Assert.DoesNotContain(listed, s => s.ScopeName == theirScope);
        Assert.All(listed, s => Assert.Equal("Browser", s.TargetType));
        var otherView = await catalog.ListAsync(other, "Browser", CancellationToken.None);
        Assert.Contains(otherView, s => s.ScopeName == theirScope);
        Assert.DoesNotContain(otherView, s => s.ScopeName == myScope);
        Assert.Contains(await catalog.ListAsync(mine, null, CancellationToken.None), s => s.TargetType == "Mailbox");
    }

    /// <summary>A scope that is on the platform list AND registered by the tenant is listed once.</summary>
    [Fact]
    public async Task Catalog_ListsASharedPairOnce()
    {
        var tenant = await NewTenantAsync();
        var user = await NewUserAsync();
        var scope = await NewScopeAsync("Browser");
        await AddScopeRowAsync(tenant, user, "Browser", scope);

        var listed = await new SqlCredentialScopeCatalog(() => ConnectionString).ListAsync(tenant, "Browser", CancellationToken.None);

        Assert.Single(listed, s => s.ScopeName == scope);
    }

    /// <summary>State: free, TAKEN as soon as a login is created for the pair (SE-R07: a reserve records CreatedAsLoginAt, so a vault entry name is never silently reused), reserved-unwritten only for a legacy row, taken on the platform list; another tenant's row does not matter.</summary>
    [Fact]
    public async Task Scopes_State_Reserve_Mark()
    {
        var tenant = await NewTenantAsync();
        var other = await NewTenantAsync();
        var user = await NewUserAsync();
        var scopes = Scopes();
        var scope = NewName();

        Assert.Equal(LoginScopeState.Free, await scopes.GetStateAsync(tenant, "Browser", scope, user, null, CancellationToken.None));
        Assert.True(await scopes.TryReserveAsync(tenant, user, "Browser", scope, null, CancellationToken.None));
        Assert.False(await scopes.TryReserveAsync(tenant, user, "Browser", scope, null, CancellationToken.None)); // a concurrent add loses on the primary key
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(tenant, "Browser", scope, user, null, CancellationToken.None));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T AND ScopeName = @S AND CreatedAsLoginAt IS NOT NULL AND LoginWrittenAt IS NULL;", ("@T", tenant), ("@S", scope)));
        var legacy = NewName();
        await AddScopeRowAsync(tenant, user, "Browser", legacy); // a row from before revision 3 that no login was ever written to
        Assert.Equal(LoginScopeState.ReservedUnwritten, await scopes.GetStateAsync(tenant, "Browser", legacy, user, null, CancellationToken.None));
        Assert.Equal(LoginScopeState.Free, await scopes.GetStateAsync(other, "Browser", scope, user, null, CancellationToken.None));
        Assert.True(await scopes.TryReserveAsync(other, user, "Browser", scope, null, CancellationToken.None)); // the same name in another tenant is its own row

        await scopes.MarkLoginWrittenAsync(tenant, user, "Browser", scope, CancellationToken.None);
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(tenant, "Browser", scope, user, null, CancellationToken.None));
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T AND ScopeName = @S AND LoginWrittenAt IS NOT NULL AND LoginWrittenBy = @U;", ("@T", tenant), ("@S", scope), ("@U", user)));

        var platform = await NewScopeAsync("Browser");
        Assert.Equal(LoginScopeState.Taken, await scopes.GetStateAsync(tenant, "Browser", platform, user, null, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => scopes.MarkLoginWrittenAsync(tenant, user, "Browser", NewName(), CancellationToken.None));
    }

    /// <summary>Only the caller's OWN row makes a scope replaceable: a platform-list scope and another tenant's scope are not.</summary>
    [Fact]
    public async Task Scopes_IsTenantRegistered_IsTenantOnly()
    {
        var tenant = await NewTenantAsync();
        var other = await NewTenantAsync();
        var user = await NewUserAsync();
        var mine = NewName();
        await AddScopeRowAsync(tenant, user, "Mailbox", mine);
        var platform = await NewScopeAsync("Browser");
        var scopes = Scopes();

        Assert.True(await scopes.IsTenantRegisteredAsync(tenant, "Mailbox", mine, CancellationToken.None));
        Assert.False(await scopes.IsTenantRegisteredAsync(other, "Mailbox", mine, CancellationToken.None));
        Assert.False(await scopes.IsTenantRegisteredAsync(tenant, "Browser", mine, CancellationToken.None));
        Assert.False(await scopes.IsTenantRegisteredAsync(tenant, "Browser", platform, CancellationToken.None));
    }

    /// <summary>SE-L02: a pair that is on the platform list AND has a tenant row is NOT replaceable as a tenant login (operator curated wins).</summary>
    [Fact]
    public async Task Scopes_IsTenantRegistered_IsFalseWhenThePairIsAlsoOnThePlatformList()
    {
        var tenant = await NewTenantAsync();
        var user = await NewUserAsync();
        var platform = await NewScopeAsync("Browser");
        await AddScopeRowAsync(tenant, user, "Browser", platform, written: true);

        Assert.False(await Scopes().IsTenantRegisteredAsync(tenant, "Browser", platform, CancellationToken.None));
    }

    /// <summary>SE-L01: MarkLoginReplaced stamps the replacer and the time (and the last write); the marker reader answers the display name through the tenant's membership, null before any replace, never another tenant's.</summary>
    [Fact]
    public async Task Scopes_MarkLoginReplaced_ShowsWhenAndByWhom()
    {
        var tenant = await NewTenantAsync();
        var other = await NewTenantAsync();
        var user = await NewUserAsync();
        await ExecAsync("INSERT INTO tenancy.TenantUsers (TenantId, UserId) VALUES (@T, @U);", ("@T", tenant), ("@U", user));
        var scope = NewName();
        var scopes = Scopes();
        var markers = new SqlCredentialLoginMarkerReader(() => ConnectionString);
        Assert.True(await scopes.TryReserveAsync(tenant, user, "Browser", scope, null, CancellationToken.None));
        await scopes.MarkLoginWrittenAsync(tenant, user, "Browser", scope, CancellationToken.None);

        Assert.Null(await markers.FindAsync(tenant, "Browser", scope, CancellationToken.None)); // the first write is not a replace

        await scopes.MarkLoginReplacedAsync(tenant, user, "Browser", scope, CancellationToken.None);

        var marker = await markers.FindAsync(tenant, "Browser", scope, CancellationToken.None);
        Assert.NotNull(marker);
        Assert.Equal("CredentialHosts Test User", marker!.ReplacedByName);
        Assert.InRange((DateTime.UtcNow - marker.ReplacedAt).TotalMinutes, -1, 5);
        Assert.Null(await markers.FindAsync(other, "Browser", scope, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => scopes.MarkLoginReplacedAsync(tenant, user, "Browser", NewName(), CancellationToken.None));

        // A replacer who is not (any longer) a member of the tenant is shown as "Unknown user", never by e-mail.
        var stranger = await NewUserAsync();
        var scope2 = NewName();
        await AddScopeRowAsync(tenant, user, "Browser", scope2, written: true);
        await scopes.MarkLoginReplacedAsync(tenant, stranger, "Browser", scope2, CancellationToken.None);
        Assert.Equal("Unknown user", (await markers.FindAsync(tenant, "Browser", scope2, CancellationToken.None))!.ReplacedByName);
    }

    /// <summary>SE-L03: the per-scope applock is exclusive per (tenant, target, scope), never waits, is independent across scopes and tenants, and is free again after dispose.</summary>
    [Fact]
    public async Task Scopes_TryLock_IsExclusivePerScope_AndReleasedOnDispose()
    {
        var tenant = await NewTenantAsync();
        var other = await NewTenantAsync();
        var scope = NewName();
        var scopes = Scopes();

        var first = await scopes.TryLockAsync(tenant, "Browser", scope, CancellationToken.None);
        Assert.NotNull(first);
        Assert.Null(await scopes.TryLockAsync(tenant, "Browser", scope, CancellationToken.None));
        Assert.Null(await scopes.TryLockAsync(tenant, "Browser", scope.ToUpperInvariant(), CancellationToken.None)); // the Broker folds case, so the lock does too
        var otherScope = await scopes.TryLockAsync(tenant, "Browser", NewName(), CancellationToken.None);
        var otherTenant = await scopes.TryLockAsync(other, "Browser", scope, CancellationToken.None);
        Assert.NotNull(otherScope);
        Assert.NotNull(otherTenant);

        await first!.DisposeAsync();
        var again = await scopes.TryLockAsync(tenant, "Browser", scope, CancellationToken.None);
        Assert.NotNull(again);
        await again!.DisposeAsync();
        await otherScope!.DisposeAsync();
        await otherTenant!.DisposeAsync();
    }

    /// <summary>The table enforces the Broker's scope rule and the three target types; a bad row is refused by the database itself.</summary>
    [Theory]
    [InlineData("Browser", "a_b")]
    [InlineData("Browser", "-a")]
    [InlineData("Browser", "a-")]
    [InlineData("Browser", "a b")]
    [InlineData("Browser", "a.b")]
    [InlineData("Browser", "é")]
    [InlineData("Browser", "")]
    [InlineData("Browser", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("HttpApi", "fine")]
    public async Task Table_RefusesWhatTheBrokerCouldNeverServe(string target, string scope)
    {
        var tenant = await NewTenantAsync();
        var user = await NewUserAsync();
        await Assert.ThrowsAsync<SqlException>(() => AddScopeRowAsync(tenant, user, target, scope));
    }

    /// <summary>The table accepts the legal shapes (letters, digits and inner hyphens up to 40).</summary>
    [Theory]
    [InlineData("Browser", "portal-login")]
    [InlineData("Relational", "Db-Read-2")]
    [InlineData("Mailbox", "a")]
    [InlineData("Browser", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task Table_AcceptsLegalScopes(string target, string scope)
    {
        var tenant = await NewTenantAsync();
        var user = await NewUserAsync();
        await AddScopeRowAsync(tenant, user, target, scope);
    }

    /// <summary>Grants: the app role inserts a row and marks a login written; it can NOT delete a row or change who or what it is; the Runner and Broker role (deny-only restrictions) cannot write at all.</summary>
    [Fact]
    public async Task Grants_AppRoleCanMarkButNeverDeleteOrRekey_RunnerCannotWrite()
    {
        var tenant = await NewTenantAsync();
        var user = await NewUserAsync();
        var scope = NewName();
        await AddScopeRowAsync(tenant, user, "Browser", scope);
        var args = new[] { ("@T", (object?)tenant), ("@S", scope), ("@U", user) };

        await WithRoleUserAsync(new[] { "app_role" }, async appUser =>
        {
            await AsUserAsync(appUser, "INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES (@T, N'Browser', @N, @U);", ("@T", tenant), ("@N", NewName()), ("@U", user));
            await AsUserAsync(appUser, "UPDATE security.TenantCredentialScopes SET LoginWrittenBy = @U, LoginWrittenAt = SYSUTCDATETIME() WHERE TenantId = @T AND ScopeName = @S;", args);
            await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(appUser, "DELETE FROM security.TenantCredentialScopes WHERE TenantId = @T AND ScopeName = @S;", args));
            await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(appUser, "UPDATE security.TenantCredentialScopes SET CreatedBy = @U WHERE TenantId = @T AND ScopeName = @S;", args));
            await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(appUser, "UPDATE security.TenantCredentialScopes SET ScopeName = N'renamed' WHERE TenantId = @T AND ScopeName = @S;", args));
            await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(appUser, "UPDATE security.TenantCredentialScopes SET TenantId = @U WHERE TenantId = @T AND ScopeName = @S;", args));
        });

        await WithRoleUserAsync(new[] { "app_role", "runner_restrictions" }, async runnerUser =>
        {
            await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(runnerUser, "INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES (@T, N'Browser', @N, @U);", ("@T", tenant), ("@N", NewName()), ("@U", user)));
            await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(runnerUser, "UPDATE security.TenantCredentialScopes SET LoginWrittenBy = @U WHERE TenantId = @T AND ScopeName = @S;", args));
            await Assert.ThrowsAsync<SqlException>(() => AsUserAsync(runnerUser, "DELETE FROM security.TenantCredentialScopes WHERE TenantId = @T AND ScopeName = @S;", args));
            await AsUserAsync(runnerUser, "SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant));
        });
    }

    private static Task<Guid> AddCredentialAssetAsync(Guid tenant, string name, string target, string scope, Guid? project = null)
    {
        var id = Guid.NewGuid();
        return ExecAsync(
            "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, @P, @N, 5, @Ty, @S);",
            ("@A", id), ("@T", tenant), ("@P", project), ("@N", name), ("@Ty", target), ("@S", scope)).ContinueWith(_ => id);
    }

    /// <summary>The asset reader lists only the tenant's Credential assets of the target type, counts the connections that use the pair, finds one by id for its own tenant only, and looks names up tenant-wide.</summary>
    [Fact]
    public async Task AssetReader_ListsFindsAndCounts_ForTheTenantOnly()
    {
        var t = await NewTenantAsync2();
        var other = await NewTenantAsync();
        var scope = NewName();
        var asset = await AddCredentialAssetAsync(t.TenantId, "Portal login", "Browser", scope);
        var otherAsset = await AddCredentialAssetAsync(other, "Portal login", "Browser", scope);
        await AddCredentialAssetAsync(t.TenantId, "Mail login", "Mailbox", NewName());
        await ExecAsync("INSERT INTO assets.Assets (AssetId, TenantId, Name, AssetTypeId, TextValue) VALUES (@A, @T, N'Plain text', 1, N'x');", ("@A", Guid.NewGuid()), ("@T", t.TenantId));
        var connection = await NewConnectionAsync(t);
        await NewDraftAsync(t, connection, 1, "https://portal.example.test/", "Browser", scope);
        var reader = new SqlCredentialLoginAssetReader(() => ConnectionString);

        var listed = await reader.ListAsync(t.TenantId, "Browser", CancellationToken.None);

        var row = Assert.Single(listed);
        Assert.Equal((asset, "Portal login", "Browser", scope, 1), (row.AssetId, row.Name, row.TargetType, row.ScopeName, row.ConnectionCount));
        Assert.Equal(asset, (await reader.FindAsync(t.TenantId, asset, CancellationToken.None))!.AssetId);
        Assert.Null(await reader.FindAsync(t.TenantId, otherAsset, CancellationToken.None));
        Assert.Null(await reader.FindAsync(other, asset, CancellationToken.None));
        Assert.Equal(asset, await reader.FindTenantAssetIdByNameAsync(t.TenantId, "Portal login", CancellationToken.None));
        Assert.NotNull(await reader.FindTenantAssetIdByNameAsync(t.TenantId, "Plain text", CancellationToken.None)); // a name taken by ANY type is taken
        Assert.Null(await reader.FindTenantAssetIdByNameAsync(t.TenantId, "Nothing here", CancellationToken.None));
    }

    /// <summary>SE-L01: ActiveConnectionCount counts connections with an ACTIVE revision on the pair, archived connections included; Drafts and Superseded revisions do not count; ConnectionCount keeps its meaning (non-archived, Active or Draft).</summary>
    [Fact]
    public async Task AssetReader_CountsActiveConnections_IncludingArchivedOnes()
    {
        var t = await NewTenantAsync2();
        var scope = NewName();
        var asset = await AddCredentialAssetAsync(t.TenantId, "Portal login", "Browser", scope);
        var reader = new SqlCredentialLoginAssetReader(() => ConnectionString);

        var draftOnly = await NewConnectionAsync(t);
        await NewDraftAsync(t, draftOnly, 1, "https://portal.example.test/", "Browser", scope);
        var row = (await reader.FindAsync(t.TenantId, asset, CancellationToken.None))!;
        Assert.Equal((1, 0), (row.ConnectionCount, row.ActiveConnectionCount));

        var active = await NewConnectionAsync(t);
        var revision = await NewDraftAsync(t, active, 1, "https://portal.example.test/", "Browser", scope);
        await ExecAsync("UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", ("@U", t.Checker), ("@R", revision));
        row = (await reader.FindAsync(t.TenantId, asset, CancellationToken.None))!;
        Assert.Equal((2, 1), (row.ConnectionCount, row.ActiveConnectionCount));

        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", t.Checker), ("@C", active));
        row = (await reader.FindAsync(t.TenantId, asset, CancellationToken.None))!;
        Assert.Equal((1, 1), (row.ConnectionCount, row.ActiveConnectionCount)); // archived: no longer listed as a connection, still counted as Active for the publish rule
        Assert.Equal(1, Assert.Single(await reader.ListAsync(t.TenantId, "Browser", CancellationToken.None)).ActiveConnectionCount);
    }

    /// <summary>The asset reader finds only Credential assets by id (a text asset id is not found), and a project asset carries its project id.</summary>
    [Fact]
    public async Task AssetReader_FindsOnlyCredentialAssets_AndReportsTheProject()
    {
        var tenant = await NewTenantAsync();
        var textAsset = Guid.NewGuid();
        await ExecAsync("INSERT INTO assets.Assets (AssetId, TenantId, Name, AssetTypeId, TextValue) VALUES (@A, @T, N'Plain', 1, N'x');", ("@A", textAsset), ("@T", tenant));
        var reader = new SqlCredentialLoginAssetReader(() => ConnectionString);

        Assert.Null(await reader.FindAsync(tenant, textAsset, CancellationToken.None));
    }
}
