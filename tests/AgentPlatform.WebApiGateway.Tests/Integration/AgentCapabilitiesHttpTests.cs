// File: AgentCapabilitiesHttpTests.cs
// build-capabilities-17a. HTTP-level behavior of capability declarations on agent versions, against the real Gateway host, real tokens, real personas and the real SQL stores:
//   * GET /api/v1/capability-types lists the capability list read from the database (ref.CapabilityCodes and ref.CapabilityOperations: browser, sql, calculate) with Read/Write operation classes,
//     enabled and available flags, for a signed-in user, and refuses anonymous callers;
//   * a draft save with capabilities round-trips through GET version and GET agent detail (camelCase: capabilityKey, connectionId, allowedOperations, secureTextAssetName, requiresChecker);
//   * refusals are 400 with the stable code in the body (another tenant's connection, wrong engine, a connection on calculate);
//   * maker-checker over HTTP: a version declaring click cannot be published by its author (409) and is published by a different Approver (204); a read-only version is published by its author;
//   * a foreign tenant's agent and a project the caller cannot reach answer exactly like a missing agent (same 404 title) for the save (with or without capabilities), read and publish routes.
// Fixed test data only: the held Test Settings tenant (and Test Isolation as the foreign tenant) through HeldTenants; connection and agent names carry the "tst-" style unique names.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Capability declaration HTTP tests; see this file's header.</summary>
public sealed class AgentCapabilitiesHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public AgentCapabilitiesHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Inserts a definition of an engine, a connection and an Active revision in a tenant (the same arrangement the catalog tests use).</summary>
    /// <param name="tenant">The tenant (its Admin authors, its Approver or Author activates).</param>
    /// <param name="engine">The definition's engine type.</param>
    /// <returns>The connection id.</returns>
    /// <remarks>Steps: 1. Insert definition, connection and a Draft revision. 2. Activate the revision as a different user and point the connection at it.</remarks>
    private static async Task<Guid> NewConnectionAsync(PersonaTenant tenant, string engine)
    {
        var definition = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var admin = tenant.Users["Admin"];
        var checker = tenant.Users.TryGetValue("Approver", out var approver) ? approver : tenant.Users["Author"];
        await ExecAsync(
            @"INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, @E, N'generic', N'Capability http test', N'globe', @A);
              INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @A);
              INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'https://api.example.test/v1', @A);
              UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @B, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;
              UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;",
            ("@D", definition), ("@T", tenant.TenantId), ("@K", "cap" + definition.ToString("N")[..12]), ("@E", engine), ("@A", admin), ("@B", checker),
            ("@C", connection), ("@N", "tst-capconn-" + connection.ToString("N")), ("@R", revision));
        return connection;
    }

    /// <summary>Creates an agent over HTTP.</summary>
    /// <param name="client">An authenticated client.</param>
    /// <param name="projectId">The project, or null for a tenant-wide agent.</param>
    /// <returns>The agent id.</returns>
    private static async Task<Guid> NewAgentAsync(HttpClient client, Guid? projectId = null)
    {
        var response = await client.PostAsJsonAsync("/api/v1/agents", new { name = FixedTestData.UniqueName("capagent"), description = "d", projectId });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("agentId").GetGuid();
    }

    /// <summary>Saves a draft with the given capabilities.</summary>
    /// <param name="client">An authenticated client.</param>
    /// <param name="agentId">The agent.</param>
    /// <param name="capabilities">The capability objects (anonymous objects in the wire shape).</param>
    /// <returns>The raw response.</returns>
    private static Task<HttpResponseMessage> SaveDraftAsync(HttpClient client, Guid agentId, params object[] capabilities) =>
        client.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = Array.Empty<Guid>(), capabilities,
        });

    /// <summary>Saves a draft and returns its version id (expects 200).</summary>
    /// <param name="client">An authenticated client.</param>
    /// <param name="agentId">The agent.</param>
    /// <param name="capabilities">The capability objects.</param>
    /// <returns>The version id.</returns>
    private static async Task<Guid> SaveOkAsync(HttpClient client, Guid agentId, params object[] capabilities)
    {
        var response = await SaveDraftAsync(client, agentId, capabilities);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("agentVersionId").GetGuid();
    }

    /// <summary>Publishes a version with its current ETag as If-Match.</summary>
    /// <param name="client">The publisher's client.</param>
    /// <param name="versionId">The version.</param>
    /// <returns>The publish response.</returns>
    private static async Task<HttpResponseMessage> PublishAsync(HttpClient client, Guid versionId)
    {
        var read = await client.GetAsync($"/api/v1/agents/versions/{versionId}");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/agents/versions/{versionId}/publish");
        request.Headers.TryAddWithoutValidation("If-Match", read.Headers.ETag?.Tag ?? "\"0000000000000000\"");
        return await client.SendAsync(request);
    }

    /// <summary>Reads the stable code and the title of a problem response.</summary>
    /// <param name="response">The response.</param>
    /// <returns>The raw body, so a test can look for the code anywhere in it.</returns>
    private static Task<string> BodyAsync(HttpResponseMessage response) => response.Content.ReadAsStringAsync();

    /// <summary>The capability-types route lists the list from the database for a user and refuses an anonymous caller.</summary>
    /// <remarks>Steps: 1. Sign in as a Viewer and read the route. 2. Check order, engine, connection need, Read/Write class, name, enabled and available flags. 3. An anonymous call is 401.</remarks>
    [Fact]
    public async Task CapabilityTypes_ListsTheRegistry_AndNeedsSignIn()
    {
        await using var held = await HeldTenants.AcquireAsync();
        using var viewer = await held.Tenant.ClientAsync(_factory, "Viewer");

        var response = await viewer.GetAsync("/api/v1/capability-types");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items");
        Assert.Equal(new[] { "browser", "sql", "calculate" }, items.EnumerateArray().Select(i => i.GetProperty("key").GetString()).ToArray());
        var browser = items[0];
        Assert.Equal("Browser", browser.GetProperty("engine").GetString());
        Assert.True(browser.GetProperty("requiresConnection").GetBoolean());
        Assert.Equal("Write", browser.GetProperty("operations").EnumerateArray().Single(o => o.GetProperty("key").GetString() == "click").GetProperty("sideEffect").GetString());
        Assert.Equal("Read", browser.GetProperty("operations").EnumerateArray().Single(o => o.GetProperty("key").GetString() == "get_text").GetProperty("sideEffect").GetString());
        Assert.False(items[2].GetProperty("requiresConnection").GetBoolean());
        Assert.True(browser.GetProperty("isAvailable").GetBoolean());
        Assert.True(browser.GetProperty("supportsSecureText").GetBoolean());
        var click = browser.GetProperty("operations").EnumerateArray().Single(o => o.GetProperty("key").GetString() == "click");
        Assert.True(click.GetProperty("isEnabled").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(click.GetProperty("name").GetString()));

        using var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/capability-types")).StatusCode);
    }

    /// <summary>A draft with capabilities comes back from the version read and the agent detail, and the next save replaces it.</summary>
    /// <remarks>Steps: 1. Save browser and calculate declarations. 2. Read the version and the agent detail. 3. Save with none and read again: cleared.</remarks>
    [Fact]
    public async Task Draft_WithCapabilities_RoundTrips()
    {
        await using var held = await HeldTenants.AcquireAsync();
        using var admin = await held.Tenant.ClientAsync(_factory, "Admin");
        var browser = await NewConnectionAsync(held.Tenant, "Browser");
        var agentId = await NewAgentAsync(admin);

        var versionId = await SaveOkAsync(admin, agentId,
            new { capabilityKey = "browser", connectionId = browser, allowedOperations = new[] { "open_browser", "get_text" } },
            new { capabilityKey = "calculate", connectionId = (Guid?)null, allowedOperations = new[] { "evaluate" } });

        var version = await (await admin.GetAsync($"/api/v1/agents/versions/{versionId}")).Content.ReadFromJsonAsync<JsonElement>();
        var capabilities = version.GetProperty("capabilities").EnumerateArray().ToList();
        Assert.Equal(2, capabilities.Count);
        var read = capabilities.Single(c => c.GetProperty("capabilityKey").GetString() == "browser");
        Assert.Equal(browser, read.GetProperty("connectionId").GetGuid());
        Assert.Equal(new[] { "get_text", "open_browser" }, read.GetProperty("allowedOperations").EnumerateArray().Select(o => o.GetString()!).OrderBy(o => o).ToArray());
        Assert.False(read.GetProperty("requiresChecker").GetBoolean());

        var detail = await (await admin.GetAsync($"/api/v1/agents/{agentId}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, detail.GetProperty("versions")[0].GetProperty("capabilities").GetArrayLength());

        await SaveOkAsync(admin, agentId);
        var cleared = await (await admin.GetAsync($"/api/v1/agents/versions/{versionId}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, cleared.GetProperty("capabilities").GetArrayLength());
    }

    /// <summary>Another tenant's connection, a wrong-engine connection and a connection on calculate are 400 with the stable code, and nothing is saved.</summary>
    /// <remarks>Steps: 1. Arrange a foreign, a wrong-engine and an own connection. 2. Save each bad declaration and expect 400 with its code. 3. The agent has no version.</remarks>
    [Fact]
    public async Task Draft_WithBadDeclarations_Is400_WithStableCodes()
    {
        await using var held = await HeldTenants.AcquireAsync(withOther: true);
        using var admin = await held.Tenant.ClientAsync(_factory, "Admin");
        var foreign = await NewConnectionAsync(held.Other!, "Browser");
        var http = await NewConnectionAsync(held.Tenant, "HttpApi");
        var own = await NewConnectionAsync(held.Tenant, "Browser");
        var agentId = await NewAgentAsync(admin);

        var cases = new (object Declaration, string Code)[]
        {
            (new { capabilityKey = "browser", connectionId = foreign, allowedOperations = new[] { "get_text" } }, "CAPABILITY_CONNECTION_NOT_FOUND"),
            (new { capabilityKey = "browser", connectionId = http, allowedOperations = new[] { "get_text" } }, "CAPABILITY_ENGINE_MISMATCH"),
            (new { capabilityKey = "calculate", connectionId = own, allowedOperations = new[] { "evaluate" } }, "CAPABILITY_CONNECTION_NOT_ALLOWED"),
            (new { capabilityKey = "browser", connectionId = own, allowedOperations = new[] { "inject_javascript" } }, "CAPABILITY_OPERATION_UNKNOWN"),
        };
        foreach (var (declaration, code) in cases)
        {
            var response = await SaveDraftAsync(admin, agentId, declaration);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(code, await BodyAsync(response));
        }

        var detail = await (await admin.GetAsync($"/api/v1/agents/{agentId}")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, detail.GetProperty("versions").GetArrayLength());
    }

    /// <summary>A declared click needs a second person: the author is refused (409) and a different Approver publishes (204); a read-only version is published by its author.</summary>
    /// <remarks>Steps: 1. Save a click declaration and see requiresChecker. 2. The author's publish is 409; the Approver's is 204. 3. A read-only version is published by its author (204).</remarks>
    [Fact]
    public async Task WriteOperation_NeedsASecondPerson_ReadOnlyDoesNot()
    {
        await using var held = await HeldTenants.AcquireAsync();
        using var admin = await held.Tenant.ClientAsync(_factory, "Admin");
        using var approver = await held.Tenant.ClientAsync(_factory, "Approver");
        var browser = await NewConnectionAsync(held.Tenant, "Browser");

        var writing = await NewAgentAsync(admin);
        var writingVersion = await SaveOkAsync(admin, writing, new { capabilityKey = "browser", connectionId = browser, allowedOperations = new[] { "open_browser", "click" } });
        Assert.True((await (await admin.GetAsync($"/api/v1/agents/versions/{writingVersion}")).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("capabilities")[0].GetProperty("requiresChecker").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await PublishAsync(admin, writingVersion)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(approver, writingVersion)).StatusCode);

        var reading = await NewAgentAsync(admin);
        var readingVersion = await SaveOkAsync(admin, reading, new { capabilityKey = "browser", connectionId = browser, allowedOperations = new[] { "open_browser", "get_text" } });
        Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(admin, readingVersion)).StatusCode);
    }

    /// <summary>A foreign tenant's agent and an unreachable project's agent answer exactly like a missing agent for the capability save, the version read and the publish.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Arrange a tenant-wide agent and a project agent (the Author is not a member), each with a calculate version.
    /// 2. A foreign Admin, and the Author, are answered with the missing agent's 404 title for saves (with and without capabilities) and version reads.
    /// 3. The Approver, who cannot reach the project, gets the same 404 when publishing the project version; the owner still reads it and publishes it (204).
    /// </remarks>
    [Fact]
    public async Task ForeignTenantAndForeignProject_Return_TheSame404_AsMissing()
    {
        await using var held = await HeldTenants.AcquireAsync(withOther: true);
        using var admin = await held.Tenant.ClientAsync(_factory, "Admin");
        using var strangerAdmin = await held.Other!.ClientAsync(_factory, "Admin");
        using var author = await held.Tenant.ClientAsync(_factory, "Author");
        using var approver = await held.Tenant.ClientAsync(_factory, "Approver");
        var projectId = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);",
            ("@P", projectId), ("@T", held.Tenant.TenantId), ("@N", FixedTestData.UniqueName("capproj")), ("@U", held.Tenant.Users["Admin"]));
        var tenantAgent = await NewAgentAsync(admin);
        var projectAgent = await NewAgentAsync(admin, projectId);
        var calc = new { capabilityKey = "calculate", connectionId = (Guid?)null, allowedOperations = new[] { "evaluate" } };
        var projectVersion = await SaveOkAsync(admin, projectAgent, calc);
        var tenantVersion = await SaveOkAsync(admin, tenantAgent, calc);
        var missing = Guid.NewGuid();

        // Reads the status and the problem title of a response, so two refusals can be compared for sameness.
        async Task<(HttpStatusCode Status, string Title)> Title(HttpResponseMessage response) =>
            (response.StatusCode, (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("title").GetString()!);

        var absent = await Title(await SaveDraftAsync(strangerAdmin, missing, calc));
        Assert.Equal(HttpStatusCode.NotFound, absent.Status);
        Assert.Equal(absent, await Title(await SaveDraftAsync(strangerAdmin, tenantAgent, calc)));
        Assert.Equal(absent, await Title(await SaveDraftAsync(author, projectAgent, calc)));
        Assert.Equal(absent, await Title(await SaveDraftAsync(author, projectAgent)));
        Assert.Equal(absent, await Title(await SaveDraftAsync(strangerAdmin, tenantAgent)));
        Assert.Equal(absent, await Title(await strangerAdmin.GetAsync($"/api/v1/agents/versions/{tenantVersion}")));
        Assert.Equal(absent, await Title(await author.GetAsync($"/api/v1/agents/versions/{projectVersion}")));

        Assert.Equal(absent, await Title(await PublishAsync(approver, projectVersion)));

        // The owner is unaffected: the declarations are still there, and the publish was not done by the refused call.
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/agents/versions/{projectVersion}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(admin, projectVersion)).StatusCode);
    }

    /// <summary>Executes one parameterized statement.</summary>
    /// <param name="sql">The statement.</param>
    /// <param name="parameters">Named parameters.</param>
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
}
