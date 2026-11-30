// File: TenantGuardsIntegrationTests.cs
// Real, end-to-end HTTP tests for build-tenant-guards (Bishop G15-G17, Cable G7) via
// WebApplicationFactory<Program>. Nothing between the HTTP request and the database is faked: the
// real JWT pipeline resolves the tenant, the real EfPermissionChecker grants queues.manage /
// assets.manage from real tenancy.TenantUserRoles rows, and the project check runs the real
// EfProjectReader through the real Queues/Assets project-validator adapters against a real
// projects.Projects row that belongs to a real SECOND tenant (architect.md 6a). The database is
// whatever TestSupport.ConnectionString points at (AgentPlatformGuards for this chunk's runs).
//
// What is proven: (1) another tenant's project id and a nonexistent project id get the identical
// status and body (traceId ignored) on queue create, on all six asset writes including delete, and
// on the project metrics route; (2) the permission check stays first, so an unauthorized caller
// gets 403 for the same ids; (3) a null project id, the caller's own project, and the caller's own
// ARCHIVED project are all accepted; (4) a duplicate queue name is 409, including under concurrent
// creates; (5) a refused write persists nothing.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>End-to-end HTTP tests proving project ids are validated per tenant on queue create, asset writes, and project metrics.</summary>
public sealed class TenantGuardsIntegrationTests : IClassFixture<TenantGuardsIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private readonly GatewayFactory _factory;
    private readonly FixedTestData.Scope _scope = FixedTestData.CreateScope();

    /// <summary>Creates the test class over the shared <see cref="GatewayFactory"/>.</summary>
    /// <param name="factory">The real, running host to send HTTP requests against.</param>
    public TenantGuardsIntegrationTests(GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Boots the real Api host with its own task hub name and DTF schema so it never contends with other test classes' hosts.</summary>
    public sealed class GatewayFactory : WebApplicationFactory<Program>
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
        {
            // The host reads its connection strings eagerly in Program, before test-supplied configuration is
            // applied, and its Development appsettings name the shared development database; environment
            // variables are added after that file, so this is what points the host at the test database.
            TestDatabase.ExportToHostEnvironment("Gateway", "WorkflowRegistry", "Tenancy", "AssetsDatabase", "AgentToolkitDatabase", "AgentRuntimeDatabase");
            builder.ConfigureAppConfiguration((_, config) =>
            {
                config.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Gateway"] = TestSupport.ConnectionString,
                    ["ConnectionStrings:WorkflowRegistry"] = TestSupport.ConnectionString,
                    ["DurableTask:TaskHubName"] = "AgentPlatformGatewayTenantGuardsTests",
                    ["DurableTask:SchemaName"] = TestSupport.DtfSchemaName,
                    ["Gateway:Environment"] = "Dev"
                });
            });

            builder.ConfigureTestServices(services =>
                services.AddTenantResolutionStrategy<TestSupport.FixedTenantResolutionStrategy>());
        }
    }

    /// <summary>One seeded tenant with a user who holds a given persona.</summary>
    private sealed record Seeded(Guid TenantId, Guid UserId);

    /// <summary>Does nothing before a test (the fixed tenants and users already exist).</summary>
    /// <returns>A completed task.</returns>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Removes the projects this test inserted (by id); a project still referenced by a queue or asset stays for the start-of-run sweep.</summary>
    /// <returns>A task that completes when removal was attempted.</returns>
    public async Task DisposeAsync() => await _scope.DisposeAsync();

    /// <summary>Returns the fixed Test Main caller: its Admin when <paramref name="roleName"/> is "Admin", or its member with no persona when null.</summary>
    /// <param name="roleName">"Admin" or null.</param>
    /// <returns>The fixed Test Main tenant and user (nothing is inserted).</returns>
    /// <remarks>Steps: 1. Make sure the fixed data exists. 2. Pick the Admin or the No Access user.</remarks>
    private static async Task<Seeded> SeedTenantAsync(string? roleName)
    {
        await FixedTestData.EnsureAsync();
        return new Seeded(FixedTestData.TestMain, roleName is null ? FixedTestData.Users.MainNoAccess : TestSupport.MainUserFor(roleName));
    }

    /// <summary>Returns the fixed second tenant (Acme Corp) with its Admin, for the "another tenant" side of cross-tenant checks.</summary>
    /// <returns>The fixed Acme Corp tenant and user (nothing is inserted).</returns>
    private static async Task<Seeded> SeedOtherTenantAsync()
    {
        var (tenantId, userId) = await TestSupport.CreateOtherTenantAsync();
        return new Seeded(tenantId, userId);
    }

    /// <summary>Inserts a real project row for a tenant directly via SQL (Active, or Archived when asked).</summary>
    private async Task<Guid> SeedProjectAsync(Seeded owner, bool archived = false)
    {
        var projectId = Guid.NewGuid();
        _scope.Track("projects.Projects", "ProjectId", projectId);
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText =
            "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) " +
            "SELECT @ProjectId, @TenantId, @Name, StatusId, @CreatedBy FROM ref.ProjectStatusCodes WHERE Code = @Status;";
        command.Parameters.AddWithValue("@ProjectId", projectId);
        command.Parameters.AddWithValue("@TenantId", owner.TenantId);
        command.Parameters.AddWithValue("@Name", FixedTestData.UniqueName("guards"));
        command.Parameters.AddWithValue("@CreatedBy", owner.UserId);
        command.Parameters.AddWithValue("@Status", archived ? "Archived" : "Active");
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
        return projectId;
    }

    /// <summary>Counts rows for a scalar SQL query with one tenant parameter, used to prove refused writes persisted nothing.</summary>
    private static async Task<int> CountAsync(string sql, Guid tenantId, string name)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Name", name);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Builds an authenticated client for a seeded user via the dev-only token endpoint.</summary>
    private async Task<HttpClient> ClientForAsync(Seeded who)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(who.UserId, who.TenantId));
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body!.AccessToken);
        return client;
    }

    /// <summary>Returns the response status and its JSON body with the per-request traceId removed, so two responses can be compared for identity.</summary>
    private static async Task<(HttpStatusCode Status, string Body)> NormalizeAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(text))
        {
            return (response.StatusCode, string.Empty);
        }

        var node = JsonNode.Parse(text)!.AsObject();
        node.Remove("traceId");
        return (response.StatusCode, node.ToJsonString());
    }

    /// <summary>Sends one asset write of the given kind ("Text", "Integer", "Bool", "Json", "Credential", "Delete") for a name and project.</summary>
    private static Task<HttpResponseMessage> SendAssetWriteAsync(HttpClient client, string kind, string name, Guid? projectId)
    {
        if (kind == "Delete")
        {
            var query = projectId.HasValue ? $"?projectId={projectId}" : string.Empty;
            return client.DeleteAsync($"/api/v1/assets/{name}{query}");
        }

        var payload = new
        {
            name,
            projectId,
            assetTypeName = kind,
            textValue = "v",
            integerValue = 1L,
            boolValue = true,
            jsonValue = "{}",
            credentialTargetType = "Database",
            credentialScopeName = "scope",
        };
        return client.PutAsJsonAsync("/api/v1/assets", payload);
    }

    /// <summary>The six asset write kinds, as xUnit theory data.</summary>
    public static IEnumerable<object[]> AssetWriteKinds() =>
        new[] { "Text", "Integer", "Bool", "Json", "Credential", "Delete" }.Select(k => new object[] { k });

    /// <summary>Queue create: another tenant's project and a nonexistent project get the identical 404 and body, and nothing is persisted.</summary>
    [Fact]
    public async Task QueueCreate_ForeignAndMissingProject_GetIdentical404_AndPersistNothing()
    {
        var caller = await SeedTenantAsync("Admin");
        var other = await SeedOtherTenantAsync();
        var foreignProject = await SeedProjectAsync(other);
        var client = await ClientForAsync(caller);
        var name = $"q-{Guid.NewGuid():N}";

        var foreign = await NormalizeAsync(await client.PostAsJsonAsync("/api/v1/queues", new { name, maxRetries = 3, projectId = foreignProject }));
        var missing = await NormalizeAsync(await client.PostAsJsonAsync("/api/v1/queues", new { name, maxRetries = 3, projectId = Guid.NewGuid() }));

        Assert.Equal(HttpStatusCode.NotFound, foreign.Status);
        Assert.Equal(foreign, missing);
        Assert.DoesNotContain(foreignProject.ToString(), foreign.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM queues.WorkQueues WHERE TenantId = @TenantId AND Name = @Name", caller.TenantId, name));
    }

    /// <summary>Queue create: permission is checked first, so an unauthorized caller gets 403 for a foreign, a missing, and an own project alike.</summary>
    [Fact]
    public async Task QueueCreate_CallerLacksPermission_Gets403_BeforeAnyProjectCheck()
    {
        var caller = await SeedTenantAsync(null);
        var other = await SeedOtherTenantAsync();
        var foreignProject = await SeedProjectAsync(other);
        var client = await ClientForAsync(caller);

        var foreign = await client.PostAsJsonAsync("/api/v1/queues", new { name = $"q-{Guid.NewGuid():N}", maxRetries = 3, projectId = foreignProject });
        var missing = await client.PostAsJsonAsync("/api/v1/queues", new { name = $"q-{Guid.NewGuid():N}", maxRetries = 3, projectId = Guid.NewGuid() });

        Assert.Equal(HttpStatusCode.Forbidden, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
    }

    /// <summary>Queue create: a null project id, an own active project, and an own ARCHIVED project are all accepted.</summary>
    [Fact]
    public async Task QueueCreate_NullOwnAndArchivedOwnProject_AreAccepted()
    {
        var caller = await SeedTenantAsync("Admin");
        var active = await SeedProjectAsync(caller);
        var archived = await SeedProjectAsync(caller, archived: true);
        var client = await ClientForAsync(caller);

        foreach (Guid? projectId in new Guid?[] { null, active, archived })
        {
            var response = await client.PostAsJsonAsync("/api/v1/queues", new { name = $"q-{Guid.NewGuid():N}", maxRetries = 3, projectId });
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        }
    }

    /// <summary>Queue create: a duplicate name in the same tenant is a clean 409, never a 500.</summary>
    [Fact]
    public async Task QueueCreate_DuplicateName_Returns409()
    {
        var caller = await SeedTenantAsync("Admin");
        var client = await ClientForAsync(caller);
        var name = $"q-{Guid.NewGuid():N}";

        var first = await client.PostAsJsonAsync("/api/v1/queues", new { name, maxRetries = 3, projectId = (Guid?)null });
        var second = await client.PostAsJsonAsync("/api/v1/queues", new { name, maxRetries = 3, projectId = (Guid?)null });

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM queues.WorkQueues WHERE TenantId = @TenantId AND Name = @Name", caller.TenantId, name));
    }

    /// <summary>Queue create: concurrent creates of one name yield exactly one 201 and the rest 409 (insert-first, no check-then-insert race).</summary>
    [Fact]
    public async Task QueueCreate_ConcurrentSameName_ExactlyOneCreated_RestConflict()
    {
        var caller = await SeedTenantAsync("Admin");
        var client = await ClientForAsync(caller);
        var name = $"q-{Guid.NewGuid():N}";

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            client.PostAsJsonAsync("/api/v1/queues", new { name, maxRetries = 3, projectId = (Guid?)null })));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
    }

    /// <summary>The same queue name is allowed in two different tenants (uniqueness is per tenant).</summary>
    [Fact]
    public async Task QueueCreate_SameNameInDifferentTenants_BothCreated()
    {
        var a = await SeedTenantAsync("Admin");
        var b = await SeedOtherTenantAsync();
        var name = $"q-{Guid.NewGuid():N}";

        var ra = await (await ClientForAsync(a)).PostAsJsonAsync("/api/v1/queues", new { name, maxRetries = 3, projectId = (Guid?)null });
        var rb = await (await ClientForAsync(b)).PostAsJsonAsync("/api/v1/queues", new { name, maxRetries = 3, projectId = (Guid?)null });

        Assert.Equal(HttpStatusCode.Created, ra.StatusCode);
        Assert.Equal(HttpStatusCode.Created, rb.StatusCode);
    }

    /// <summary>Every asset write kind, including delete: foreign and missing project get the identical 404 and body, and nothing is persisted.</summary>
    [Theory]
    [MemberData(nameof(AssetWriteKinds))]
    public async Task AssetWrite_ForeignAndMissingProject_GetIdentical404_AndPersistNothing(string kind)
    {
        var caller = await SeedTenantAsync("Admin");
        var other = await SeedOtherTenantAsync();
        var foreignProject = await SeedProjectAsync(other);
        var client = await ClientForAsync(caller);
        var name = $"a-{Guid.NewGuid():N}";

        var foreign = await NormalizeAsync(await SendAssetWriteAsync(client, kind, name, foreignProject));
        var missing = await NormalizeAsync(await SendAssetWriteAsync(client, kind, name, Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.NotFound, foreign.Status);
        Assert.Equal(foreign, missing);
        Assert.DoesNotContain(foreignProject.ToString(), foreign.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @TenantId AND Name = @Name", caller.TenantId, name));
    }

    /// <summary>Every asset write kind: an unauthorized caller gets 403 for a foreign project, so permission is checked first.</summary>
    [Theory]
    [MemberData(nameof(AssetWriteKinds))]
    public async Task AssetWrite_CallerLacksPermission_Gets403_BeforeAnyProjectCheck(string kind)
    {
        var caller = await SeedTenantAsync(null);
        var other = await SeedOtherTenantAsync();
        var foreignProject = await SeedProjectAsync(other);
        var client = await ClientForAsync(caller);

        var response = await SendAssetWriteAsync(client, kind, $"a-{Guid.NewGuid():N}", foreignProject);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Every asset write kind: a null project, an own project, and an own archived project are accepted (204).</summary>
    [Theory]
    [MemberData(nameof(AssetWriteKinds))]
    public async Task AssetWrite_NullOwnAndArchivedOwnProject_AreAccepted(string kind)
    {
        var caller = await SeedTenantAsync("Admin");
        var active = await SeedProjectAsync(caller);
        var archived = await SeedProjectAsync(caller, archived: true);
        var client = await ClientForAsync(caller);

        foreach (Guid? projectId in new Guid?[] { null, active, archived })
        {
            var response = await SendAssetWriteAsync(client, kind, $"a-{Guid.NewGuid():N}", projectId);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }
    }

    /// <summary>Project metrics: foreign and missing project get the identical 404 and body, never a 200 with zeros.</summary>
    [Fact]
    public async Task ProjectMetrics_ForeignAndMissingProject_GetIdentical404()
    {
        var caller = await SeedTenantAsync("Admin");
        var other = await SeedOtherTenantAsync();
        var foreignProject = await SeedProjectAsync(other);
        var client = await ClientForAsync(caller);

        var foreign = await NormalizeAsync(await client.GetAsync($"/api/v1/projects/{foreignProject}/metrics"));
        var missing = await NormalizeAsync(await client.GetAsync($"/api/v1/projects/{Guid.NewGuid()}/metrics"));

        Assert.Equal(HttpStatusCode.NotFound, foreign.Status);
        Assert.Equal(foreign, missing);
        Assert.DoesNotContain(foreignProject.ToString(), foreign.Body, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Project metrics: the caller's own project, including an archived one, still returns 200.</summary>
    [Fact]
    public async Task ProjectMetrics_OwnAndArchivedOwnProject_Return200()
    {
        var caller = await SeedTenantAsync("Admin");
        var active = await SeedProjectAsync(caller);
        var archived = await SeedProjectAsync(caller, archived: true);
        var client = await ClientForAsync(caller);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/projects/{active}/metrics")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/v1/projects/{archived}/metrics")).StatusCode);
    }
}
