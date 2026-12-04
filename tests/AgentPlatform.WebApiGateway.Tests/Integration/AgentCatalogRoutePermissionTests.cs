// File: AgentCatalogRoutePermissionTests.cs
// Persona matrix for every Agent Catalog route (spec section 21), against the real Gateway host, real
// JWT validation, the real PermissionAuthorizationHandler and the real personas in SQL Server (the
// seeded agents.view / agents.manage / agents.publish / tools.manage grants of migration 0033 and the
// tools.publish grant of migration 0034).
// Rules under test: reads need agents.view (every persona, but not a member holding no persona);
// create, save-draft and archive of an agent need agents.manage (Admin, Project Owner, Author); publish
// needs agents.publish (Admin, Project Owner, Approver); tool create and draft need tools.manage
// (Admin, Project Owner, Author); tool publish needs tools.publish (Admin, Project Owner, Approver).
// Amended 2026-11-14 (build-connector-operations-catalog): GET /api/v1/connectors, GET /api/v1/connectors/{type}/operations and GET /api/v1/node-types need agents.view.
// Amended 2026-11-12 (build-agent-tool-calling): GET and PUT /api/v1/agents/settings (the tenant tool-call maximum) need agents.manage AND
// a tenant administrator, so only Admin is admitted; POST /api/v1/tools/{id}/archive and /unarchive need tools.archive (Admin only; build-library-console, migration 0042); GET {id}/usage on tools and agents need agents.view.
// A publish without If-Match reaches the controller and is answered 428. For every route: no token is 401, a refused persona is
// 403, an admitted persona is neither. Refused writes are proven to persist nothing.
// GatewayRouteEnumerationTests reads Routes() to prove every policy route has a matrix entry.

