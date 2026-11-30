// File: AgentCatalogHttpFlowTests.cs
// End-to-end behavior of the Agent Catalog over HTTP, against the real Gateway host, real tokens, real
// personas and real SQL Server:
//   * the golden path: a tool is created, drafted and published, an agent pins it, and is published;
//   * maker-checker over HTTP: an Author's draft with a Write tool is refused for its own author
//     (409), and published by an Approver (204); the Author, lacking agents.publish, is refused (403);
//   * editing a published version creates version 2 and leaves version 1 unchanged;
//   * cross-tenant probes return the SAME 404 as a missing record, for every read and write route;
//   * invalid input is 400, a duplicate tool name is 409, and a secret in a tool's config is refused
//     with 400 without echoing the value and without persisting anything;
//   * responses for tools carry only a credential pointer, never a secret;
//   * publish what was reviewed (build-agent-catalog-hardening): GET of a version returns its ETag and
//     a rowVersion field; both publish routes need it as If-Match (missing 428, malformed 400, stale
//     409 with the draft left unpublished); an Admin who authored a writing tool cannot publish it
//     (409) and a different Approver can (204); the Author persona cannot publish a tool (403).
// Queue step 16: every test holds the fixed Test Settings tenant (and Test Isolation as the stranger tenant) through HeldTenants (the catalog is tenant-wide state and the tests need an Author, an Approver
// and an Admin who are different people). Tool, agent and project names carry the "tst-" prefix (published versions are immutable and stay behind), so the lists are read page by page and every audit
// query is scoped to the test's own ids, not to the tenant.

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>HTTP-level Agent Catalog behavior - see this file's own header.</summary>
public sealed class AgentCatalogHttpFlowTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>
{
    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public AgentCatalogHttpFlowTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>A unique, valid tool-name-shaped string so parallel tests never collide on the tenant-unique name.</summary>
    private static string UniqueName() => FixedTestData.UniqueName("t");

    /// <summary>Reads a response body as a JSON element.</summary>
    /// <param name="response">The HTTP response.</param>
    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    /// <summary>Reads a version's ETag over HTTP, then publishes it with that token as If-Match, the way the Console does.</summary>
    /// <param name="client">The publisher's authenticated client.</param>
    /// <param name="kind">"agents" or "tools".</param>
    /// <param name="versionId">The version to publish.</param>
    /// <returns>The publish response.</returns>
    /// <remarks>
    /// Steps:
    /// 1. GET the version and take its ETag header (the same value is the rowVersion body field).
    /// 2. POST the publish with If-Match set to that ETag.
    /// </remarks>
    private static async Task<HttpResponseMessage> PublishAsync(HttpClient client, string kind, Guid versionId)
    {
        var read = await client.GetAsync($"/api/v1/{kind}/versions/{versionId}");
        var etag = read.Headers.ETag?.Tag ?? "\"0000000000000000\"";
        return await PublishWithAsync(client, kind, versionId, etag);
    }

    /// <summary>Publishes a version with an explicit If-Match value.</summary>
    /// <param name="client">The publisher's authenticated client.</param>
    /// <param name="kind">"agents" or "tools".</param>
    /// <param name="versionId">The version to publish.</param>
    /// <param name="ifMatch">The raw If-Match header value, or null to send none.</param>
    /// <returns>The publish response.</returns>
    private static async Task<HttpResponseMessage> PublishWithAsync(HttpClient client, string kind, Guid versionId, string? ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/{kind}/versions/{versionId}/publish");
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
    }

