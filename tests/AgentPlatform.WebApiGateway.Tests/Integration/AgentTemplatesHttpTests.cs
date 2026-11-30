// File: AgentTemplatesHttpTests.cs
// HTTP-level behavior of the starter agent template routes (build-starter-agents phase 1) against the real Platform API host, real tokens, real
// personas, the real embedded template loader, the real engine source and real SQL Server:
//   * GET /api/v1/agent-templates lists six templates with derived status (Available vs Planned with the missing engines);
//   * GET /api/v1/agent-templates/{id} previews one in full; an unknown id is 404;
//   * POST /api/v1/agent-templates/{id}/use copies an Available template into the caller's tenant as a Draft agent (201), refuses a Planned one
//     (409, naming the engines), refuses a project the caller cannot reach (404, the same as a missing one), and refuses callers without the permission (403);
//   * the copy is a Draft: it is never published by the call, and the author without agents.publish cannot publish it.
// (Service principals are refused on every user route by PlatformRouteEnumerationTests / PrincipalKindHttpTests, which enumerate these routes too.)
// Queue step 16: every test holds the fixed Test Settings tenant (and Test Isolation as the second tenant where one is needed) under their cross-process locks through HeldTenants: the
// template tools are named by the operation, so "Created" versus "Reused" and "creates nothing" depend on the tenant holding no other test's agents and tools. Draft agents and tools are
// removed when the hold ends; agent names carry the "tst-" prefix.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>HTTP behavior of the agent template routes - see this file's header.</summary>
public sealed class AgentTemplatesHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Platform API host.</param>
    public AgentTemplatesHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Arranges the Documents connector the Runner's registrar would write, so the extractor's engine is registered.</summary>
    private static async Task ArrangeDocumentsEngineAsync()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorRegistry WHERE ConnectorType = N'Documents')
    INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source)
    VALUES (NEWID(), N'Documents', N'Documents', N'1.0.0', N'Documents', N'Builtin');
IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorOperations WHERE ConnectorType = N'Documents' AND OperationKey = N'read_document')
    INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source)
    VALUES (N'Documents', N'read_document', N'Read document', N'Documents', N'Test arrange row.', N'{""type"":""object""}', N'{""type"":""object""}', N'Read', N'Normal', N'Available', N'1.0.0', 10, 1, N'Builtin');";
        try
        {
            await command.ExecuteNonQueryAsync();
        }
        catch (SqlException ex) when (ex.Number is 2627 or 2601)
        {
            // A parallel test wrote the same rows.
        }
    }

    /// <summary>Counts the agents of a held tenant (nothing else writes to it while it is held, so a before and after pair proves "creates nothing").</summary>
    /// <param name="tenantId">The held tenant.</param>
    /// <returns>The number of agent rows.</returns>
    private static async Task<long> AgentCountAsync(Guid tenantId) =>
        await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Agents WHERE TenantId = @T;", ("@T", tenantId));

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    /// <summary>True when a built-in connector of the engine has an Available operation in the database (the rule the service uses).</summary>
    /// <param name="engine">The engine id.</param>
    private static async Task<bool> EngineRegisteredAsync(string engine) =>
        await PersonaTenant.ScalarAsync(
            "SELECT COUNT(*) FROM connectors.ConnectorRegistry r WHERE r.EngineType = @E AND r.Source = N'Builtin' AND r.TenantId IS NULL AND EXISTS (SELECT 1 FROM connectors.ConnectorOperations o WHERE o.ConnectorType = r.ConnectorType AND o.Status = N'Available');",
            ("@E", engine)) > 0;

    /// <summary>Any signed-in agent reader lists the six templates with derived status and tool names.</summary>
    [Fact]
    public async Task List_ReturnsSixTemplatesWithDerivedStatus()
    {
        await ArrangeDocumentsEngineAsync();
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var client = await tenant.ClientAsync(_factory, "Viewer");
        var response = await client.GetAsync("/api/v1/agent-templates");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await JsonAsync(response)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(6, items.Count);
        string Status(string id) => items.Single(i => i.GetProperty("templateId").GetString() == id).GetProperty("status").GetString()!;
        Assert.Equal("Available", Status("document-extractor"));
        Assert.Equal("Available", Status("validator"));
        // Phase 2: Data Fetcher and Web Navigator are real templates, Available exactly when their one engine has been registered by a Runner in this database.
        Assert.Equal(await EngineRegisteredAsync("Relational") ? "Available" : "Planned", Status("data-fetcher"));
        Assert.Equal(await EngineRegisteredAsync("Browser") ? "Available" : "Planned", Status("web-navigator"));
        var navigator = items.Single(i => i.GetProperty("templateId").GetString() == "web-navigator");
        Assert.Equal("Browser", navigator.GetProperty("requiredEngines")[0].GetString());
        Assert.Equal(1, navigator.GetProperty("requiredEngines").GetArrayLength());
        var needs = navigator.GetProperty("connectionTools");
        Assert.Equal("Browser", needs.GetProperty("engine").GetString());
        Assert.Equal((1, 1, true), (needs.GetProperty("minConnections").GetInt32(), needs.GetProperty("maxConnections").GetInt32(), needs.GetProperty("secureTextOptional").GetBoolean()));
        Assert.Equal(8, needs.GetProperty("operations").GetArrayLength());
        var fetcher = items.Single(i => i.GetProperty("templateId").GetString() == "data-fetcher");
        Assert.Equal(new[] { "Relational" }, fetcher.GetProperty("requiredEngines").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.True(fetcher.GetProperty("connectionTools").GetProperty("allRead").GetBoolean());
        Assert.Equal(JsonValueKind.Null, items.Single(i => i.GetProperty("templateId").GetString() == "validator").GetProperty("connectionTools").ValueKind);
        var extractor = items.Single(i => i.GetProperty("templateId").GetString() == "document-extractor");
        Assert.Equal("read_document", extractor.GetProperty("toolNames")[0].GetString());
    }

    /// <summary>A caller without agents.view is refused (403), and an anonymous caller 401.</summary>
    [Fact]
    public async Task List_NeedsAViewPermission_AndAToken()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var nobody = await tenant.ClientAsync(_factory, PersonaTenant.None);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync("/api/v1/agent-templates")).StatusCode);
        using var anonymous = await tenant.ClientAsync(_factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/agent-templates")).StatusCode);
    }

    /// <summary>Detail returns instructions, schemas and tools for preview; an unknown id is 404.</summary>
    [Fact]
    public async Task Get_ReturnsThePreview_OrNotFound()
    {
        await ArrangeDocumentsEngineAsync();
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var client = await tenant.ClientAsync(_factory, "Author");
        var response = await client.GetAsync("/api/v1/agent-templates/validator");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("instructions").GetString()));
        Assert.Contains("PRICE_MISMATCH", body.GetProperty("outputSchemaJson").GetString());
        Assert.Equal("validator", body.GetProperty("summary").GetProperty("templateId").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/agent-templates/nope")).StatusCode);
    }

    /// <summary>Use copies the template as a Draft agent (201), never publishes, and the author persona cannot publish it.</summary>
    [Fact]
    public async Task Use_CreatesADraftAgent_NeverPublished()
    {
        await ArrangeDocumentsEngineAsync();
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var author = await tenant.ClientAsync(_factory, "Author");
        var response = await author.PostAsJsonAsync("/api/v1/agent-templates/document-extractor/use", new { name = FixedTestData.UniqueName("invoice-reader"), modelAlias = "standard" });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        var agentId = body.GetProperty("agentId").GetGuid();
        var draftId = body.GetProperty("draftVersionId").GetGuid();
        Assert.Equal("document-extractor", body.GetProperty("templateId").GetString());
        Assert.Equal("Created", body.GetProperty("tools")[0].GetProperty("outcome").GetString());
        Assert.True(body.GetProperty("nextSteps").GetArrayLength() >= 3);
        Assert.Equal($"/api/v1/agents/{agentId}", response.Headers.Location!.ToString());

        var version = await JsonAsync(await author.GetAsync($"/api/v1/agents/versions/{draftId}"));
        Assert.Equal("Draft", version.GetProperty("status").GetString());
        Assert.Equal("standard", version.GetProperty("modelAlias").GetString());
        Assert.Contains("vendorName", version.GetProperty("outputSchemaJson").GetString());

        // The author persona holds no agents.publish: the copy stays a draft.
        using var publish = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/agents/versions/{draftId}/publish");
        publish.Headers.TryAddWithoutValidation("If-Match", "\"0000000000000000\"");
        Assert.Equal(HttpStatusCode.Forbidden, (await author.SendAsync(publish)).StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentVersionId = @V AND Status = 'Published';", ("@V", draftId)));
    }

    /// <summary>Rev 2: publishing the agent while the template's tool is still Draft is 409 TOOLS_NOT_PUBLISHED with the tool's id and name, and the refusal is audited Denied with that code.</summary>
    [Fact]
    public async Task Publish_WhileTheTemplateToolIsDraft_Is409WithTheToolsAndAnAuditedDenial()
    {
        await ArrangeDocumentsEngineAsync();
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var author = await tenant.ClientAsync(_factory, "Author");
        var use = await author.PostAsJsonAsync("/api/v1/agent-templates/document-extractor/use", new { name = FixedTestData.UniqueName("publish-gate"), modelAlias = "standard" });
        Assert.Equal(HttpStatusCode.Created, use.StatusCode);
        var body = await JsonAsync(use);
        var draftId = body.GetProperty("draftVersionId").GetGuid();
        var toolId = body.GetProperty("tools")[0].GetProperty("toolId").GetGuid();
        var toolName = body.GetProperty("tools")[0].GetProperty("toolName").GetString();

        using var approver = await tenant.ClientAsync(_factory, "Approver");
        var version = await approver.GetAsync($"/api/v1/agents/versions/{draftId}");
        using var publish = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/agents/versions/{draftId}/publish");
        publish.Headers.TryAddWithoutValidation("If-Match", version.Headers.ETag!.Tag);
        var response = await approver.SendAsync(publish);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var problem = await JsonAsync(response);
        Assert.Equal("TOOLS_NOT_PUBLISHED", problem.GetProperty("code").GetString());
        Assert.Equal("1 tool is still Draft and would not be included: publish it first (Agent Hub › Tools), then publish the agent.", problem.GetProperty("title").GetString());
        var tool = Assert.Single(problem.GetProperty("tools").EnumerateArray());
        Assert.Equal((toolId, toolName), (tool.GetProperty("toolId").GetGuid(), tool.GetProperty("name").GetString()));
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentVersionId = @V AND Status = 'Published';", ("@V", draftId)));
        Assert.Equal(1, await PersonaTenant.ScalarAsync(
            "SELECT COUNT(*) FROM audit.AuditEvents WHERE TenantId = @T AND OccurredAtUtc >= @S AND EventType = N'catalog.agent.published' AND Outcome = N'Denied' AND ReasonCode = N'TOOLS_NOT_PUBLISHED';",
            ("@T", tenant.TenantId), ("@S", held.AuditSince)));

        // The detail read carries the intended tool for the editor.
        var detail = await JsonAsync(await author.GetAsync($"/api/v1/agents/{body.GetProperty("agentId").GetGuid()}"));
        var intended = Assert.Single(detail.GetProperty("intendedTools").EnumerateArray());
        Assert.Equal((toolId, "Draft"), (intended.GetProperty("toolId").GetGuid(), intended.GetProperty("latestStatus").GetString()));
    }

    /// <summary>A Planned template answers 409 naming the missing engines, and creates nothing.</summary>
    [Fact]
    public async Task Use_ConnectionTemplate_WithoutItsEngine_Is409NamingTheEngine()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        var agentsBefore = await AgentCountAsync(tenant.TenantId);
        using var author = await tenant.ClientAsync(_factory, "Author");
        // Which engines a Runner has registered in the shared database varies, so the expectation is read with the same rule the service uses (a built-in connector with an Available operation).
        foreach (var (template, engine) in new[] { ("data-fetcher", "Relational"), ("web-navigator", "Browser") })
        {
            if (await EngineRegisteredAsync(engine))
            {
                continue;
            }

            var response = await author.PostAsJsonAsync($"/api/v1/agent-templates/{template}/use", new { modelAlias = "standard" });
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains(engine, body, StringComparison.Ordinal);
            Assert.DoesNotContain("Files", body, StringComparison.Ordinal); // phase 2: Data Fetcher no longer needs the unbuilt Files engine
        }

        Assert.Equal(agentsBefore, await AgentCountAsync(tenant.TenantId));
    }

    /// <summary>The new request fields reach the service: a template that takes no connection refuses connectionIds and a credential asset with 400 and a stable code, and nothing is created.</summary>
    [Fact]
    public async Task Use_ConnectionIdsOnAModelOnlyTemplate_Is400WithACode()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        var agentsBefore = await AgentCountAsync(tenant.TenantId);
        using var author = await tenant.ClientAsync(_factory, "Author");

        var withConnection = await author.PostAsJsonAsync("/api/v1/agent-templates/validator/use", new { modelAlias = "standard", connectionIds = new[] { Guid.NewGuid() } });
        var withAsset = await author.PostAsJsonAsync("/api/v1/agent-templates/validator/use", new { modelAlias = "standard", credentialAsset = "Portal login" });

        Assert.Equal(HttpStatusCode.BadRequest, withConnection.StatusCode);
        Assert.Equal("CONNECTIONS_NOT_ACCEPTED", (await JsonAsync(withConnection)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, withAsset.StatusCode);
        Assert.Equal("CONNECTIONS_NOT_ACCEPTED", (await JsonAsync(withAsset)).GetProperty("code").GetString());
        Assert.Equal(agentsBefore, await AgentCountAsync(tenant.TenantId));
    }

    /// <summary>With the engine registered, a connection template refuses no connection (400 CONNECTIONS_REQUIRED), too many (400 TOO_MANY_CONNECTIONS) and an unknown connection (the same 404 as another tenant's), creating nothing.</summary>
    [Fact]
    public async Task Use_ConnectionTemplate_RefusesBadConnectionChoices_WhenTheEngineIsRegistered()
    {
        if (!await EngineRegisteredAsync("Relational"))
        {
            return; // the Planned answer is covered by the test above; this database has no Runner-registered Relational engine
        }

        await using var held = await HeldTenants.AcquireAsync();

        var tenant = held.Tenant;
        var agentsBefore = await AgentCountAsync(tenant.TenantId);
        using var author = await tenant.ClientAsync(_factory, "Author");

        var none = await author.PostAsJsonAsync("/api/v1/agent-templates/data-fetcher/use", new { modelAlias = "standard" });
        var many = await author.PostAsJsonAsync("/api/v1/agent-templates/data-fetcher/use", new { modelAlias = "standard", connectionIds = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray() });
        var unknown = await author.PostAsJsonAsync("/api/v1/agent-templates/data-fetcher/use", new { modelAlias = "standard", connectionIds = new[] { Guid.NewGuid() } });
        var asset = await author.PostAsJsonAsync("/api/v1/agent-templates/data-fetcher/use", new { modelAlias = "standard", connectionIds = new[] { Guid.NewGuid() }, credentialAsset = "Portal login" });

        Assert.Equal((HttpStatusCode.BadRequest, "CONNECTIONS_REQUIRED"), (none.StatusCode, (await JsonAsync(none)).GetProperty("code").GetString()));
        Assert.Equal((HttpStatusCode.BadRequest, "TOO_MANY_CONNECTIONS"), (many.StatusCode, (await JsonAsync(many)).GetProperty("code").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal((HttpStatusCode.BadRequest, "CREDENTIAL_ASSET_NOT_SUPPORTED"), (asset.StatusCode, (await JsonAsync(asset)).GetProperty("code").GetString()));
        Assert.Equal(agentsBefore, await AgentCountAsync(tenant.TenantId));
    }

    /// <summary>An unknown template is 404; a caller without agents.manage is 403 and creates nothing; an invalid override is 400.</summary>
    [Fact]
    public async Task Use_UnknownTemplate_Forbidden_AndInvalidOverride()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        var agentsBefore = await AgentCountAsync(tenant.TenantId);
        using var author = await tenant.ClientAsync(_factory, "Author");
        Assert.Equal(HttpStatusCode.NotFound, (await author.PostAsJsonAsync("/api/v1/agent-templates/nope/use", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await author.PostAsJsonAsync("/api/v1/agent-templates/validator/use", new { modelAlias = "no-such-alias" })).StatusCode);
        using var viewer = await tenant.ClientAsync(_factory, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/v1/agent-templates/validator/use", new { })).StatusCode);
        Assert.Equal(agentsBefore, await AgentCountAsync(tenant.TenantId));
    }

    /// <summary>A project the caller is not a member of, and a project of another tenant, both answer the same 404 and create nothing; a tenant Admin may use any project of the tenant.</summary>
    [Fact]
    public async Task Use_ProjectAccessIsRespected()
    {
        await using var held = await HeldTenants.AcquireAsync(withOther: true);
        var tenant = held.Tenant;
        var agentsBefore = await AgentCountAsync(tenant.TenantId);
        var other = held.Other!;
        var projectId = Guid.NewGuid();
        var foreignProjectId = Guid.NewGuid();
        await InsertProjectAsync(projectId, tenant.TenantId, tenant.Users["Admin"]);
        await InsertProjectAsync(foreignProjectId, other.TenantId, other.Users["Admin"]);

        using var author = await tenant.ClientAsync(_factory, "Author");
        var notMember = await author.PostAsJsonAsync("/api/v1/agent-templates/validator/use", new { projectId });
        var foreign = await author.PostAsJsonAsync("/api/v1/agent-templates/validator/use", new { projectId = foreignProjectId });
        var missing = await author.PostAsJsonAsync("/api/v1/agent-templates/validator/use", new { projectId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.NotFound, notMember.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(Strip(await notMember.Content.ReadAsStringAsync()), Strip(await foreign.Content.ReadAsStringAsync()));
        Assert.Equal(agentsBefore, await AgentCountAsync(tenant.TenantId));

        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var ok = await admin.PostAsJsonAsync("/api/v1/agent-templates/validator/use", new { projectId });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Agents WHERE TenantId = @T AND ProjectId = @P;", ("@T", tenant.TenantId), ("@P", projectId)));
    }

    /// <summary>Removes the per-request trace id so two problem bodies can be compared.</summary>
    private static string Strip(string body) => System.Text.RegularExpressions.Regex.Replace(body, "\"traceId\":\"[^\"]*\"", string.Empty);

    /// <summary>Inserts a project with plain SQL.</summary>
    /// <param name="projectId">The project id.</param>
    /// <param name="tenantId">Its tenant.</param>
    /// <param name="createdBy">The creating user.</param>
    private static async Task InsertProjectAsync(Guid projectId, Guid tenantId, Guid createdBy)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);";
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", FixedTestData.UniqueName("tmpl"));
        command.Parameters.AddWithValue("@U", createdBy);
        await command.ExecuteNonQueryAsync();
    }
}
