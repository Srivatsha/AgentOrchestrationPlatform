// File: AgentTemplatesHttpTests.cs
// HTTP-level behavior of the starter agent template routes (build-starter-agents phase 1) against the real Platform API host, real tokens, real
// personas, the real embedded template loader, the real engine source and real SQL Server:
//   * GET /api/v1/agent-templates lists six templates with derived status (Available vs Planned with the missing engines);
//   * GET /api/v1/agent-templates/{id} previews one in full; an unknown id is 404;
//   * POST /api/v1/agent-templates/{id}/use copies an Available template into the caller's tenant as a Draft agent (201), refuses a Planned one
//     (409, naming the engines), refuses a project the caller cannot reach (404, the same as a missing one), and refuses callers without the permission (403);
//   * the copy is a Draft: it is never published by the call, and the author without agents.publish cannot publish it.
// (Service principals are refused on every user route by PlatformRouteEnumerationTests / PrincipalKindHttpTests, which enumerate these routes too.)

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

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    /// <summary>Any signed-in agent reader lists the six templates with derived status and tool names.</summary>
    [Fact]
    public async Task List_ReturnsSixTemplatesWithDerivedStatus()
    {
        await ArrangeDocumentsEngineAsync();
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, "Viewer");
        var response = await client.GetAsync("/api/v1/agent-templates");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var items = (await JsonAsync(response)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(6, items.Count);
        string Status(string id) => items.Single(i => i.GetProperty("templateId").GetString() == id).GetProperty("status").GetString()!;
        Assert.Equal("Available", Status("document-extractor"));
        Assert.Equal("Available", Status("validator"));
        Assert.Equal("Planned", Status("data-fetcher"));
        var navigator = items.Single(i => i.GetProperty("templateId").GetString() == "web-navigator");
        var missing = navigator.GetProperty("missingEngines");
        // the Browser engine is missing until a Runner that runs it has registered the connector in this database (build-browser-engine); the template stays Planned for other reasons too
        Assert.True(missing.GetArrayLength() == 0 || missing[0].GetString() == "Browser");
        var extractor = items.Single(i => i.GetProperty("templateId").GetString() == "document-extractor");
        Assert.Equal("read_document", extractor.GetProperty("toolNames")[0].GetString());
    }

    /// <summary>A caller without agents.view is refused (403), and an anonymous caller 401.</summary>
    [Fact]
    public async Task List_NeedsAViewPermission_AndAToken()
    {
        var tenant = await PersonaTenant.CreateAsync();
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
        var tenant = await PersonaTenant.CreateAsync();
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
        var tenant = await PersonaTenant.CreateAsync();
        using var author = await tenant.ClientAsync(_factory, "Author");
        var response = await author.PostAsJsonAsync("/api/v1/agent-templates/document-extractor/use", new { name = "Invoice reader " + Guid.NewGuid().ToString("N")[..6], modelAlias = "standard" });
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

    /// <summary>A Planned template answers 409 naming the missing engines, and creates nothing.</summary>
    [Fact]
    public async Task Use_PlannedTemplate_Is409NamingTheEngines()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var author = await tenant.ClientAsync(_factory, "Author");
        // The data fetcher needs Relational and Files; which of them a Runner has registered in the shared database varies (Relational is merged, Files is not), so the engines the refusal must
        // name are the ones the database does NOT have registered, read with the same rule the service uses (a built-in connector with an Available operation).
        var missing = new List<string>();
        foreach (var engine in new[] { "Relational", "Files" })
        {
            var registered = await PersonaTenant.ScalarAsync(
                "SELECT COUNT(*) FROM connectors.ConnectorRegistry r WHERE r.EngineType = @E AND r.Source = N'Builtin' AND r.TenantId IS NULL AND EXISTS (SELECT 1 FROM connectors.ConnectorOperations o WHERE o.ConnectorType = r.ConnectorType AND o.Status = N'Available');",
                ("@E", engine));
            if (registered == 0)
            {
                missing.Add(engine);
            }
        }

        var response = await author.PostAsJsonAsync("/api/v1/agent-templates/data-fetcher/use", new { modelAlias = "standard" });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        if (missing.Count > 0)
        {
            // branch 1: at least one engine is missing; the 409 names every missing engine and none that is registered
            Assert.All(missing, engine => Assert.Contains(engine, body, StringComparison.Ordinal));
            Assert.All(new[] { "Relational", "Files" }.Except(missing), engine => Assert.DoesNotContain(engine, body, StringComparison.Ordinal));
        }
        else
        {
            // branch 2: both engines are registered; the template is still refused (409) because it is a shell, not because of an engine
            Assert.Contains("no instructions or contracts", body, StringComparison.Ordinal);
        }

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Agents WHERE TenantId = @T;", ("@T", tenant.TenantId)));
    }

    /// <summary>An unknown template is 404; a caller without agents.manage is 403 and creates nothing; an invalid override is 400.</summary>
    [Fact]
    public async Task Use_UnknownTemplate_Forbidden_AndInvalidOverride()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var author = await tenant.ClientAsync(_factory, "Author");
        Assert.Equal(HttpStatusCode.NotFound, (await author.PostAsJsonAsync("/api/v1/agent-templates/nope/use", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await author.PostAsJsonAsync("/api/v1/agent-templates/validator/use", new { modelAlias = "no-such-alias" })).StatusCode);
        using var viewer = await tenant.ClientAsync(_factory, "Viewer");
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/v1/agent-templates/validator/use", new { })).StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Agents WHERE TenantId = @T;", ("@T", tenant.TenantId)));
    }

    /// <summary>A project the caller is not a member of, and a project of another tenant, both answer the same 404 and create nothing; a tenant Admin may use any project of the tenant.</summary>
    [Fact]
    public async Task Use_ProjectAccessIsRespected()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var other = await PersonaTenant.CreateAsync();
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
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Agents WHERE TenantId = @T;", ("@T", tenant.TenantId)));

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
        command.Parameters.AddWithValue("@N", $"tmpl-{projectId:N}");
        command.Parameters.AddWithValue("@U", createdBy);
        await command.ExecuteNonQueryAsync();
    }
}
