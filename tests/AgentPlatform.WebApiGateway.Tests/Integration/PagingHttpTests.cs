// File: PagingHttpTests.cs
// HTTP tests (real host, real JWT validation, real database) for server-side paging of the Gateway lists that grow
// (build-console-pagination): GET /api/v1/admin/users, /api/v1/assets, /api/v1/projects/{id}/members, /api/v1/agents
// and /api/v1/tools. Each route is seeded with 150 visible rows (set-based SQL) and proven to return
// { items, totalCount, page, pageSize }: page 2 of size 25 is exactly 25 rows of a 150 total (the page is cut in the data
// query, so only 25 rows are materialised), pages do not overlap, the page size is capped at 100, a past-the-end page is
// empty, no page parameters means the first page of 25, and filters and membership are applied BEFORE counting (rows of
// another project, archived rows and a search that excludes rows never inflate the total). The approvals route is covered by
// ApprovalsControllerTests (the paged inbox call, never the full list) and ApprovalPagingIntegrationTests (real query).
// The counts are whole-tenant counts, so the class runs in the fixed Test Isolation tenant under FixedTestData.LockAsync (queue step 16). The mass user rows
// ("PagingUser n", "Member n": 150 users cannot come from the 20 fixed users) are the one place this class inserts tenancy.Users rows; they carry a per-run tag
// in their email and are deleted in DisposeAsync.

