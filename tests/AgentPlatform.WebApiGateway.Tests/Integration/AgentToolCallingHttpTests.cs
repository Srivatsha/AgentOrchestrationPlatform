// File: AgentToolCallingHttpTests.cs
// HTTP-level behaviour added by build-agent-tool-calling, against the real Gateway host, real JWT validation,
// the real permission handler and real SQL Server personas:
//   * GET/PUT /api/v1/agents/settings (the tenant tool-call maximum): tenant administrators only (Project Owner
//     and Author hold agents.manage but are refused), defaults when unset, values validated, the tenant always
//     from the token (a body or query tenant is ignored), and one tenant's setting never visible to another;
//   * caps on the agent draft body and on the agent version DTO (maxToolCallsPerResponse / maxToolCallsPerNode),
//     including refusal above the tenant maximum (400);
//   * POST /api/v1/tools/{toolId}/archive: 204, idempotent, 404 for another tenant's tool, tools.manage only, and
//     an archived tool refused when added to an agent draft.
// The persona matrix for the new routes is in AgentCatalogRoutePermissionTests.
// Queue step 16: every test holds the fixed Test Settings tenant (and Test Isolation as the second tenant where a test needs one) through HeldTenants, because the tenant's tool-call
// settings (one row per tenant), the platform defaults the draft caps are checked against and the stranger-tenant checks are whole-tenant state. Tool and agent names carry the "tst-" prefix
// (published tool versions are immutable and stay behind); draft agents and tools are removed when the hold ends.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>HTTP behaviour of the tool-call settings, caps and tool archive; see the file header.</summary>
public sealed class AgentToolCallingHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public AgentToolCallingHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Reads a response body as JSON.</summary>
    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => await response.Content.ReadFromJsonAsync<JsonElement>();

    /// <summary>A unique tool name valid for every provider.</summary>
    private static string UniqueName() => FixedTestData.UniqueName("t");

    /// <summary>Creates an agent and returns its id.</summary>
    private static async Task<Guid> CreateAgentAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/v1/agents", new { name = FixedTestData.UniqueName("agent") });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("agentId").GetGuid();
    }

    /// <summary>Creates and publishes a read-only tool as the admin, returning its tool id and version id.</summary>
    private static async Task<(Guid ToolId, Guid VersionId)> PublishedToolAsync(HttpClient admin)
    {
        var tool = await admin.PostAsJsonAsync("/api/v1/tools", new { name = UniqueName(), description = "d" });
        Assert.Equal(HttpStatusCode.Created, tool.StatusCode);
        var toolId = (await JsonAsync(tool)).GetProperty("toolId").GetGuid();
        var draft = await admin.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new
        {
            connectorType = "HttpApi", operationConfigJson = "{\"url\":\"https://example.test\"}", inputSchemaJson = "{\"type\":\"object\"}", sideEffect = "ReadOnly"
        });
        var versionId = (await JsonAsync(draft)).GetProperty("toolVersionId").GetGuid();
        var read = await admin.GetAsync($"/api/v1/tools/versions/{versionId}");
        using var publish = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/tools/versions/{versionId}/publish");
        publish.Headers.TryAddWithoutValidation("If-Match", read.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.SendAsync(publish)).StatusCode);
        return (toolId, versionId);
    }

    /// <summary>Saves an agent draft with the given caps (null caps are omitted from the body).</summary>
    private static Task<HttpResponseMessage> SaveDraftAsync(HttpClient client, Guid agentId, int? perResponse, int? perNode, params Guid[] tools) =>
        client.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = tools,
            maxToolCallsPerResponse = perResponse, maxToolCallsPerNode = perNode
        });

    /// <summary>The draft body carries inputSchemaJson and outputSchemaJson (ADR 0002) through to the agent version DTO unchanged; omitting them leaves a schema-less draft.</summary>
    [Fact]
    public async Task Draft_CarriesContractSchemas_AndSchemaLessDraftReadsNull()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        const string input = "{\"type\":\"object\",\"required\":[\"invoiceId\"]}";
        const string output = "{\"type\":\"object\",\"properties\":{\"total\":{\"type\":\"number\"}}}";

        var typedId = await CreateAgentAsync(admin);
        var save = await admin.PutAsJsonAsync($"/api/v1/agents/{typedId}/draft", new
        {
            systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000,
            toolVersionIds = Array.Empty<Guid>(), inputSchemaJson = input, outputSchemaJson = output
        });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        var versionId = (await JsonAsync(save)).GetProperty("agentVersionId").GetGuid();
        var version = await JsonAsync(await admin.GetAsync($"/api/v1/agents/versions/{versionId}"));
        Assert.Equal(input, version.GetProperty("inputSchemaJson").GetString());
        Assert.Equal(output, version.GetProperty("outputSchemaJson").GetString());

        var plainId = await CreateAgentAsync(admin);
        var plainSave = await SaveDraftAsync(admin, plainId, null, null);
        Assert.Equal(HttpStatusCode.OK, plainSave.StatusCode);
        var plainVersionId = (await JsonAsync(plainSave)).GetProperty("agentVersionId").GetGuid();
        var plain = await JsonAsync(await admin.GetAsync($"/api/v1/agents/versions/{plainVersionId}"));
        Assert.Equal(JsonValueKind.Null, plain.GetProperty("inputSchemaJson").ValueKind);
        Assert.Equal(JsonValueKind.Null, plain.GetProperty("outputSchemaJson").ValueKind);
    }

    /// <summary>With nothing set the settings read as the platform default; the admin can set, read back and replace them.</summary>
    [Fact]
    public async Task Settings_DefaultThenSetThenRead_ForAnAdmin()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");

        var before = await JsonAsync(await admin.GetAsync("/api/v1/agents/settings"));
        Assert.True(before.GetProperty("isPlatformDefault").GetBoolean());
        Assert.Equal(8, before.GetProperty("maxToolCallsPerResponse").GetInt32());
        Assert.Equal(32, before.GetProperty("maxToolCallsPerNode").GetInt32());

        var put = await admin.PutAsJsonAsync("/api/v1/agents/settings", new { maxToolCallsPerResponse = 16, maxToolCallsPerNode = 100 });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var after = await JsonAsync(await admin.GetAsync("/api/v1/agents/settings"));
        Assert.False(after.GetProperty("isPlatformDefault").GetBoolean());
        Assert.Equal(16, after.GetProperty("maxToolCallsPerResponse").GetInt32());
        Assert.Equal(100, after.GetProperty("maxToolCallsPerNode").GetInt32());
        Assert.Equal(tenant.Users["Admin"], after.GetProperty("updatedByUserId").GetGuid());
        Assert.Equal(8, after.GetProperty("platformDefaultMaxToolCallsPerResponse").GetInt32());
    }

    /// <summary>Roles that hold agents.manage but are not tenant administrators (Project Owner, Author) are refused with 403 and nothing is stored.</summary>
    [Theory]
    [InlineData("Project Owner")]
    [InlineData("Author")]
    [InlineData("Approver")]
    [InlineData("Viewer")]
    public async Task Settings_NonAdministrators_AreRefused_AndNothingIsStored(string persona)
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var client = await tenant.ClientAsync(_factory, persona);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/v1/agents/settings")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync("/api/v1/agents/settings", new { maxToolCallsPerResponse = 2, maxToolCallsPerNode = 3 })).StatusCode);

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.TenantAgentSettings WHERE TenantId = @T", ("@T", tenant.TenantId)));
    }

    /// <summary>Out-of-range values are 400 and leave the stored settings untouched.</summary>
    [Theory]
    [InlineData(0, 10)]
    [InlineData(65, 100)]
    [InlineData(5, 1001)]
    [InlineData(10, 5)]
    public async Task Settings_InvalidValues_Are400(int perResponse, int perNode)
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");

        var response = await admin.PutAsJsonAsync("/api/v1/agents/settings", new { maxToolCallsPerResponse = perResponse, maxToolCallsPerNode = perNode });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.TenantAgentSettings WHERE TenantId = @T", ("@T", tenant.TenantId)));
    }

    /// <summary>The tenant is always the token's: a tenant id in the body or query is ignored, and another tenant's setting is invisible.</summary>
    [Fact]
    public async Task Settings_TenantComesFromTheToken_NeverFromTheRequest()
    {
        await using var held = await HeldTenants.AcquireAsync(withOther: true);
        var tenantA = held.Tenant;
        var tenantB = held.Other!;
        using var adminA = await tenantA.ClientAsync(_factory, "Admin");
        using var adminB = await tenantB.ClientAsync(_factory, "Admin");

        var put = await adminA.PutAsJsonAsync(
            $"/api/v1/agents/settings?tenantId={tenantB.TenantId}",
            new { maxToolCallsPerResponse = 3, maxToolCallsPerNode = 9, tenantId = tenantB.TenantId });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.TenantAgentSettings WHERE TenantId = @T", ("@T", tenantA.TenantId)));
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.TenantAgentSettings WHERE TenantId = @T", ("@T", tenantB.TenantId)));
        Assert.True((await JsonAsync(await adminB.GetAsync("/api/v1/agents/settings"))).GetProperty("isPlatformDefault").GetBoolean());
    }

    /// <summary>Caps in the draft body are stored and returned on the version GET and on the agent detail; omitted caps return the defaults.</summary>
    [Fact]
    public async Task DraftCaps_AreStored_AndReturnedOnVersionAndDetail()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        await admin.PutAsJsonAsync("/api/v1/agents/settings", new { maxToolCallsPerResponse = 20, maxToolCallsPerNode = 200 });
        var agentId = await CreateAgentAsync(admin);

        var withCaps = await SaveDraftAsync(admin, agentId, 12, 120);
        var versionId = (await JsonAsync(withCaps)).GetProperty("agentVersionId").GetGuid();
        var version = await JsonAsync(await admin.GetAsync($"/api/v1/agents/versions/{versionId}"));
        Assert.Equal(12, version.GetProperty("maxToolCallsPerResponse").GetInt32());
        Assert.Equal(120, version.GetProperty("maxToolCallsPerNode").GetInt32());

        var detail = await JsonAsync(await admin.GetAsync($"/api/v1/agents/{agentId}"));
        Assert.Equal(12, detail.GetProperty("versions")[0].GetProperty("maxToolCallsPerResponse").GetInt32());

        await SaveDraftAsync(admin, agentId, null, null);
        var defaults = await JsonAsync(await admin.GetAsync($"/api/v1/agents/versions/{versionId}"));
        Assert.Equal(8, defaults.GetProperty("maxToolCallsPerResponse").GetInt32());
        Assert.Equal(32, defaults.GetProperty("maxToolCallsPerNode").GetInt32());
    }

    /// <summary>Caps above the tenant maximum, or out of range, are 400; the draft is not created.</summary>
    [Theory]
    [InlineData(9, 32)]
    [InlineData(8, 33)]
    [InlineData(0, 8)]
    [InlineData(65, 100)]
    public async Task DraftCaps_AboveTheTenantMaximumOrOutOfRange_Are400(int perResponse, int perNode)
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var agentId = await CreateAgentAsync(admin);

        var response = await SaveDraftAsync(admin, agentId, perResponse, perNode);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentId = @A", ("@A", agentId)));
    }

    /// <summary>Archive is 204 and idempotent, hides the tool from the list, and a second tenant's admin gets 404 for it.</summary>
    [Fact]
    public async Task ArchiveTool_Is204_Idempotent_AndForeignIs404()
    {
        await using var held = await HeldTenants.AcquireAsync(withOther: true);
        var tenant = held.Tenant;
        var stranger = held.Other!;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var strangerAdmin = await stranger.ClientAsync(_factory, "Admin");
        var (toolId, _) = await PublishedToolAsync(admin);

        Assert.Equal(HttpStatusCode.NotFound, (await strangerAdmin.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/v1/tools/{Guid.NewGuid()}/archive", null)).StatusCode);

        var list = (await JsonAsync(await admin.GetAsync("/api/v1/tools"))).GetProperty("items");
        Assert.DoesNotContain(list.EnumerateArray(), t => t.GetProperty("toolId").GetGuid() == toolId);
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.Tools WHERE ToolId = @T AND ArchivedAt IS NOT NULL", ("@T", toolId)));
    }

    /// <summary>An archived tool's published version cannot be added to an agent draft (400).</summary>
    [Fact]
    public async Task ArchivedTool_CannotBeAddedToAnAgentDraft()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var (toolId, versionId) = await PublishedToolAsync(admin);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/tools/{toolId}/archive", null)).StatusCode);
        var agentId = await CreateAgentAsync(admin);

        var response = await SaveDraftAsync(admin, agentId, null, null, versionId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("archived", await response.Content.ReadAsStringAsync());
    }
}
