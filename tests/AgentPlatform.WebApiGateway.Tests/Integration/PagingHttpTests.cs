// File: PagingHttpTests.cs
// HTTP tests (real host, real JWT validation, real database) for server-side paging of the Gateway lists that grow
// (build-console-pagination): GET /api/v1/admin/users, /api/v1/assets, /api/v1/projects/{id}/members, /api/v1/agents
// and /api/v1/tools. Each route is proven to return { items, totalCount, page, pageSize }: a first and a second page
// that do not overlap, a total that counts every row, the page size capped at 100, a past-the-end page that is empty,
// and (assets, members) membership filtering applied BEFORE counting so a total never reveals another project's rows.
// The approvals route is covered by ApprovalsControllerTests.List_Paging_* and ProjectMembershipChatApprovalsHttpTests.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Server-side paging of the Gateway's growing lists; see this file's header.</summary>
public sealed class PagingHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _t = null!;
    private Guid _projectA;
    private Guid _projectB;

    /// <summary>Creates the class with the shared host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public PagingHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds a throwaway tenant with two projects; the Author is a member of project A only.</summary>
    public async Task InitializeAsync()
    {
        _t = await PersonaTenant.CreateAsync();
        _projectA = await NewProjectAsync("A");
        _projectB = await NewProjectAsync("B");
        await AddMemberAsync(_projectA, _t.Users["Author"], "Author");
        await AddMemberAsync(_projectA, _t.Users["Viewer"], "Viewer");
        await AddMemberAsync(_projectA, _t.Users["Project Owner"], "Project Owner");
    }

    /// <summary>Nothing to clean up (throwaway tenant).</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Users: two pages of two, the total is every tenant user, the cap is 100, and a past-the-end page is empty.</summary>
    [Fact]
    public async Task Users_Paging_FirstSecondPage_Total_Cap_PastEnd()
    {
        using var admin = await _t.ClientAsync(_factory, "Admin");
        await AssertPagingAsync(admin, "/api/v1/admin/users", _t.Users.Count, _ => { });
    }

    /// <summary>Assets: pages over the caller's visible assets, and the total excludes a project the caller is not a member of.</summary>
    [Fact]
    public async Task Assets_Paging_TotalCountsOnlyVisibleRows_AdminSeesAll()
    {
        using var admin = await _t.ClientAsync(_factory, "Admin");
        using var author = await _t.ClientAsync(_factory, "Author");
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await PutAssetAsync(author, _projectA)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await PutAssetAsync(author, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutAssetAsync(admin, _projectB)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutAssetAsync(admin, _projectB)).StatusCode);

        await AssertPagingAsync(author, "/api/v1/assets", 4, _ => { });
        await AssertPagingAsync(admin, "/api/v1/assets", 6, _ => { });
    }

    /// <summary>Project members: pages over the members, and a caller outside the project gets the 404 before any count.</summary>
    [Fact]
    public async Task ProjectMembers_Paging_FirstSecondPage_Total_NonMemberIs404()
    {
        using var author = await _t.ClientAsync(_factory, "Author");
        await AssertPagingAsync(author, $"/api/v1/projects/{_projectA}/members", 3, _ => { });
        using var hidden = await author.GetAsync($"/api/v1/projects/{_projectB}/members?page=1&pageSize=2");
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        Assert.DoesNotContain("totalCount", await hidden.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    /// <summary>Agents: pages over the tenant's agents ordered by name.</summary>
    [Fact]
    public async Task Agents_Paging_FirstSecondPage_Total_Cap_PastEnd()
    {
        using var admin = await _t.ClientAsync(_factory, "Admin");
        for (var i = 0; i < 5; i++)
        {
            using var created = await admin.PostAsJsonAsync("/api/v1/agents", new { name = $"agent-{i}-{Guid.NewGuid():N}", description = "d" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        await AssertPagingAsync(admin, "/api/v1/agents", 5, _ => { });
    }

    /// <summary>Tools: pages over the tenant's tools ordered by name.</summary>
    [Fact]
    public async Task Tools_Paging_FirstSecondPage_Total_Cap_PastEnd()
    {
        using var admin = await _t.ClientAsync(_factory, "Admin");
        for (var i = 0; i < 5; i++)
        {
            using var created = await admin.PostAsJsonAsync("/api/v1/tools", new { name = $"tool-{i}-{Guid.NewGuid():N}", description = "d" });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        await AssertPagingAsync(admin, "/api/v1/tools", 5, _ => { });
    }

    /// <summary>With no page parameters the first page at the default size (25) comes back in the envelope.</summary>
    [Fact]
    public async Task NoPageParameters_ReturnsFirstPageAtDefaultSize()
    {
        using var admin = await _t.ClientAsync(_factory, "Admin");
        var body = JsonDocument.Parse(await admin.GetStringAsync("/api/v1/admin/users")).RootElement;
        Assert.Equal(1, body.GetProperty("page").GetInt32());
        Assert.Equal(25, body.GetProperty("pageSize").GetInt32());
        Assert.Equal(_t.Users.Count, body.GetProperty("totalCount").GetInt32());
    }

    /// <summary>The shared paging assertions for one route.</summary>
    /// <param name="client">The caller.</param>
    /// <param name="path">The list route without a query string.</param>
    /// <param name="expectedTotal">How many rows the caller should see in total.</param>
    /// <param name="unused">Reserved for extra per-route checks.</param>
    /// <remarks>
    /// Steps:
    /// 1. Read page 1 and page 2 at size 2: the right row counts, the right total, and no row on both pages.
    /// 2. Read at size 1000: the size is capped at 100 and every row is returned.
    /// 3. Read a page far past the end: no rows, the same total.
    /// </remarks>
    private static async Task AssertPagingAsync(HttpClient client, string path, int expectedTotal, Action<JsonElement> unused)
    {
        _ = unused;
        var first = await GetPageAsync(client, $"{path}?page=1&pageSize=2");
        var second = await GetPageAsync(client, $"{path}?page=2&pageSize=2");
        Assert.Equal(expectedTotal, first.GetProperty("totalCount").GetInt32());
        Assert.Equal(expectedTotal, second.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, first.GetProperty("page").GetInt32());
        Assert.Equal(2, second.GetProperty("page").GetInt32());
        Assert.Equal(2, first.GetProperty("pageSize").GetInt32());
        Assert.Equal(2, first.GetProperty("items").GetArrayLength());
        Assert.Equal(Math.Min(2, expectedTotal - 2), second.GetProperty("items").GetArrayLength());
        Assert.Empty(first.GetProperty("items").EnumerateArray().Select(i => i.GetRawText()).Intersect(second.GetProperty("items").EnumerateArray().Select(i => i.GetRawText())));

        var capped = await GetPageAsync(client, $"{path}?pageSize=1000");
        Assert.Equal(100, capped.GetProperty("pageSize").GetInt32());
        Assert.Equal(expectedTotal, capped.GetProperty("items").GetArrayLength());

        var past = await GetPageAsync(client, $"{path}?page=50&pageSize=2");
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

    /// <summary>PUTs a uniquely named text asset into a project (or none).</summary>
    /// <param name="client">The caller.</param>
    /// <param name="projectId">The project, or null for a tenant-wide asset.</param>
    private static Task<HttpResponseMessage> PutAssetAsync(HttpClient client, Guid? projectId) =>
        client.PutAsJsonAsync("/api/v1/assets", new { name = "a" + Guid.NewGuid().ToString("N"), projectId, assetTypeName = "Text", textValue = "v" });

    /// <summary>Executes a parameterized statement against the test database.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Its parameters.</param>
    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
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