using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Server-side paging of the Gateway's growing lists; see this file's header.</summary>
public sealed class PagingHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string NumbersSql = "(SELECT TOP (@Count) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects a CROSS JOIN sys.all_objects b) nums";

    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _t = null!;
    private Guid _projectA;
    private Guid _projectB;
    private FixedTestData.LockScope _lock = null!;
    private readonly string _tag = Guid.NewGuid().ToString("N")[..8];

    /// <summary>Creates the class with the shared host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public PagingHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>
    /// Takes the Test Isolation lock (the counts here are whole-tenant counts) and seeds two projects; the fixed Author is a member of project A only,
    /// and the fixed Admin is its Project Owner member.
    /// </summary>
    /// <remarks>Steps: 1. Lock Test Isolation (reset to empty). 2. Use the two fixed Isolation users. 3. Create projects A and B. 4. Add the two members to A.</remarks>
    public async Task InitializeAsync()
    {
        _lock = await FixedTestData.LockAsync(FixedTestData.TestIsolation);
        _t = await PersonaTenant.CreateIsolationAsync();
        _projectA = await NewProjectAsync("A");
        _projectB = await NewProjectAsync("B");
        await AddMemberAsync(_projectA, _t.Users["Author"], "Author");
        await AddMemberAsync(_projectA, _t.Users["Admin"], "Project Owner");
    }

    /// <summary>Removes the rows the tests seeded in the Isolation tenant (assets, agents, tools, the mass users) and releases the lock, which resets the tenant again.</summary>
    /// <remarks>
    /// Steps: 1. Delete the tenant's assets (the lock purges them anyway) and only the agents and tools this class seeded (named with its tag): other test projects leave published agents and tools in the
    /// Isolation tenant that an immutable version keeps from being deleted, so the tenant is not empty and a whole-tenant delete would be refused. 2. Delete the seeded mass users
    /// (display names "PagingUser n" and "Member n") with their tenant links and project memberships. 3. Release the lock (its reset removes the projects).
    /// </remarks>
    public async Task DisposeAsync()
    {
        try
        {
            await ExecAsync(@"
                DELETE FROM assets.Assets WHERE TenantId = @T;
                DELETE FROM agents.Agents WHERE TenantId = @T AND Name LIKE 'tst-%-' + @Tag + '-%' AND NOT EXISTS (SELECT 1 FROM agents.AgentVersions v WHERE v.AgentId = agents.Agents.AgentId);
                DELETE FROM agents.Tools WHERE TenantId = @T AND Name LIKE 'tst-%-' + @Tag + '-%' AND NOT EXISTS (SELECT 1 FROM agents.ToolVersions v WHERE v.ToolId = agents.Tools.ToolId);
                DELETE FROM projects.ProjectMembers WHERE TenantId = @T AND UserId IN (SELECT UserId FROM tenancy.Users WHERE Email LIKE 'paging-' + @Tag + '-%@example.com');
                DELETE FROM tenancy.TenantUsers WHERE TenantId = @T AND UserId IN (SELECT UserId FROM tenancy.Users WHERE Email LIKE 'paging-' + @Tag + '-%@example.com');
                DELETE FROM tenancy.Users WHERE Email LIKE 'paging-' + @Tag + '-%@example.com';",
                ("@T", _t.TenantId), ("@Tag", _tag));
        }
        finally
        {
            await _lock.DisposeAsync();
        }
    }

    /// <summary>Users: 150 in the tenant; page 2 of 25 is 25 rows; a search is applied before the count.</summary>
    [Fact]
    public async Task Users_Paging_Page2Of25_Total150_SearchFiltersBeforeCount()
    {
        var existing = await TenantUserCountAsync(); // the fixed Isolation users (three since the second Project Owner), counted and not assumed
        await SeedUsersAsync(150 - existing, "PagingUser");
        using var admin = await _t.ClientAsync(_factory, "Admin");

        await AssertPagingAsync(admin, "/api/v1/admin/users", 150);

        var searched = await GetPageAsync(admin, "/api/v1/admin/users?search=PagingUser&page=1&pageSize=25");
        Assert.Equal(150 - existing, searched.GetProperty("totalCount").GetInt32());
        Assert.Equal(25, searched.GetProperty("items").GetArrayLength());
    }

    /// <summary>Assets: the Author sees 160 (150 in project A, 10 tenant-wide) and not project B's 40; the Admin sees all 200. Counted after the membership filter.</summary>
    [Fact]
    public async Task Assets_Paging_Page2Of25_TotalCountsOnlyVisibleRows_MembershipBeforeCount()
    {
        await SeedAssetsAsync(_projectA, 150, "a");
        await SeedAssetsAsync(null, 10, "t");
        await SeedAssetsAsync(_projectB, 40, "b");
        using var admin = await _t.ClientAsync(_factory, "Admin");
        using var author = await _t.ClientAsync(_factory, "Author");

        await AssertPagingAsync(author, "/api/v1/assets", 160);
        await AssertPagingAsync(admin, "/api/v1/assets", 200);

        var onlyA = await GetPageAsync(author, $"/api/v1/assets?projectId={_projectA}&page=1&pageSize=25");
        Assert.Equal(150, onlyA.GetProperty("totalCount").GetInt32());
        var onlyB = await GetPageAsync(author, $"/api/v1/assets?projectId={_projectB}&page=1&pageSize=25");
        Assert.Equal(0, onlyB.GetProperty("totalCount").GetInt32());

        var shared = await GetPageAsync(author, "/api/v1/assets?sharedOnly=true&page=1&pageSize=25");
        Assert.Equal(10, shared.GetProperty("totalCount").GetInt32());
        Assert.Equal(10, shared.GetProperty("items").GetArrayLength());
    }

    /// <summary>Project members: 150 members of project A, page 2 of 25 is 25 rows; a caller outside project B gets the 404 before any count.</summary>
    [Fact]
    public async Task ProjectMembers_Paging_Page2Of25_Total150_NonMemberIs404()
    {
        await SeedUsersAsync(148, "Member");
        await ExecAsync(@"INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId)
                          SELECT @P, tu.UserId, (SELECT RoleId FROM tenancy.Roles WHERE Name = 'Viewer'), DATEADD(second, ROW_NUMBER() OVER (ORDER BY tu.UserId), SYSUTCDATETIME()), @T
                          FROM tenancy.TenantUsers tu JOIN tenancy.Users u ON u.UserId = tu.UserId
                          WHERE tu.TenantId = @T AND u.DisplayName LIKE 'Member %';",
            ("@P", _projectA), ("@T", _t.TenantId));
        using var author = await _t.ClientAsync(_factory, "Author");

        await AssertPagingAsync(author, $"/api/v1/projects/{_projectA}/members", 150);

        using var hidden = await author.GetAsync($"/api/v1/projects/{_projectB}/members?page=1&pageSize=25");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.DoesNotContain("totalCount", await hidden.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>Agents: 150 tenant-wide plus 20 in project B and 10 archived; the project filter and the archived filter apply before the count.</summary>
    [Fact]
    public async Task Agents_Paging_Page2Of25_Total150_FiltersBeforeCount()
    {
        // The Isolation tenant keeps agents other test projects published (immutable), so the totals are the baseline taken before seeding plus what this test seeds.
        var visibleBefore = await CountRowsAsync("agents.Agents", "ArchivedAt IS NULL");
        var tenantWideBefore = await CountRowsAsync("agents.Agents", "ArchivedAt IS NULL AND ProjectId IS NULL");
        await SeedCatalogAsync("agents.Agents", "AgentId", 150, null, archived: false, prefix: $"tst-agent-w-{_tag}");
        await SeedCatalogAsync("agents.Agents", "AgentId", 20, _projectB, archived: false, prefix: $"tst-agent-b-{_tag}");
        await SeedCatalogAsync("agents.Agents", "AgentId", 10, null, archived: true, prefix: $"tst-agent-x-{_tag}");
        using var admin = await _t.ClientAsync(_factory, "Admin");

        await AssertPagingAsync(admin, "/api/v1/agents", visibleBefore + 170);

        var forA = await GetPageAsync(admin, $"/api/v1/agents?projectId={_projectA}&page=1&pageSize=25");
        Assert.Equal(tenantWideBefore + 150, forA.GetProperty("totalCount").GetInt32());
        var second = await GetPageAsync(admin, $"/api/v1/agents?projectId={_projectA}&page=2&pageSize=25");
        Assert.Equal(25, second.GetProperty("items").GetArrayLength());
    }

    /// <summary>Tools: 150 tenant-wide plus 20 in project B and 10 archived; archived rows only count when asked for (and allowed).</summary>
    [Fact]
    public async Task Tools_Paging_Page2Of25_Total150_FiltersBeforeCount()
    {
        // The Isolation tenant keeps tools other test projects published (immutable), so the totals are the baseline taken before seeding plus what this test seeds.
        var visibleBefore = await CountRowsAsync("agents.Tools", "ArchivedAt IS NULL");
        var tenantWideBefore = await CountRowsAsync("agents.Tools", "ArchivedAt IS NULL AND ProjectId IS NULL");
        var everythingBefore = await CountRowsAsync("agents.Tools", "1 = 1");
        await SeedCatalogAsync("agents.Tools", "ToolId", 150, null, archived: false, prefix: $"tst-tool-w-{_tag}");
        await SeedCatalogAsync("agents.Tools", "ToolId", 20, _projectB, archived: false, prefix: $"tst-tool-b-{_tag}");
        await SeedCatalogAsync("agents.Tools", "ToolId", 10, null, archived: true, prefix: $"tst-tool-x-{_tag}");
        using var admin = await _t.ClientAsync(_factory, "Admin");

        await AssertPagingAsync(admin, "/api/v1/tools", visibleBefore + 170);

        var forA = await GetPageAsync(admin, $"/api/v1/tools?projectId={_projectA}&page=2&pageSize=25");
        Assert.Equal(tenantWideBefore + 150, forA.GetProperty("totalCount").GetInt32());
        Assert.Equal(25, forA.GetProperty("items").GetArrayLength());
        var withArchived = await GetPageAsync(admin, "/api/v1/tools?includeArchived=true&page=1&pageSize=25");
        Assert.Equal(everythingBefore + 180, withArchived.GetProperty("totalCount").GetInt32());
    }

    /// <summary>With no page parameters the first page at the default size (25) comes back in the envelope.</summary>
    [Fact]
    public async Task NoPageParameters_ReturnsFirstPageAtDefaultSize()
    {
        var existing = await TenantUserCountAsync();
        await SeedUsersAsync(40, "PagingUser");
        using var admin = await _t.ClientAsync(_factory, "Admin");
        var body = JsonDocument.Parse(await admin.GetStringAsync("/api/v1/admin/users")).RootElement;
        Assert.Equal(1, body.GetProperty("page").GetInt32());
        Assert.Equal(25, body.GetProperty("pageSize").GetInt32());
        Assert.Equal(25, body.GetProperty("items").GetArrayLength());
        Assert.Equal(existing + 40, body.GetProperty("totalCount").GetInt32());
    }

    /// <summary>The shared paging assertions for one route holding <paramref name="expectedTotal"/> visible rows.</summary>
    /// <param name="client">The caller.</param>
    /// <param name="path">The list route without a query string.</param>
    /// <param name="expectedTotal">How many rows the caller should see in total (at least 125).</param>
    /// <remarks>
    /// Steps:
    /// 1. Read page 1 and page 2 at size 25: 25 rows each, the right total, no row on both pages.
    /// 2. Read at size 1000: the size is capped at 100 and exactly 100 rows are returned.
    /// 3. Read a page far past the end: no rows, the same total.
    /// </remarks>
    private static async Task AssertPagingAsync(HttpClient client, string path, int expectedTotal)
    {
        var first = await GetPageAsync(client, $"{path}?page=1&pageSize=25");
        var second = await GetPageAsync(client, $"{path}?page=2&pageSize=25");
        Assert.Equal(expectedTotal, first.GetProperty("totalCount").GetInt32());
        Assert.Equal(expectedTotal, second.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, first.GetProperty("page").GetInt32());
        Assert.Equal(2, second.GetProperty("page").GetInt32());
        Assert.Equal(25, first.GetProperty("pageSize").GetInt32());
        Assert.Equal(25, first.GetProperty("items").GetArrayLength());
        Assert.Equal(25, second.GetProperty("items").GetArrayLength());
        Assert.Empty(first.GetProperty("items").EnumerateArray().Select(i => i.GetRawText()).Intersect(second.GetProperty("items").EnumerateArray().Select(i => i.GetRawText())));

        var capped = await GetPageAsync(client, $"{path}?pageSize=1000");
        Assert.Equal(100, capped.GetProperty("pageSize").GetInt32());
        Assert.Equal(100, capped.GetProperty("items").GetArrayLength());

        var past = await GetPageAsync(client, $"{path}?page=500&pageSize=25");
        Assert.Equal(0, past.GetProperty("items").GetArrayLength());
        Assert.Equal(expectedTotal, past.GetProperty("totalCount").GetInt32());
    }

    /// <summary>GETs a paged route and returns its JSON body, asserting 200.</summary>
    /// <param name="client">The caller.</param>
    /// <param name="url">The full route and query.</param>
    private static async Task<JsonElement> GetPageAsync(HttpClient client, string url)
    {
        using var response = await client.GetAsync(url);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Inserts <paramref name="count"/> tenant users named "prefix n" in one set-based statement.</summary>
    /// <param name="count">How many users.</param>
    /// <param name="prefix">The display-name prefix.</param>
    private async Task SeedUsersAsync(int count, string prefix) =>
        await ExecAsync($@"
            DECLARE @ids TABLE (UserId UNIQUEIDENTIFIER, N INT);
            INSERT INTO @ids SELECT NEWID(), n FROM {NumbersSql};
            INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName, CreatedAt)
            SELECT UserId, CONCAT('paging-', @Tag, '-', REPLACE(CAST(UserId AS NVARCHAR(36)), '-', ''), '@example.com'), CONCAT('paging-sub-', @Tag, '-', CAST(UserId AS NVARCHAR(36))), CONCAT(@Prefix, ' ', N), SYSUTCDATETIME() FROM @ids;
            INSERT INTO tenancy.TenantUsers (TenantId, UserId, JoinedAt) SELECT @T, UserId, SYSUTCDATETIME() FROM @ids;",
            ("@Count", count), ("@Prefix", prefix), ("@T", _t.TenantId), ("@Tag", _tag));

    /// <summary>Inserts <paramref name="count"/> text assets in one set-based statement.</summary>
    /// <param name="projectId">The project, or null for tenant-wide assets.</param>
    /// <param name="count">How many assets.</param>
    /// <param name="prefix">A name prefix (names must be unique per tenant and project).</param>
    private async Task SeedAssetsAsync(Guid? projectId, int count, string prefix) =>
        await ExecAsync($@"
            INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, TextValue, CreatedAt, UpdatedAt)
            SELECT NEWID(), @T, @P, CONCAT(@Prefix, '-', n), 1, 'v', SYSUTCDATETIME(), DATEADD(second, -n, SYSUTCDATETIME()) FROM {NumbersSql};",
            ("@Count", count), ("@T", _t.TenantId), ("@P", projectId), ("@Prefix", prefix));

    /// <summary>Inserts <paramref name="count"/> agents or tools in one set-based statement.</summary>
    /// <param name="table">agents.Agents or agents.Tools.</param>
    /// <param name="idColumn">The primary-key column.</param>
    /// <param name="count">How many rows.</param>
    /// <param name="projectId">The project, or null for tenant-wide rows.</param>
    /// <param name="archived">True to set ArchivedAt.</param>
    /// <param name="prefix">A unique name prefix.</param>
    private async Task SeedCatalogAsync(string table, string idColumn, int count, Guid? projectId, bool archived, string prefix)
    {
        var owner = table == "agents.Agents" ? ", OwnerUserId" : string.Empty;
        var ownerValue = table == "agents.Agents" ? ", @U" : string.Empty;
        await ExecAsync($@"
            INSERT INTO {table} ({idColumn}, TenantId, ProjectId, Name, Description{owner}, CreatedAt, ArchivedAt)
            SELECT NEWID(), @T, @P, CONCAT(@Prefix, '-', n), N'd'{ownerValue}, SYSUTCDATETIME(), CASE WHEN @Archived = 1 THEN SYSUTCDATETIME() END FROM {NumbersSql};",
            ("@Count", count), ("@T", _t.TenantId), ("@P", projectId), ("@Prefix", prefix), ("@Archived", archived ? 1 : 0), ("@U", _t.Users["Admin"]));
    }

    /// <summary>Counts the tenant's rows of a table that match a condition (the baseline a test takes BEFORE it seeds, because the Isolation tenant keeps rows of other test projects).</summary>
    /// <param name="table">The table.</param>
    /// <param name="condition">A SQL condition on the table's columns.</param>
    /// <returns>The row count.</returns>
    private async Task<int> CountRowsAsync(string table, string condition) =>
        (int)await PersonaTenant.ScalarAsync($"SELECT COUNT(*) FROM {table} WHERE TenantId = @T AND {condition};", ("@T", _t.TenantId));

    /// <summary>Counts the members of the Isolation tenant (its fixed users, plus any rows other tests left).</summary>
    /// <returns>The member count.</returns>
    private async Task<int> TenantUserCountAsync() => (int)await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM tenancy.TenantUsers WHERE TenantId = @T;", ("@T", _t.TenantId));

    /// <summary>Executes a parameterized statement against the test database.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Its parameters.</param>
    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 180; // the cleanup deletes seeded users, which scans every table that references a user; slow on the loaded shared database
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Inserts an active project in the tenant.</summary>
    /// <param name="label">A name prefix.</param>
    private async Task<Guid> NewProjectAsync(string label)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());",
            ("@P", id), ("@T", _t.TenantId), ("@N", $"{label}-{id:N}"), ("@U", _t.Users["Admin"]));
        return id;
    }

    /// <summary>Adds a member row with a persona role (by name).</summary>
    /// <param name="projectId">The project.</param>
    /// <param name="userId">The user.</param>
    /// <param name="roleName">The persona role name.</param>
    private async Task AddMemberAsync(Guid projectId, Guid userId, string roleName) =>
        await ExecAsync("INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, AddedAt, TenantId) SELECT @P, @U, RoleId, SYSUTCDATETIME(), @T FROM tenancy.Roles WHERE Name = @R;",
            ("@P", projectId), ("@U", userId), ("@T", _t.TenantId), ("@R", roleName));
}