    /// <summary>Creates a tool and a draft version over HTTP, optionally publishing it.</summary>
    /// <param name="client">An authenticated client (the author).</param>
    /// <param name="write">True for a Write tool, false for ReadOnly.</param>
    /// <param name="scope">Credential scope name, or null for none.</param>
    /// <param name="publish">True to publish the version.</param>
    /// <param name="publisher">Who publishes; defaults to <paramref name="client"/>, which only an Admin may do and only for a read-only tool with no credential scope.</param>
    /// <returns>The tool version id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. POST the tool; 2. PUT its draft; 3. when asked, publish with the version's ETag and expect 204.
    /// </remarks>
    private static async Task<Guid> CreateToolVersionAsync(HttpClient client, bool write, string? scope, bool publish, HttpClient? publisher = null)
    {
        var tool = await client.PostAsJsonAsync("/api/v1/tools", new { name = UniqueName(), description = "d" });
        Assert.Equal(HttpStatusCode.Created, tool.StatusCode);
        var toolId = (await JsonAsync(tool)).GetProperty("toolId").GetGuid();
        var draft = await client.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new
        {
            connectorType = "HttpApi",
            operationConfigJson = "{\"url\":\"https://example.test\"}",
            inputSchemaJson = "{\"type\":\"object\"}",
            sideEffect = write ? "Write" : "ReadOnly",
            credentialTargetType = scope is null ? null : "HttpApi",
            credentialScopeName = scope,
        });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        var versionId = (await JsonAsync(draft)).GetProperty("toolVersionId").GetGuid();
        if (publish)
        {
            Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(publisher ?? client, "tools", versionId)).StatusCode);
        }

        return versionId;
    }

    /// <summary>Creates an agent and saves a draft version pinning the given tool versions, all over HTTP.</summary>
    /// <param name="client">An authenticated client.</param>
    /// <param name="toolVersions">Tool version ids to pin.</param>
    /// <returns>The agent id and draft version id.</returns>
    private static async Task<(Guid AgentId, Guid VersionId)> CreateAgentDraftAsync(HttpClient client, params Guid[] toolVersions)
    {
        var agent = await client.PostAsJsonAsync("/api/v1/agents", new { name = FixedTestData.UniqueName("agent"), description = "d" });
        Assert.Equal(HttpStatusCode.Created, agent.StatusCode);
        var agentId = (await JsonAsync(agent)).GetProperty("agentId").GetGuid();
        var draft = await client.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "You help.",
            modelAlias = "standard",
            maxIterations = 5,
            maxContextTokens = 4000,
            toolVersionIds = toolVersions,
        });
        Assert.Equal(HttpStatusCode.OK, draft.StatusCode);
        return (agentId, (await JsonAsync(draft)).GetProperty("agentVersionId").GetGuid());
    }

    /// <summary>Tool and agent: create, draft, publish, read back; edit creates version 2 and version 1 is unchanged.</summary>
    [Fact]
    public async Task GoldenPath_ToolThenAgent_PublishAndEdit()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var toolVersion = await CreateToolVersionAsync(admin, write: false, scope: null, publish: true);
        var (agentId, v1) = await CreateAgentDraftAsync(admin, toolVersion);

        Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(admin, "agents", v1)).StatusCode);

        var published = await JsonAsync(await admin.GetAsync($"/api/v1/agents/versions/{v1}"));
        Assert.Equal(1, published.GetProperty("versionNumber").GetInt32());
        Assert.Equal(toolVersion, published.GetProperty("toolVersionIds")[0].GetGuid());

        var edit = await admin.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "Changed.", modelAlias = (string?)null, maxIterations = 6, maxContextTokens = 4001, toolVersionIds = new[] { toolVersion },
        });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        var v2 = (await JsonAsync(edit)).GetProperty("agentVersionId").GetGuid();
        Assert.NotEqual(v1, v2);

        var detail = await JsonAsync(await admin.GetAsync($"/api/v1/agents/{agentId}"));
        Assert.Equal(2, detail.GetProperty("versions").GetArrayLength());
        var again = await JsonAsync(await admin.GetAsync($"/api/v1/agents/versions/{v1}"));
        Assert.Equal("You help.", again.GetProperty("systemInstructions").GetString());
        Assert.Equal("Published", again.GetProperty("status").GetString());

        var list = await HeldTenants.ListAllAsync(admin, "/api/v1/agents");
        Assert.Contains(list.EnumerateArray(), a => a.GetProperty("agentId").GetGuid() == agentId);
    }

    /// <summary>Maker-checker over HTTP: the author is refused (409), an Author lacks agents.publish (403), an Approver publishes (204).</summary>
    [Fact]
    public async Task MakerChecker_WriteTool_AuthorRefused_ApproverPublishes()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var author = await tenant.ClientAsync(_factory, "Author");
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var approver = await tenant.ClientAsync(_factory, "Approver");
        var writeTool = await CreateToolVersionAsync(author, write: true, scope: "crm-write", publish: true, publisher: approver);
        var (_, version) = await CreateAgentDraftAsync(author, writeTool);

        Assert.Equal(HttpStatusCode.Forbidden, (await PublishAsync(author, "agents", version)).StatusCode);

        // The Admin edits the draft, so the Admin becomes its author and is refused as publisher too.
        var agentId = (await JsonAsync(await author.GetAsync($"/api/v1/agents/versions/{version}"))).GetProperty("agentId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "Admin edit.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = new[] { writeTool },
        })).StatusCode);
        var refused = await PublishAsync(admin, "agents", version);
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("Draft", (await JsonAsync(await admin.GetAsync($"/api/v1/agents/versions/{version}"))).GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(approver, "agents", version)).StatusCode);
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentVersionId = @V AND Status = 'Published' AND PublishedBy <> AuthoredBy;", ("@V", version)));
    }

    /// <summary>A read-only, no-credential agent may be published by its own author (an Admin holds agents.publish).</summary>
    [Fact]
    public async Task ReadOnlyAgent_AdminSelfPublishes()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var tool = await CreateToolVersionAsync(admin, write: false, scope: null, publish: true);
        var (_, version) = await CreateAgentDraftAsync(admin, tool);

        Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(admin, "agents", version)).StatusCode);
    }

    /// <summary>GET of an agent version and of a tool version returns its ETag and the same value as a rowVersion field.</summary>
    [Fact]
    public async Task GetVersion_ReturnsAnETag_MatchingTheRowVersionField()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        // A Draft tool version for its own ETag, and a separate Published one for the agent to pin
        // (an agent draft may only pin Published tool versions).
        var toolVersion = await CreateToolVersionAsync(admin, write: false, scope: null, publish: false);
        var pinnedTool = await CreateToolVersionAsync(admin, write: false, scope: null, publish: true);
        var (_, agentVersion) = await CreateAgentDraftAsync(admin, pinnedTool);

        foreach (var (kind, id) in new[] { ("agents", agentVersion), ("tools", toolVersion) })
        {
            var response = await admin.GetAsync($"/api/v1/{kind}/versions/{id}");
            var body = await JsonAsync(response);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var token = body.GetProperty("rowVersion").GetString();
            Assert.Matches("^[0-9A-F]{16}$", token);
            Assert.Equal("\"" + token + "\"", response.Headers.ETag!.Tag);
            Assert.False(response.Headers.ETag.IsWeak);
        }
    }

    /// <summary>Both publish routes: no If-Match is 428, a malformed one is 400, a stale one is 409; the drafts stay unpublished each time.</summary>
    /// <remarks>
    /// Steps:
    /// 1. An Author saves a tool draft and an agent draft; an Approver reads their ETags (the review).
    /// 2. Publishes with no header, with "*", with a weak validator and with a short value are refused (428, 400, 400, 400).
    /// 3. The Author saves each draft again, so the reviewed ETags are stale; publishing with them is 409.
    /// 4. Every version is still a Draft, then publishing with the current ETags succeeds (204).
    /// </remarks>
    [Fact]
    public async Task Publish_IfMatch_Missing428_Malformed400_Stale409_DraftLeftUnpublished_ThenCurrentSucceeds()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var author = await tenant.ClientAsync(_factory, "Author");
        using var approver = await tenant.ClientAsync(_factory, "Approver");
        var toolVersion = await CreateToolVersionAsync(author, write: false, scope: null, publish: false);
        var (agentId, agentVersion) = await CreateAgentDraftAsync(author);
        var toolId = (await JsonAsync(await approver.GetAsync($"/api/v1/tools/versions/{toolVersion}"))).GetProperty("toolId").GetGuid();
        var reviewedTool = (await approver.GetAsync($"/api/v1/tools/versions/{toolVersion}")).Headers.ETag!.Tag;
        var reviewedAgent = (await approver.GetAsync($"/api/v1/agents/versions/{agentVersion}")).Headers.ETag!.Tag;

        foreach (var (kind, id) in new[] { ("tools", toolVersion), ("agents", agentVersion) })
        {
            Assert.Equal((HttpStatusCode)428, (await PublishWithAsync(approver, kind, id, null)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PublishWithAsync(approver, kind, id, "*")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PublishWithAsync(approver, kind, id, "W/\"0000000000000001\"")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await PublishWithAsync(approver, kind, id, "\"123\"")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await author.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new
        {
            connectorType = "HttpApi", operationConfigJson = "{\"url\":\"https://after-review.test\"}", inputSchemaJson = "{\"type\":\"object\"}", sideEffect = "ReadOnly",
        })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await author.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "Changed after review.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = Array.Empty<Guid>(),
        })).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await PublishWithAsync(approver, "tools", toolVersion, reviewedTool)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PublishWithAsync(approver, "agents", agentVersion, reviewedAgent)).StatusCode);

        Assert.Equal("Draft", (await JsonAsync(await approver.GetAsync($"/api/v1/tools/versions/{toolVersion}"))).GetProperty("status").GetString());
        Assert.Equal("Draft", (await JsonAsync(await approver.GetAsync($"/api/v1/agents/versions/{agentVersion}"))).GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(approver, "tools", toolVersion)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(approver, "agents", agentVersion)).StatusCode);
    }

    /// <summary>Tool maker-checker over HTTP: an Admin who authored a writing tool is refused (409) even with the right ETag; an Approver publishes (204); the Author persona has no tools.publish (403).</summary>
    [Fact]
    public async Task ToolMakerChecker_AdminAuthorRefused_ApproverPublishes_AuthorPersonaForbidden()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var author = await tenant.ClientAsync(_factory, "Author");
        using var approver = await tenant.ClientAsync(_factory, "Approver");
        var version = await CreateToolVersionAsync(admin, write: true, scope: null, publish: false);

        Assert.Equal(HttpStatusCode.Conflict, (await PublishAsync(admin, "tools", version)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PublishAsync(author, "tools", version)).StatusCode);
        Assert.Equal("Draft", (await JsonAsync(await admin.GetAsync($"/api/v1/tools/versions/{version}"))).GetProperty("status").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(approver, "tools", version)).StatusCode);
        var published = await JsonAsync(await admin.GetAsync($"/api/v1/tools/versions/{version}"));
        Assert.Equal("Published", published.GetProperty("status").GetString());
        Assert.False(string.IsNullOrEmpty(published.GetProperty("toolName").GetString()));

        // build-platform-audit (T2): the maker-checker refusal is one Denied row with MAKER_CHECKER, the checker's publish one Granted row, both for this version;
        // the Author persona's 403 is decided by the route policy and audited as access.authorization.denied, not as a publish.
        var rows = await AuditRows.QueryAsync("EventType = 'catalog.tool.published' AND TenantId = @t AND Attributes LIKE @v", ("@t", tenant.TenantId), ("@v", $"%{version}%"));
        Assert.Equal(new[] { ("Denied", (string?)"MAKER_CHECKER"), ("Granted", (string?)null) }, rows.Select(r => (r.Outcome, r.ReasonCode)).ToArray());
        Assert.All(rows, r => Assert.Contains(version.ToString(), r.Attributes, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Admin", rows[0].PersonaAtTime);
        Assert.Equal("Approver", rows[1].PersonaAtTime);
    }

    /// <summary>Another tenant's records answer exactly like missing ones on every route that takes an id.</summary>
    [Fact]
    public async Task CrossTenantProbes_Return_TheSame404_AsMissing()
    {
        await using var held = await HeldTenants.AcquireAsync(withOther: true);
        var owner = held.Tenant;
        var stranger = held.Other!;
        using var ownerAdmin = await owner.ClientAsync(_factory, "Admin");
        using var strangerAdmin = await stranger.ClientAsync(_factory, "Admin");
        var toolVersion = await CreateToolVersionAsync(ownerAdmin, write: false, scope: null, publish: true);
        var (agentId, versionId) = await CreateAgentDraftAsync(ownerAdmin, toolVersion);
        var toolId = (await JsonAsync(await ownerAdmin.GetAsync($"/api/v1/tools/versions/{toolVersion}"))).GetProperty("toolId").GetGuid();
        var missing = Guid.NewGuid();

        async Task<(HttpStatusCode Status, string Title)> Probe(Func<Guid, Guid, Guid, Task<HttpResponseMessage>> call, bool foreign)
        {
            var response = foreign ? await call(agentId, versionId, toolId) : await call(missing, missing, missing);
            var body = await JsonAsync(response);
            return (response.StatusCode, body.GetProperty("title").GetString()!);
        }

        var calls = new List<Func<Guid, Guid, Guid, Task<HttpResponseMessage>>>
        {
            (a, v, t) => strangerAdmin.GetAsync($"/api/v1/agents/{a}"),
            (a, v, t) => strangerAdmin.GetAsync($"/api/v1/agents/versions/{v}"),
            (a, v, t) => strangerAdmin.GetAsync($"/api/v1/tools/{t}"),
            (a, v, t) => strangerAdmin.PutAsJsonAsync($"/api/v1/agents/{a}/draft", new { systemInstructions = "x", maxIterations = 1, maxContextTokens = 1 }),
            (a, v, t) => PublishWithAsync(strangerAdmin, "agents", v, "\"0000000000000001\""),
            (a, v, t) => strangerAdmin.PostAsync($"/api/v1/agents/{a}/archive", null),
            (a, v, t) => strangerAdmin.PatchAsJsonAsync($"/api/v1/agents/{a}", new { name = "stolen" }),
            (a, v, t) => strangerAdmin.PutAsJsonAsync($"/api/v1/tools/{t}/draft", new { connectorType = "HttpApi", operationConfigJson = "{}", inputSchemaJson = "{}", sideEffect = "ReadOnly" }),
            // A real foreign TOOL VERSION id (not the tool id); the missing probe passes a random id in the same slot.
            (a, v, t) => PublishWithAsync(strangerAdmin, "tools", t == missing ? missing : toolVersion, "\"0000000000000001\""),
            (a, v, t) => strangerAdmin.GetAsync($"/api/v1/tools/versions/{(t == missing ? missing : toolVersion)}"),
            (a, v, t) => strangerAdmin.GetAsync($"/api/v1/agents?projectId={a}"),
        };

        foreach (var call in calls)
        {
            var foreign = await Probe(call, foreign: true);
            var absent = await Probe(call, foreign: false);
            Assert.Equal(HttpStatusCode.NotFound, foreign.Status);
            Assert.Equal(absent, foreign);
        }

        var stillThere = await ownerAdmin.GetAsync($"/api/v1/agents/versions/{versionId}");
        Assert.Equal(HttpStatusCode.OK, stillThere.StatusCode);
        // The stranger's tenant is held too, but it keeps the published rows earlier tests left, so "sees nothing" is "sees none of the owner's rows".
        var strangerAgents = await HeldTenants.ListAllAsync(strangerAdmin, "/api/v1/agents");
        var strangerTools = await HeldTenants.ListAllAsync(strangerAdmin, "/api/v1/tools");
        Assert.DoesNotContain(strangerAgents.EnumerateArray(), a => a.GetProperty("agentId").GetGuid() == agentId);
        Assert.DoesNotContain(strangerTools.EnumerateArray(), t => t.GetProperty("toolId").GetGuid() == toolId);
    }

    /// <summary>A pinned tool version from another tenant is refused at draft time (400), exactly like a nonexistent one.</summary>
    [Fact]
    public async Task Draft_WithForeignOrMissingToolVersion_Is400()
    {
        await using var held = await HeldTenants.AcquireAsync(withOther: true);
        var owner = held.Tenant;
        var stranger = held.Other!;
        using var ownerAdmin = await owner.ClientAsync(_factory, "Admin");
        using var strangerAdmin = await stranger.ClientAsync(_factory, "Admin");
        var foreignToolVersion = await CreateToolVersionAsync(ownerAdmin, write: false, scope: null, publish: true);
        var agent = await strangerAdmin.PostAsJsonAsync("/api/v1/agents", new { name = "mine" });
        var agentId = (await JsonAsync(agent)).GetProperty("agentId").GetGuid();

        foreach (var toolVersionId in new[] { foreignToolVersion, Guid.NewGuid() })
        {
            var draft = await strangerAdmin.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
            {
                systemInstructions = "x", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = new[] { toolVersionId },
            });
            Assert.Equal(HttpStatusCode.BadRequest, draft.StatusCode);
        }
    }

    /// <summary>Bad input is 400; a duplicate tool name is 409; an unknown connector type is 400; none of it persists a version.</summary>
    [Fact]
    public async Task InvalidInput_Is400_AndDuplicateName_Is409()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var name = UniqueName();
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/v1/tools", new { name, description = "d" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/v1/tools", new { name, description = "d" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/tools", new { name = "has space", description = "d" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsJsonAsync("/api/v1/agents", new { name = "" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsJsonAsync("/api/v1/agents", new { name = "x", projectId = Guid.NewGuid() })).StatusCode);

        var toolId = (await JsonAsync(await admin.PostAsJsonAsync("/api/v1/tools", new { name = UniqueName(), description = "d" }))).GetProperty("toolId").GetGuid();
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new
        {
            connectorType = "NoSuchConnector", operationConfigJson = "{}", inputSchemaJson = "{}", sideEffect = "ReadOnly",
        })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new
        {
            connectorType = "HttpApi", operationConfigJson = "{}", inputSchemaJson = "{}", sideEffect = "Maybe",
        })).StatusCode);

        var (agentId, _) = await CreateAgentDraftAsync(admin);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "x", modelAlias = "not-an-alias", maxIterations = 5, maxContextTokens = 4000,
        })).StatusCode);

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T", ("@T", toolId)));
    }

    /// <summary>A secret in a tool's operation config is refused with 400, never echoed, never persisted; stored tools expose only a credential pointer.</summary>
    [Fact]
    public async Task ToolWithSecret_Is400_NotEchoed_NotPersisted_AndResponsesCarryOnlyAPointer()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var toolId = (await JsonAsync(await admin.PostAsJsonAsync("/api/v1/tools", new { name = UniqueName(), description = "d" }))).GetProperty("toolId").GetGuid();

        var refused = await admin.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new
        {
            connectorType = "HttpApi", operationConfigJson = "{\"apiKey\":\"sk-live-424242\"}", inputSchemaJson = "{}", sideEffect = "ReadOnly",
        });
        var text = await refused.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.DoesNotContain("sk-live-424242", text);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T", ("@T", toolId)));

        using var checker = await tenant.ClientAsync(_factory, "Approver");
        var version = await CreateToolVersionAsync(admin, write: true, scope: "crm-write", publish: true, publisher: checker);
        var detailText = (await HeldTenants.ListAllAsync(admin, "/api/v1/tools")).GetRawText();
        Assert.DoesNotContain("secret", detailText, StringComparison.OrdinalIgnoreCase);
        var latestTool = (await JsonAsync(await admin.GetAsync($"/api/v1/tools/versions/{version}"))).GetProperty("toolId").GetGuid();
        var detail = await JsonAsync(await admin.GetAsync($"/api/v1/tools/{latestTool}"));
        var first = detail.GetProperty("versions")[0];
        Assert.Equal("crm-write", first.GetProperty("credentialScopeName").GetString());
        Assert.Equal("HttpApi", first.GetProperty("credentialTargetType").GetString());
    }

    /// <summary>A secret in InputSchemaJson, and a secret inside a property NAME, are refused with 400 and neither the value nor the full key is echoed.</summary>
    [Fact]
    public async Task ToolSchemaSecret_AndSecretKeyName_Are400_AndTheKeyIsMasked()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var toolId = (await JsonAsync(await admin.PostAsJsonAsync("/api/v1/tools", new { name = UniqueName(), description = "d" }))).GetProperty("toolId").GetGuid();

        var valueInSchema = await admin.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new
        {
            connectorType = "HttpApi", operationConfigJson = "{}", inputSchemaJson = "{\"default\":\"Bearer abc123def456\"}", sideEffect = "ReadOnly",
        });
        var keyWithSecret = await admin.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new
        {
            connectorType = "HttpApi", operationConfigJson = "{\"myprivatekey_ZXCVBN987654\":1}", inputSchemaJson = "{}", sideEffect = "ReadOnly",
        });

        var valueText = await valueInSchema.Content.ReadAsStringAsync();
        var keyText = await keyWithSecret.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, valueInSchema.StatusCode);
        Assert.Contains("InputSchemaJson", valueText);
        Assert.DoesNotContain("abc123def456", valueText);
        Assert.Equal(HttpStatusCode.BadRequest, keyWithSecret.StatusCode);
        Assert.DoesNotContain("ZXCVBN987654", keyText);
        Assert.Contains("myp", keyText);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolId = @T", ("@T", toolId)));
    }

    /// <summary>
    /// Agent contracts (ADR 0002): a draft with good input and output schemas saves and reads back; a remote $ref, an unsupported keyword, a secret and a non-object input
    /// root are each 400 with code AGENT_SCHEMA_INVALID and an errors list of code, masked path and message, and nothing is stored.
    /// </summary>
    [Fact]
    public async Task AgentContractSchemas_AreValidatedAtSave_WithTheCodedShape()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var agent = await admin.PostAsJsonAsync("/api/v1/agents", new { name = FixedTestData.UniqueName("agent"), description = "d" });
        var agentId = (await JsonAsync(agent)).GetProperty("agentId").GetGuid();
        async Task<HttpResponseMessage> Save(string? input, string? output) => await admin.PutAsJsonAsync($"/api/v1/agents/{agentId}/draft", new
        {
            systemInstructions = "You help.", modelAlias = "standard", maxIterations = 5, maxContextTokens = 4000, toolVersionIds = Array.Empty<Guid>(),
            inputSchemaJson = input, outputSchemaJson = output,
        });

        var good = await Save("{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\"}},\"required\":[\"text\"]}", "{\"type\":\"object\",\"properties\":{\"total\":{\"type\":\"number\"}}}");
        Assert.Equal(HttpStatusCode.OK, good.StatusCode);
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentId = @A AND InputSchemaJson LIKE '%\"text\"%' AND OutputSchemaJson LIKE '%total%'", ("@A", agentId)));

        foreach (var (input, output, expectedPath) in new[]
        {
            ("{\"type\":\"object\",\"properties\":{\"a\":{\"$ref\":\"https://evil.example/s.json\"}}}", (string?)null, "InputSchemaJson.properties.a.$ref"),
            ("{\"type\":\"object\"}", "{\"patternProperties\":{}}", "OutputSchemaJson.patternProperties"),
            ("{\"type\":\"object\",\"properties\":{\"password\":{\"type\":\"string\"}}}", null, "InputSchemaJson"),
            ("{\"type\":\"string\"}", null, "InputSchemaJson"),
        })
        {
            var response = await Save(input, output);
            var text = await response.Content.ReadAsStringAsync();
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using var body = JsonDocument.Parse(text);
            Assert.Equal("AGENT_SCHEMA_INVALID", body.RootElement.GetProperty("code").GetString());
            Assert.Contains(body.RootElement.GetProperty("errors").EnumerateArray(), e => e.GetProperty("path").GetString()!.StartsWith(expectedPath.Split('.')[0], StringComparison.Ordinal) && !string.IsNullOrEmpty(e.GetProperty("code").GetString()));
        }

        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM agents.AgentVersions WHERE AgentId = @A", ("@A", agentId)));
    }

    /// <summary>PATCH /api/v1/agents/{id}: renames and edits the description with the id unchanged, an empty body is a no-op, a blank name is 400,
    /// an archived agent is 409, a non-manager is 403, an agent in a project the caller cannot reach is the same 404 as a missing one, and
    /// each granted and denied attempt writes a catalog.agent.updated audit row.</summary>
    [Fact]
    public async Task UpdateAgent_RenamesAndEdits_WithRefusalsAndAudit()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var author = await tenant.ClientAsync(_factory, "Author");
        using var viewer = await tenant.ClientAsync(_factory, "Viewer");
        var (agentId, version) = await CreateAgentDraftAsync(admin);
        var newName = FixedTestData.UniqueName("renamed");

        var renamed = await admin.PatchAsJsonAsync($"/api/v1/agents/{agentId}", new { name = "  " + newName + "  ", description = "New description" });
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var detail = await JsonAsync(renamed);
        Assert.Equal(agentId, detail.GetProperty("agent").GetProperty("agentId").GetGuid());
        Assert.Equal(newName, detail.GetProperty("agent").GetProperty("name").GetString());
        Assert.Equal("New description", detail.GetProperty("agent").GetProperty("description").GetString());
        Assert.Equal(version, detail.GetProperty("versions")[0].GetProperty("agentVersionId").GetGuid());

        var noop = await admin.PatchAsJsonAsync($"/api/v1/agents/{agentId}", new { });
        Assert.Equal(HttpStatusCode.OK, noop.StatusCode);
        Assert.Equal(newName, (await JsonAsync(noop)).GetProperty("agent").GetProperty("name").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PatchAsJsonAsync($"/api/v1/agents/{agentId}", new { name = "   " })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PatchAsJsonAsync($"/api/v1/agents/{agentId}", new { name = "nope" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PatchAsJsonAsync($"/api/v1/agents/{Guid.NewGuid()}", new { name = "x" })).StatusCode);

        // An agent in a project the Author is not a member of is invisible to them: the same 404 as a missing agent.
        var project = await admin.PostAsJsonAsync("/api/v1/projects", new { name = FixedTestData.UniqueName("p"), description = (string?)null });
        Assert.Equal(HttpStatusCode.Created, project.StatusCode);
        var projectId = (await JsonAsync(project)).GetProperty("projectId").GetGuid();
        var scoped = await admin.PostAsJsonAsync("/api/v1/agents", new { projectId, name = "scoped" });
        Assert.Equal(HttpStatusCode.Created, scoped.StatusCode);
        var scopedId = (await JsonAsync(scoped)).GetProperty("agentId").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await author.PatchAsJsonAsync($"/api/v1/agents/{scopedId}", new { name = "x" })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/agents/{agentId}/archive", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PatchAsJsonAsync($"/api/v1/agents/{agentId}", new { name = "after archive" })).StatusCode);

        var rows = await AuditRows.QueryAsync("EventType = 'catalog.agent.updated' AND TenantId = @t AND Attributes LIKE @a", ("@t", tenant.TenantId), ("@a", $"%{agentId}%"));
        Assert.Contains(rows, r => r.Outcome == "Granted" && r.Attributes.Contains(agentId.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Contains(rows, r => r.Outcome == "Denied");
        Assert.All(rows, r => Assert.DoesNotContain(newName, r.AllText, StringComparison.Ordinal));
    }

    /// <summary>Archive removes the agent from the list but its published version stays readable by id.</summary>
    [Fact]
    public async Task Archive_HidesFromList_KeepsPublishedVersionReadable()
    {
        await using var held = await HeldTenants.AcquireAsync();
        var tenant = held.Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var (agentId, version) = await CreateAgentDraftAsync(admin);
        Assert.Equal(HttpStatusCode.NoContent, (await PublishAsync(admin, "agents", version)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/v1/agents/{agentId}/archive", null)).StatusCode);

        var list = await HeldTenants.ListAllAsync(admin, "/api/v1/agents");
        Assert.DoesNotContain(list.EnumerateArray(), a => a.GetProperty("agentId").GetGuid() == agentId);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/v1/agents/versions/{version}")).StatusCode);
    }
}
