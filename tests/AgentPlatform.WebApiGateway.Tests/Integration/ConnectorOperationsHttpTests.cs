// File: ConnectorOperationsHttpTests.cs
// End-to-end HTTP tests (the real Platform API host, real JWT validation, real personas and the real migrated database)
// for the connector operations catalog and the node type reference (build-connector-operations-catalog):
//   GET /api/v1/connectors                       counts, platform features
//   GET /api/v1/connectors/{type}/operations     filters (category, status, search), full operation shape, 404, 400
//   GET /api/v1/node-types                       the server descriptor list
//   PUT /api/v1/tools/{id}/draft                 connectorOperationKey: accepted, unknown, and Planned (code OPERATION_NOT_AVAILABLE)
// Who may call which route is proven for every persona by AgentCatalogRoutePermissionTests (the routes are in its matrix).

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>HTTP tests for the connector operations catalog and node type endpoints; see the file header.</summary>
public sealed class ConnectorOperationsHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Platform API host.</param>
    public ConnectorOperationsHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Arranges the runtime-registered HttpApi 'request' operation (no migration seeds it; the Runner registers it at start).</summary>
    private static Task ArrangeHttpApiAsync() => ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(TestSupport.ConnectionString);

    /// <summary>Arranges the HttpApi operation, then returns a Viewer client.</summary>
    private async Task<HttpClient> ViewerAsync()
    {
        await ArrangeHttpApiAsync();
        return await (await PersonaTenant.CreateAsync()).ClientAsync(_factory, "Viewer");
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>());

    private static async Task<JsonElement> OperationsAsync(HttpClient client, string connector, string query = "")
    {
        var response = await client.GetAsync($"/api/v1/connectors/{connector}/operations{query}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("operations");
    }

    /// <summary>The list shows every seeded connector with total, available and planned counts and its platform features.</summary>
    [Fact]
    public async Task ListConnectors_ReturnsCountsAndPlatformFeatures()
    {
        using var client = await ViewerAsync();

        var response = await client.GetAsync("/api/v1/connectors");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = (await JsonAsync(response)).EnumerateArray().ToList();
        JsonElement Find(string type) => list.Single(c => c.GetProperty("connectorType").GetString() == type);
        var http = Find("HttpApi");
        Assert.Equal(1, http.GetProperty("totalOperations").GetInt32()); // request only: the internal 'definition' entry is not counted
        Assert.Equal(1, http.GetProperty("availableOperations").GetInt32());
        Assert.Equal(0, http.GetProperty("plannedOperations").GetInt32());
        var browser = Find("BrowserAutomation");
        Assert.Equal(34, browser.GetProperty("totalOperations").GetInt32());
        Assert.Contains(browser.GetProperty("availableOperations").GetInt32(), new[] { 0, 24 }); // 24 once a Runner with the Browser engine registered
        Assert.Equal(34 - browser.GetProperty("availableOperations").GetInt32(), browser.GetProperty("plannedOperations").GetInt32());
        Assert.Contains(browser.GetProperty("platformFeatures").EnumerateArray().Select(f => f.GetString()), f => f == "Screenshot");
        Assert.Equal(2, Find("Slack").GetProperty("totalOperations").GetInt32());
        Assert.Equal(("HttpApi", "Builtin"), (http.GetProperty("engineType").GetString(), http.GetProperty("source").GetString()));
        Assert.Equal(("Browser", "Builtin"), (browser.GetProperty("engineType").GetString(), browser.GetProperty("source").GetString())); // runtime-owned since migration 0053 (build-browser-engine)
        Assert.Equal(("Slack", "Migration"), (Find("Slack").GetProperty("engineType").GetString(), Find("Slack").GetProperty("source").GetString()));
        Assert.All(list, c => Assert.Equal(c.GetProperty("totalOperations").GetInt32(), c.GetProperty("availableOperations").GetInt32() + c.GetProperty("plannedOperations").GetInt32()));
    }

    /// <summary>An operation carries everything the tool editor and the schema viewer need, and its schemas are valid JSON.</summary>
    [Fact]
    public async Task Operation_CarriesTheFullShape_AndSchemasAreJson()
    {
        using var client = await ViewerAsync();

        var operations = (await OperationsAsync(client, "BrowserAutomation", "?search=type_into")).EnumerateArray().ToList();

        var typeInto = Assert.Single(operations, o => o.GetProperty("operationKey").GetString() == "type_into");
        Assert.Equal("BrowserAutomation", typeInto.GetProperty("connectorType").GetString());
        Assert.Contains(typeInto.GetProperty("status").GetString(), new[] { "Planned", "Available" }); // Available once a Runner with the Browser engine has registered the connector in this database
        Assert.Equal("Write", typeInto.GetProperty("sideEffect").GetString());
        Assert.Equal("Normal", typeInto.GetProperty("risk").GetString());
        Assert.False(string.IsNullOrWhiteSpace(typeInto.GetProperty("displayName").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(typeInto.GetProperty("description").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(typeInto.GetProperty("minConnectorVersion").GetString()));
        Assert.Equal(JsonValueKind.Object, JsonDocument.Parse(typeInto.GetProperty("inputSchemaJson").GetString()!).RootElement.ValueKind);
        Assert.Equal(JsonValueKind.Object, JsonDocument.Parse(typeInto.GetProperty("outputSchemaJson").GetString()!).RootElement.ValueKind);
        Assert.True(typeInto.TryGetProperty("credentialScopeHint", out _));
    }

    /// <summary>The connector detail (the operations response) also reports the engine type and source, read-only.</summary>
    [Fact]
    public async Task ConnectorDetail_ReportsEngineTypeAndSource()
    {
        using var client = await ViewerAsync();

        var http = await JsonAsync(await client.GetAsync("/api/v1/connectors/HttpApi/operations"));
        var browser = await JsonAsync(await client.GetAsync("/api/v1/connectors/BrowserAutomation/operations"));

        Assert.Equal(("HttpApi", "Builtin"), (http.GetProperty("engineType").GetString(), http.GetProperty("source").GetString()));
        Assert.Equal(("Browser", "Builtin"), (browser.GetProperty("engineType").GetString(), browser.GetProperty("source").GetString())); // runtime-owned since migration 0053 (build-browser-engine)
    }

    /// <summary>The HttpApi request operation is Available and its input schema carries the pinned-configuration keyword the editor uses.</summary>
    [Fact]
    public async Task HttpApiRequest_IsAvailable_AndCarriesTheOperationConfigSchema()
    {
        using var client = await ViewerAsync();

        var operations = (await OperationsAsync(client, "HttpApi")).EnumerateArray().ToList();

        Assert.Equal(new[] { "request" }, operations.Select(o => o.GetProperty("operationKey").GetString()).ToArray()); // never the internal 'definition' entry
        Assert.All(operations, o => Assert.False(o.GetProperty("isInternal").GetBoolean())); // the Console contract (pickableOperation.ts)
        var request = operations[0];
        Assert.Equal("request", request.GetProperty("operationKey").GetString());
        Assert.Equal("Available", request.GetProperty("status").GetString());
        using var schema = JsonDocument.Parse(request.GetProperty("inputSchemaJson").GetString()!);
        Assert.True(schema.RootElement.TryGetProperty("x-operationConfigSchema", out _));
    }

    /// <summary>Category, status and search filters narrow the list, combine with AND, and match in any letter case.</summary>
    [Fact]
    public async Task Filters_NarrowTheList_AndCombine()
    {
        using var client = await ViewerAsync();

        Assert.Equal(3, (await OperationsAsync(client, "BrowserAutomation", "?category=High%20risk")).GetArrayLength());
        Assert.Equal(3, (await OperationsAsync(client, "BrowserAutomation", "?category=high%20RISK")).GetArrayLength());
        var planned = (await OperationsAsync(client, "BrowserAutomation", "?status=Planned")).GetArrayLength(); Assert.Contains(planned, new[] { 34, 10 });
        Assert.Equal(planned, (await OperationsAsync(client, "BrowserAutomation", "?status=planned")).GetArrayLength());
        Assert.Equal(34 - planned, (await OperationsAsync(client, "BrowserAutomation", "?status=Available")).GetArrayLength());
        Assert.Equal(1, (await OperationsAsync(client, "HttpApi", "?status=Available")).GetArrayLength());
        Assert.DoesNotContain((await OperationsAsync(client, "HttpApi", "?search=definition")).EnumerateArray(), o => o.GetProperty("operationKey").GetString() == "definition"); // an internal entry is not found by search either
        Assert.Equal(0, (await OperationsAsync(client, "HttpApi", "?status=Planned")).GetArrayLength());

        var click = (await OperationsAsync(client, "BrowserAutomation", "?search=CLICK")).EnumerateArray().Select(o => o.GetProperty("operationKey").GetString()).ToList();
        Assert.Contains("click", click);
        Assert.True(click.Count < 34);

        var both = (await OperationsAsync(client, "BrowserAutomation", "?category=High%20risk&search=javascript")).EnumerateArray().Select(o => o.GetProperty("operationKey").GetString()).ToList();
        Assert.Equal(new[] { "inject_javascript" }, both);
        Assert.Equal(0, (await OperationsAsync(client, "BrowserAutomation", "?category=High%20risk&search=click")).GetArrayLength());
    }

    /// <summary>The search text is matched literally: a LIKE wildcard or bracket matches nothing instead of everything, and nothing breaks.</summary>
    [Theory]
    [InlineData("%25")]
    [InlineData("c_ick")]
    [InlineData("%5Bc-d%5D")]
    [InlineData("'%3B%20DROP%20TABLE%20connectors.ConnectorOperations%3B--")]
    public async Task Search_TreatsWildcardsAsLiterals(string encoded)
    {
        using var client = await ViewerAsync();

        Assert.Equal(0, (await OperationsAsync(client, "BrowserAutomation", "?search=" + encoded)).GetArrayLength());
        Assert.Equal(34, (await OperationsAsync(client, "BrowserAutomation")).GetArrayLength());
    }

    /// <summary>An unknown connector is 404 (with the standard body), an invalid status is 400 and an over-long search is 400.</summary>
    [Fact]
    public async Task UnknownConnector_Is404_AndBadFilters_Are400()
    {
        using var client = await ViewerAsync();

        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/connectors/NoSuchConnector/operations")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/connectors/httpapi%27%20OR%201%3D1/operations")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/connectors/HttpApi/operations?status=Maybe")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/connectors/HttpApi/operations?search=" + new string('x', 101))).StatusCode);
    }

    /// <summary>The node type list has one descriptor per node type, with the documented members.</summary>
    [Fact]
    public async Task NodeTypes_ReturnsOneDescriptorPerType_WithTheDocumentedMembers()
    {
        using var client = await ViewerAsync();

        var response = await client.GetAsync("/api/v1/node-types");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var list = (await JsonAsync(response)).EnumerateArray().ToList();
        Assert.Equal(21, list.Count); // 15 before file.read_table (build-tabular-file-reading T2), 16 before the two queue dispatch node types, 18 before email.send, 19 before transform.calculate, 20 before agent.router
        Assert.Equal(list.Count, list.Select(d => d.GetProperty("key").GetString()).Distinct().Count());
        Assert.Contains(list, d => d.GetProperty("key").GetString() == "toolkit.http");
        Assert.Contains(list, d => d.GetProperty("key").GetString() == "tool.run");
        foreach (var d in list)
        {
            foreach (var member in new[] { "key", "displayName", "category", "group", "description", "executionModel", "properties", "outputs", "behaviour", "limits", "example" })
            {
                Assert.True(d.TryGetProperty(member, out _), $"{d.GetProperty("key").GetString()} lacks {member}");
            }

            Assert.All(d.GetProperty("properties").EnumerateArray(), p =>
            {
                foreach (var member in new[] { "name", "type", "required", "bindable", "role", "description" })
                {
                    Assert.True(p.TryGetProperty(member, out _));
                }
            });
        }

        var http = list.Single(d => d.GetProperty("key").GetString() == "toolkit.http");
        var url = http.GetProperty("properties").EnumerateArray().Single(p => p.GetProperty("name").GetString() == "Url");
        Assert.True(url.GetProperty("required").GetBoolean());
        Assert.True(url.GetProperty("bindable").GetBoolean());
    }

    /// <summary>A tool draft naming an Available operation is saved, and the version read back shows the key and its Available status.</summary>
    [Fact]
    public async Task ToolDraft_WithAnAvailableOperation_IsSaved_AndReadBackWithStatus()
    {
        await ArrangeHttpApiAsync();
        using var admin = await (await PersonaTenant.CreateAsync()).ClientAsync(_factory, "Admin");
        var toolId = await CreateToolAsync(admin);

        var draft = await admin.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", DraftBody("HttpApi", "request"));

        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        var versionId = (await JsonAsync(draft)).GetProperty("toolVersionId").GetGuid();
        var version = await JsonAsync(await admin.GetAsync($"/api/v1/tools/versions/{versionId}"));
        Assert.Equal("request", version.GetProperty("connectorOperationKey").GetString());
        Assert.Equal("request", version.GetProperty("effectiveOperationKey").GetString());
        Assert.Equal("Available", version.GetProperty("operationStatus").GetString());
    }

    /// <summary>A tool draft that omits the key (every tool saved before the catalog) is still saved and resolves to the request operation.</summary>
    [Fact]
    public async Task ToolDraft_WithoutAnOperationKey_StillWorksOnHttpApi()
    {
        await ArrangeHttpApiAsync();
        using var admin = await (await PersonaTenant.CreateAsync()).ClientAsync(_factory, "Admin");
        var toolId = await CreateToolAsync(admin);

        var draft = await admin.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", DraftBody("HttpApi", null));

        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        var versionId = (await JsonAsync(draft)).GetProperty("toolVersionId").GetGuid();
        var version = await JsonAsync(await admin.GetAsync($"/api/v1/tools/versions/{versionId}"));
        Assert.Equal("request", version.GetProperty("effectiveOperationKey").GetString());
        Assert.Equal("Available", version.GetProperty("operationStatus").GetString());
    }

    /// <summary>An operation of a connector with no Available operation is 400 with the code CONNECTOR_NOT_AVAILABLE; an unknown key is 400 without it; neither stores a version.</summary>
    [Fact]
    public async Task ToolDraft_OnAConnectorWithNoRuntimeOrWithAnUnknownOperation_Is400()
    {
        var tenant = await PersonaTenant.CreateAsync();
        await ArrangeHttpApiAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var toolId = await CreateToolAsync(admin);

        var planned = await admin.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", DraftBody("Slack", "post_message"));
        Assert.Equal(HttpStatusCode.BadRequest, planned.StatusCode);
        var body = await JsonAsync(planned);
        Assert.Equal("CONNECTOR_NOT_AVAILABLE", body.GetProperty("code").GetString());
        Assert.DoesNotContain("Exception", body.ToString());

        var unknown = await admin.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", DraftBody("HttpApi", "no_such_operation"));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
        Assert.False((await JsonAsync(unknown)).TryGetProperty("code", out _));

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T", ("@T", toolId)));
    }

    private static object DraftBody(string connector, string? key) => new
    {
        connectorType = connector,
        operationConfigJson = "{\"method\":\"GET\",\"url\":\"https://example.test/api\"}",
        inputSchemaJson = "{\"type\":\"object\"}",
        sideEffect = "ReadOnly",
        connectorOperationKey = key,
    };

    private static async Task<Guid> CreateToolAsync(HttpClient admin)
    {
        var tool = await admin.PostAsJsonAsync("/api/v1/tools", new { name = "ops_" + Guid.NewGuid().ToString("N")[..12], description = "d" });
        Assert.Equal(HttpStatusCode.Created, tool.StatusCode);
        return (await JsonAsync(tool)).GetProperty("toolId").GetGuid();
    }

    /// <summary>
    /// A registry row owned by a tenant (TenantId not NULL) is invisible to the catalog reads: not in the list, and 404 for its detail and
    /// operations. Only platform built-ins are served until a tenant-custom connector feature exists. The row is plain SQL, removed in finally.
    /// </summary>
    [Fact]
    public async Task TenantOwnedConnector_IsNotListed_AndItsDetailAndOperationsAre404()
    {
        await ArrangeHttpApiAsync();
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, "Viewer");
        var type = "TenantOwned" + Guid.NewGuid().ToString("N")[..10];
        try
        {
            await using (var connection = new Microsoft.Data.SqlClient.SqlConnection(TestSupport.ConnectionString))
            {
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText =
                    @"INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source, TenantId)
                      VALUES (NEWID(), @T, N'Tenant owned test connector', N'1.0.0', N'Test', N'Definition', @Tenant);
                      INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Status, Source)
                      VALUES (@T, N'fetch', N'Fetch', N'Test', N'An available operation.', N'{}', N'{}', N'Read', N'Available', N'Definition');";
                command.Parameters.AddWithValue("@T", type);
                command.Parameters.AddWithValue("@Tenant", tenant.TenantId);
                await command.ExecuteNonQueryAsync();
            }

            var list = (await JsonAsync(await client.GetAsync("/api/v1/connectors"))).EnumerateArray().Select(c => c.GetProperty("connectorType").GetString()).ToList();
            Assert.DoesNotContain(type, list);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/connectors/{type}/operations")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/connectors/{type}/operations?status=Available")).StatusCode);
        }
        finally
        {
            await using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestSupport.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM connectors.ConnectorOperations WHERE ConnectorType = @T; DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;";
            command.Parameters.AddWithValue("@T", type);
            await command.ExecuteNonQueryAsync();
        }
    }
}