using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Persona-based permission matrix for the Agent Catalog routes - see this file's own header.</summary>
public sealed class AgentCatalogRoutePermissionTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private static readonly string[] Everyone = { "Admin", "Project Owner", "Author", "Approver", "Viewer" };
    private static readonly string[] Managers = { "Admin", "Project Owner", "Author" };
    private static readonly string[] NotManagers = { "Approver", "Viewer", PersonaTenant.None };
    private static readonly string[] Publishers = { "Admin", "Project Owner", "Approver" };
    private static readonly string[] NotPublishers = { "Author", "Viewer", PersonaTenant.None };
    private static readonly string[] Archivers = { "Admin" };
    private static readonly string[] NotArchivers = { "Project Owner", "Author", "Approver", "Viewer", PersonaTenant.None };
    private static readonly string[] NoneOnly = { PersonaTenant.None };
    private static readonly string[] AdminOnly = { "Admin" };
    // Project Owner and Author hold agents.manage but are not tenant administrators, so the tenant-wide settings route refuses them too.
    private static readonly string[] NotAdmin = { "Project Owner", "Author", "Approver", "Viewer", PersonaTenant.None };

    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _tenant = null!;
    private Guid _agentId;
    private Guid _toolId;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public AgentCatalogRoutePermissionTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = factory;
    }

    /// <summary>Seeds the tenant with an agent and a tool owned by its Admin.</summary>
    public async Task InitializeAsync()
    {
        _tenant = await PersonaTenant.CreateAsync();
        using var admin = await _tenant.ClientAsync(_factory, "Admin");
        var agent = await admin.PostAsJsonAsync("/api/v1/agents", new { name = "seed agent" });
        agent.EnsureSuccessStatusCode();
        _agentId = (await agent.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("agentId").GetGuid();
        var tool = await admin.PostAsJsonAsync("/api/v1/tools", new { name = "seed_" + Guid.NewGuid().ToString("N")[..10], description = "seed tool" });
        tool.EnsureSuccessStatusCode();
        _toolId = (await tool.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("toolId").GetGuid();
    }

    /// <summary>Nothing to clean up: every row belongs to a throwaway tenant.</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Every Agent Catalog route: method, path (with {AGENT}, {TOOL}, {RANDOM} tokens), personas admitted, personas refused.</summary>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "GET", "/api/v1/agents", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/agents/{AGENT}", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/agents/versions/{RANDOM}", Everyone, NoneOnly };
        // build-agents-as-tools 17.1b-2: the kinds reference data and the delegate reads are agents.view reads.
        yield return new object[] { "GET", "/api/v1/agents/kinds", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/agents/callable", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/agents/versions/{RANDOM}/delegates", Everyone, NoneOnly };
        // The pin writes need agents.manage (an unknown version answers 404, past authorization); the depth setting needs agents.manage AND a tenant administrator.
        yield return new object[] { "PUT", "/api/v1/agents/versions/{RANDOM}/delegates/{RANDOM}", Managers, NotManagers };
        yield return new object[] { "DELETE", "/api/v1/agents/versions/{RANDOM}/delegates/{RANDOM}", Managers, NotManagers };
        yield return new object[] { "PUT", "/api/v1/agents/settings/delegation", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/agents", Managers, NotManagers };
        yield return new object[] { "PUT", "/api/v1/agents/{AGENT}/draft", Managers, NotManagers };
        yield return new object[] { "POST", "/api/v1/agents/versions/{RANDOM}/publish", Publishers, NotPublishers };
        yield return new object[] { "POST", "/api/v1/agents/{AGENT}/archive", Managers, NotManagers };
        yield return new object[] { "PATCH", "/api/v1/agents/{AGENT}", Managers, NotManagers };
        yield return new object[] { "GET", "/api/v1/agents/settings", AdminOnly, NotAdmin };
        yield return new object[] { "PUT", "/api/v1/agents/settings", AdminOnly, NotAdmin };
        // build-simple-approvals: the flag "Require a second person" is an agents.view read for everyone who can see the catalog; changing it needs agents.manage AND a tenant administrator.
        yield return new object[] { "GET", "/api/v1/tenant/approval-settings", Everyone, NoneOnly };
        yield return new object[] { "PUT", "/api/v1/tenant/approval-settings", AdminOnly, NotAdmin };
        // build-capabilities-17a: the capability list is an agents.view read (it was missing from this matrix).
        yield return new object[] { "GET", "/api/v1/capability-types", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/tools", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/tools/{TOOL}", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/tools/versions/{RANDOM}", Everyone, NoneOnly };
        yield return new object[] { "POST", "/api/v1/tools", Managers, NotManagers };
        yield return new object[] { "PUT", "/api/v1/tools/{TOOL}/draft", Managers, NotManagers };
        yield return new object[] { "POST", "/api/v1/tools/versions/{RANDOM}/publish", Publishers, NotPublishers };
        yield return new object[] { "POST", "/api/v1/tools/{TOOL}/archive", Archivers, NotArchivers };
        yield return new object[] { "POST", "/api/v1/tools/{TOOL}/unarchive", Archivers, NotArchivers };
        yield return new object[] { "GET", "/api/v1/tools/{TOOL}/usage", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/agents/{AGENT}/usage", Everyone, NoneOnly };
        // build-connector-operations-catalog: the operations catalog and the node type reference are agents.view reads.
        yield return new object[] { "GET", "/api/v1/connectors", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/connectors/{CONNECTOR}/operations", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/node-types", Everyone, NoneOnly };
        // build-starter-agents: the shipped templates are agents.view reads; using one creates an agent, so it needs agents.manage (an unknown id answers 404, past authorization).
        yield return new object[] { "GET", "/api/v1/agent-templates", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/agent-templates/{RANDOM}", Everyone, NoneOnly };
        yield return new object[] { "POST", "/api/v1/agent-templates/{RANDOM}/use", Managers, NotManagers };
    }

    /// <summary>Sends one request with a body suited to the route and returns the status.</summary>
    private async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string path)
    {
        var url = path.Replace("{AGENT}", _agentId.ToString()).Replace("{TOOL}", _toolId.ToString()).Replace("{CONNECTOR}", "HttpApi");
        while (url.Contains("{RANDOM}", StringComparison.Ordinal))
        {
            var index = url.IndexOf("{RANDOM}", StringComparison.Ordinal);
            url = url.Remove(index, "{RANDOM}".Length).Insert(index, Guid.NewGuid().ToString());
        }

        using var request = new HttpRequestMessage(new HttpMethod(method), url);
        if (method is "POST" or "PUT" or "PATCH")
        {
            request.Content = JsonContent.Create(BodyFor(method, path));
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>A minimal valid JSON body for a write route, so the request reaches authorization instead of failing binding.</summary>
    /// <param name="method">POST or PUT.</param>
    /// <param name="path">The route path; an agents draft path gets an agent body, any other draft path a tool body.</param>
    private static object BodyFor(string method, string path)
    {
        if (path.EndsWith("/agents/settings/delegation", StringComparison.Ordinal))
        {
            return new { maxDelegationDepth = 3 };
        }

        if (path.EndsWith("/agents/settings", StringComparison.Ordinal))
        {
            return new { maxToolCallsPerResponse = 8, maxToolCallsPerNode = 32 };
        }

        if (path.EndsWith("/tenant/approval-settings", StringComparison.Ordinal))
        {
            return new { requireSecondPerson = true };
        }

        if (path.EndsWith("/draft", StringComparison.Ordinal) && path.Contains("/agents/", StringComparison.Ordinal))
        {
            return new { systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = Array.Empty<Guid>() };
        }

        if (path.EndsWith("/draft", StringComparison.Ordinal))
        {
            return new { connectorType = "HttpApi", operationConfigJson = "{}", inputSchemaJson = "{}", sideEffect = "ReadOnly" };
        }

        if (path.EndsWith("/api/v1/tools", StringComparison.Ordinal))
        {
            return new { name = "matrix_" + Guid.NewGuid().ToString("N")[..10], description = "matrix tool" };
        }

        return method == "POST" && path.EndsWith("/api/v1/agents", StringComparison.Ordinal)
            ? new { name = "matrix agent" }
            : new { };
    }

    /// <summary>No token: 401 on every catalog route.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task NoToken_Is401(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        _ = refused;
        using var client = await _tenant.ClientAsync(_factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, method, path));
    }

    /// <summary>A persona without the route's permission is 403.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task RefusedPersonas_Are403(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        foreach (var persona in refused)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, method, path));
        }
    }

    /// <summary>A persona holding the permission gets past authorization (neither 401 nor 403).</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AdmittedPersonas_ReachTheController(string method, string path, string[] admitted, string[] refused)
    {
        _ = refused;
        foreach (var persona in admitted)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            var status = await SendAsync(client, method, path);
            Assert.NotEqual(HttpStatusCode.Unauthorized, status);
            Assert.NotEqual(HttpStatusCode.Forbidden, status);
        }
    }

    /// <summary>GET /api/v1/agents/kinds returns the reference kinds with their short labels, in display order, and nothing tenant-specific.</summary>
    [Fact]
    public async Task Kinds_ReturnsTheReferenceRowsWithShortLabels()
    {
        using var client = await _tenant.ClientAsync(_factory, "Viewer");
        var response = await client.GetAsync("/api/v1/agents/kinds");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var kinds = (await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("kinds").EnumerateArray().ToList();
        Assert.True(kinds.Count >= 3);
        Assert.Equal("AI", kinds.Single(k => k.GetProperty("code").GetString() == "Reasoning").GetProperty("shortLabel").GetString());
        Assert.All(kinds, k =>
        {
            Assert.True(k.TryGetProperty("label", out _) && k.TryGetProperty("isAvailable", out _) && k.TryGetProperty("sortOrder", out _));
            Assert.False(string.IsNullOrWhiteSpace(k.GetProperty("shortLabel").GetString()));
        });
    }

    /// <summary>Refused personas create no agent, no tool and no version.</summary>
    [Fact]
    public async Task RefusedWrites_PersistNothing()
    {
        var agents = await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Agents WHERE TenantId = @T", ("@T", _tenant.TenantId));
        var tools = await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE TenantId = @T", ("@T", _tenant.TenantId));
        var agentVersions = await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentId = @A", ("@A", _agentId));
        var toolVersions = await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @A", ("@A", _toolId));

        foreach (var persona in new[] { "Viewer", "Approver", PersonaTenant.None })
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, "POST", "/api/v1/agents"));
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, "PUT", "/api/v1/agents/{AGENT}/draft"));
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, "POST", "/api/v1/tools"));
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, "PUT", "/api/v1/tools/{TOOL}/draft"));
        }

        Assert.Equal(agents, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Agents WHERE TenantId = @T", ("@T", _tenant.TenantId)));
        Assert.Equal(tools, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE TenantId = @T", ("@T", _tenant.TenantId)));
        Assert.Equal(agentVersions, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentId = @A", ("@A", _agentId)));
        Assert.Equal(toolVersions, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @A", ("@A", _toolId)));
    }

    /// <summary>The seeded grants match the section 21 decision (as hardened by tools.publish) exactly, per persona.</summary>
    [Fact]
    public async Task SeededGrants_MatchSection21()
    {
        var expected = new Dictionary<string, string[]>
        {
            ["agents.view"] = new[] { "Admin", "Approver", "Author", "Project Owner", "Viewer" },
            ["agents.manage"] = new[] { "Admin", "Author", "Project Owner" },
            ["agents.publish"] = new[] { "Admin", "Approver", "Project Owner" },
            ["tools.manage"] = new[] { "Admin", "Author", "Project Owner" },
            ["tools.publish"] = new[] { "Admin", "Approver", "Project Owner" },
            ["tools.archive"] = new[] { "Admin" },
        };
        foreach (var (code, roles) in expected)
        {
            using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestSupport.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"SELECT r.Name FROM tenancy.RolePermissions rp
                                    JOIN tenancy.Roles r ON r.RoleId = rp.RoleId JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId
                                    WHERE p.Code = @C ORDER BY r.Name";
            command.Parameters.AddWithValue("@C", code);
            var actual = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                actual.Add(reader.GetString(0));
            }

            Assert.Equal(roles.OrderBy(n => n, StringComparer.Ordinal), actual.OrderBy(n => n, StringComparer.Ordinal));
        }
    }
}
