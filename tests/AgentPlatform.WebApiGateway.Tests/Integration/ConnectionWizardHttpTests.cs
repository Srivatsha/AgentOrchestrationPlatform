// File: ConnectionWizardHttpTests.cs
// The connection wizard's authoring routes (build-connection-wizard part A2) over HTTP against the REAL Platform API host: real JWT validation, database personas, the real wizard,
// approval, import and draft tool services over the real SQL stores and triggers, and the shared audit component writing audit.AuditEvents. Proven here (the service-level proofs are
// in the AgentCatalog and AgentRunner suites):
//   * GET api/v1/connection-types: the REST contract the Console builds on (cards, groups, icon keys, available versus comingSoon, form schema, test, discover);
//   * the wizard save routes (201 with ids and the revision token; 400 CONNECTION_TYPE_NOT_AVAILABLE; 409 DEFINITION_NOT_OWNED for a legacy connection);
//   * the ONE approval over HTTP: submit 201, review view, approve 403 MAKER_CHECKER for the submitter and for a co-editor, 428 without If-Match, 409 SUBMISSION_STALE for the wrong
//     hashes, 204 for a second person; the legacy publish and activate routes answer 409 USE_CONNECTION_APPROVAL for owned objects; every decision is audited with the hashes;
//   * the credential line of the review names the connection's own destination (the real binding policy; no host list);
//   * the sample request and import by URL routes: 202 and the coded 400s (SAMPLE_URL_NOT_UNDER_BASE_URL, TEST_PATH_INVALID, IMPORT_URL_SIGNED, IMPORT_URL_INVALID), the job private to its
//     requester, accept 409 before the Runner finished, and the audit records carry the host only;
//   * draft tools from the Review step (409 CONNECTION_NOT_APPROVED before approval, 201 after, 404 for a project the caller cannot reach);
//   * QA-B01: the engine source is PINNED to a fixed set for the part A contract tests (REST registered, Relational not) so no test depends on what an earlier suite registered in the shared database;
//     the sql-server card is "available" once the Relational engine is registered (a pinned source, and the REAL SqlRegisteredEngineSource over registry rows this test inserts and removes) and "comingSoon" when it is not.
//     The Mailbox wizard test (build-email-intake) pins HttpApi plus Mailbox with the imap provider, so it also does not depend on what the shared database has registered.
//   * W16 PlatformApiNeverFetches: the Platform API host holds no HTTP client for the engine and none of the new services depends on one.
// Queue step 16: every test holds the fixed Test Settings tenant through HeldTenants (InitializeAsync and DisposeAsync; the one foreign-project test also takes Test Isolation, after Settings): the
// audit proofs read the tenant's trail from the time of the hold, the second and third Admin are fixed Settings users granted the Admin persona, and the connection, definition and scope names
// carry the "tst-" prefix (an approved connection and a published definition version are immutable and stay behind).

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The wizard's authoring routes over HTTP.</summary>
public sealed class ConnectionWizardHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IAsyncLifetime
{
    private const string Base = "https://api.example.test/v1";

    private readonly WebApplicationFactory<Program> _factory;
    private readonly PrincipalKindHttpTests.PlatformFactory _fixture;
    private HeldTenants _held = null!;
    private PersonaTenant _tenant = null!;

    /// <summary>A fixed set of registered engines (HttpApi always; Relational with the SqlServer provider, and Mailbox with the imap provider, on request).</summary>
    private sealed class PinnedEngines : IRegisteredEngineSource
    {
        private readonly bool _relational;
        private readonly bool _mailbox;
        private readonly bool _browser;

        /// <summary>Creates the source.</summary>
        /// <param name="relational">True registers Relational with the SqlServer provider.</param>
        /// <param name="mailbox">True registers Mailbox with the imap provider (what a Runner with EmailIntake:Enabled reports).</param>
        /// <param name="browser">True registers Browser with the playwright provider (what a Runner with the browser engine reports).</param>
        public PinnedEngines(bool relational, bool mailbox = false, bool browser = false)
        {
            _relational = relational;
            _mailbox = mailbox;
            _browser = browser;
        }

        /// <inheritdoc/>
        public Task<RegisteredEngines> GetAsync(CancellationToken cancellationToken)
        {
            var map = new Dictionary<string, IReadOnlySet<string>> { ["HttpApi"] = new HashSet<string> { "generic" } };
            if (_relational)
            {
                map["Relational"] = new HashSet<string> { "SqlServer" };
            }

            if (_mailbox)
            {
                map["Mailbox"] = new HashSet<string> { "imap" };
            }

            if (_browser)
            {
                map["Browser"] = new HashSet<string> { "playwright" };
            }

            return Task.FromResult(new RegisteredEngines(map));
        }
    }

    /// <summary>Replaces the host's engine source with a pinned one.</summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="relational">Whether the Relational engine is registered.</param>
    /// <param name="mailbox">Whether the Mailbox engine (imap) is registered.</param>
    /// <param name="browser">Whether the Browser engine (playwright) is registered.</param>
    private static void PinEngines(IServiceCollection services, bool relational, bool mailbox = false, bool browser = false)
    {
        services.RemoveAll<IRegisteredEngineSource>();
        services.AddScoped<IRegisteredEngineSource>(_ => new PinnedEngines(relational, mailbox, browser));
    }

    /// <summary>Creates the class over a host whose allow-list names the reserved test host.</summary>
    /// <param name="fixture">The real Platform API host.</param>
    public ConnectionWizardHttpTests(PrincipalKindHttpTests.PlatformFactory fixture)
    {
        _factory = fixture.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
            }));
            builder.ConfigureTestServices(services => PinEngines(services, relational: false)); // QA-B01: the part A contract does not depend on what the shared database has registered.
        });
        _fixture = fixture;
    }

    /// <summary>Seeds the tenant with one user per persona.</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync();
        _tenant = _held.Tenant;
    }

    /// <summary>Nothing to clean up: every row belongs to a throwaway tenant.</summary>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    /// <summary>A client of the real host signed in as the given user (dev token).</summary>
    /// <param name="userId">The user.</param>
    /// <param name="factory">The host to call (the class host when null).</param>
    private async Task<HttpClient> ClientForAsync(Guid userId, WebApplicationFactory<Program>? factory = null)
    {
        var client = (factory ?? _factory).CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId, _tenant.TenantId));
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client;
    }

    /// <summary>Two Admin clients of the tenant: the seeded one and a new second person.</summary>
    /// <param name="factory">The host to call (the class host when null).</param>
    private async Task<(HttpClient Maker, HttpClient Checker, Guid CheckerId)> AdminsAsync(WebApplicationFactory<Program>? factory = null)
    {
        var second = await _held.SecondAsync("Admin");
        return (await ClientForAsync(_tenant.Users["Admin"], factory), await ClientForAsync(second, factory), second);
    }

    /// <summary>Reads a response body as JSON.</summary>
    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    /// <summary>The stable "code" of a problem body, or empty.</summary>
    private static string Code(JsonElement problem) => problem.TryGetProperty("code", out var code) ? code.GetString()! : string.Empty;

    private static HttpRequestMessage WithIfMatch(HttpMethod method, string url, string? etag, object? body = null)
    {
        var request = new HttpRequestMessage(method, url);
        if (etag is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return request;
    }

    /// <summary>Wizard operations for the request body (GET reads with the given keys and paths).</summary>
    private static object[] Operations(params (string Key, string Path)[] ops) =>
        ops.Select(o => (object)new
        {
            key = o.Key, displayName = "Op " + o.Key, category = "Vendors", description = "Reads " + o.Key, method = "GET", path = o.Path, recordsPath = "",
            parameters = o.Path.Contains("{id}", StringComparison.Ordinal) ? new[] { new { name = "id", @in = "path", type = "string", required = true } } : null,
        }).ToArray();

    private async Task<(Guid ConnectionId, Guid RevisionId, Guid? VersionId, Guid DefinitionId)> CreateAsync(HttpClient client, string? scope = null, params (string Key, string Path)[] ops)
    {
        var response = await client.PostAsJsonAsync("/api/v1/connections/wizard", new
        {
            typeKey = "rest-api", name = FixedTestData.UniqueName("w"), description = "Wizard test", baseUrl = Base, credentialScopeName = scope,
            operations = Operations(ops.Length == 0 ? new[] { ("list_vendors", "/vendors") } : ops),
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        return (body.GetProperty("connectionId").GetGuid(), body.GetProperty("revisionId").GetGuid(), body.GetProperty("definitionVersionId").GetGuid(), body.GetProperty("definitionId").GetGuid());
    }

    /// <summary>Runs a scalar query on the test database.</summary>
    private static async Task<long> ScalarAsync(string sql, params (string Name, object Value)[] parameters) => await PersonaTenant.ScalarAsync(sql, parameters);

    /// <summary>Reads the tenant's audit records whose event type matches the pattern.</summary>
    private async Task<List<(string EventType, string Outcome, string? Reason, string Attributes)>> AuditAsync(Guid tenantId, string like)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT EventType, Outcome, ReasonCode, Attributes FROM audit.AuditEvents WHERE TenantId = @T AND OccurredAtUtc >= @Since AND EventType LIKE @L ORDER BY Sequence;";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@Since", _held.AuditSince);
        command.Parameters.AddWithValue("@L", like);
        var rows = new List<(string, string, string?, string)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetString(0), reader.GetValue(1).ToString()!, reader.IsDBNull(2) ? null : reader.GetString(2), reader.GetString(3)));
        }

        return rows;
    }

    /// <summary>Adds a unique HttpApi credential scope to the platform catalogue.</summary>
    private async Task<string> NewScopeAsync()
    {
        var scope = FixedTestData.UniqueName("w");
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'HttpApi', @S);";
        command.Parameters.AddWithValue("@S", scope);
        await command.ExecuteNonQueryAsync();
        return scope;
    }

    /// <summary>The REST contract of the Type step: nine cards in three groups with icon keys; only REST is available and carries a form schema (no secret field), a test behaviour and discover options; the others are comingSoon. Everyone who can see agents may read it; no token is 401.</summary>
    [Fact]
    public async Task ConnectionTypes_Contract()
    {
        using var viewer = await ClientForAsync(_tenant.Users["Viewer"]);
        using var anonymous = _factory.CreateClient();

        var cards = (await JsonAsync(await viewer.GetAsync("/api/v1/connection-types"))).EnumerateArray().ToList();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/connection-types")).StatusCode);
        Assert.Equal(new[] { "sql-server", "postgresql", "oracle", "mongodb", "amazon-s3", "azure-blob", "upload-file", "rest-api", "mcp", "browser", "mailbox" }, cards.Select(c => c.GetProperty("typeKey").GetString()).ToArray()); // build-email-intake: the mailbox card (coming soon until the Mailbox engine is registered)
        Assert.All(cards, c => Assert.False(string.IsNullOrEmpty(c.GetProperty("iconKey").GetString())));
        var rest = cards.Single(c => c.GetProperty("typeKey").GetString() == "rest-api");
        Assert.Equal("available", rest.GetProperty("status").GetString());
        Assert.Equal("Services", rest.GetProperty("group").GetString());
        var fields = rest.GetProperty("formSchema").GetProperty("fields").EnumerateArray().ToList();
        Assert.Contains(fields, f => f.GetProperty("name").GetString() == "baseUrl" && f.GetProperty("type").GetString() == "url" && f.GetProperty("required").GetBoolean());
        Assert.Contains(fields, f => f.GetProperty("type").GetString() == "credential-scope");
        Assert.DoesNotContain(fields, f => f.GetProperty("name").GetString()!.Contains("password", StringComparison.OrdinalIgnoreCase) || f.GetProperty("name").GetString()!.Contains("secret", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(new[] { "sampleRequest", "importSpec", "manual" }, rest.GetProperty("discover").EnumerateArray().Select(d => d.GetProperty("key").GetString()).ToArray());
        Assert.Equal("testRequest", rest.GetProperty("test").GetProperty("kind").GetString());
        // build-email-intake: the mailbox card is "comingSoon" here because the pinned part A source registers no Mailbox engine (MailboxWizard_OverHttp pins one and sees it available).
        foreach (var soon in cards.Where(c => c.GetProperty("typeKey").GetString() is not "rest-api"))
        {
            Assert.Equal("comingSoon", soon.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, soon.GetProperty("formSchema").ValueKind);
        }
    }

    /// <summary>QA-B01: with the Relational engine registered (pinned source) the sql-server card is "available" with its form schema, engine Relational and provider SqlServer; without it (the pinned part A source) it is "comingSoon".</summary>
    [Fact]
    public async Task ConnectionTypes_SqlServerCard_AvailableOnlyWhenTheEngineIsRegistered()
    {
        using var withEngine = _fixture.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => PinEngines(services, relational: true)));
        var client = withEngine.CreateClient();
        var token = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(_tenant.Users["Viewer"], _tenant.TenantId));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await token.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken);
        using var viewer = await ClientForAsync(_tenant.Users["Viewer"]);

        var registered = (await JsonAsync(await client.GetAsync("/api/v1/connection-types"))).EnumerateArray().Single(c => c.GetProperty("typeKey").GetString() == "sql-server");
        var notRegistered = (await JsonAsync(await viewer.GetAsync("/api/v1/connection-types"))).EnumerateArray().Single(c => c.GetProperty("typeKey").GetString() == "sql-server");

        Assert.Equal("available", registered.GetProperty("status").GetString());
        Assert.Equal(("Relational", "SqlServer"), (registered.GetProperty("engine").GetString(), registered.GetProperty("provider").GetString()));
        Assert.NotEqual(JsonValueKind.Null, registered.GetProperty("formSchema").ValueKind);
        Assert.Equal("comingSoon", notRegistered.GetProperty("status").GetString());
    }

    /// <summary>QA-B01: over the REAL SqlRegisteredEngineSource, a platform-owned Relational connector with an Available operation (rows this test inserts and removes) makes the sql-server card "available" in the real host; without such a row the card is "comingSoon" for this test's own rows.</summary>
    [Fact]
    public async Task ConnectionTypes_SqlServerCard_RealEngineSource_ReportsRegisteredRelational()
    {
        var type = "WizQaRel" + Guid.NewGuid().ToString("N")[..10];
        using var real = _fixture.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
        {
        })));
        var client = real.CreateClient();
        var token = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(_tenant.Users["Viewer"], _tenant.TenantId));
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await token.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken);
        await using (var connection = new SqlConnection(TestSupport.ConnectionString))
        {
            await connection.OpenAsync();
            await using var insert = connection.CreateCommand();
            insert.CommandText = @"
INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source) VALUES (NEWID(), @T, N'Relational test row', N'1.0.0', N'Relational', N'Builtin');
INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source)
VALUES (@T, N'wiz_probe', N'Probe', N'Test', N'Test arrange row', N'{}', N'{}', N'Read', N'Normal', N'Available', N'1.0.0', 1, 1, N'Builtin');";
            insert.Parameters.AddWithValue("@T", type);
            await insert.ExecuteNonQueryAsync();
        }

        try
        {
            var card = (await JsonAsync(await client.GetAsync("/api/v1/connection-types"))).EnumerateArray().Single(c => c.GetProperty("typeKey").GetString() == "sql-server");
            Assert.Equal("available", card.GetProperty("status").GetString());
        }
        finally
        {
            await using var connection = new SqlConnection(TestSupport.ConnectionString);
            await connection.OpenAsync();
            await using var delete = connection.CreateCommand();
            delete.CommandText = "DELETE FROM connectors.ConnectorOperations WHERE ConnectorType = @T; DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType = @T;";
            delete.Parameters.AddWithValue("@T", type);
            await delete.ExecuteNonQueryAsync();
        }
    }

    /// <summary>The wizard save over HTTP: 201 with ids and the revision token; update 200; a coming-soon type is 400 CONNECTION_TYPE_NOT_AVAILABLE; a bad base URL is 400 CONNECTION_INVALID; a viewer is 403; a legacy connection is 409 DEFINITION_NOT_OWNED.</summary>
    [Fact]
    public async Task WizardSave_Contract()
    {
        var (maker, checker, _) = await AdminsAsync();
        using var viewer = await ClientForAsync(_tenant.Users["Viewer"]);
        var created = await CreateAsync(maker, "invoke", ("list_vendors", "/vendors"), ("get_vendor", "/vendors/{id}"));

        var update = await maker.PutAsJsonAsync($"/api/v1/connections/{created.ConnectionId}/wizard", new
        {
            typeKey = "rest-api", name = FixedTestData.UniqueName("renamed"), baseUrl = Base, credentialScopeName = "invoke", operations = Operations(("only_one", "/one")),
        });
        var soon = await maker.PostAsJsonAsync("/api/v1/connections/wizard", new { typeKey = "sql-server", name = "x", baseUrl = Base });
        var bad = await maker.PostAsJsonAsync("/api/v1/connections/wizard", new { typeKey = "rest-api", name = FixedTestData.UniqueName("bad"), baseUrl = "https://169.254.169.254/v1", operations = Operations(("a", "/a")) }); // a fixed protection (metadata address), not a list
        var denied = await viewer.PostAsJsonAsync("/api/v1/connections/wizard", new { typeKey = "rest-api", name = "v", baseUrl = Base });

        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var body = await JsonAsync(update);
        Assert.Equal((created.ConnectionId, created.RevisionId, false), (body.GetProperty("connectionId").GetGuid(), body.GetProperty("revisionId").GetGuid(), body.GetProperty("created").GetBoolean()));
        Assert.Equal(16, body.GetProperty("revisionRowVersion").GetString()!.Length);
        Assert.Equal(HttpStatusCode.BadRequest, soon.StatusCode);
        Assert.Equal("CONNECTION_TYPE_NOT_AVAILABLE", Code(await JsonAsync(soon)));
        Assert.Equal("CONNECTION_INVALID", Code(await JsonAsync(bad)));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var definition = await JsonAsync(await maker.PostAsJsonAsync("/api/v1/connector-definitions", new { key = FixedTestData.UniqueName("lg"), engine = "HttpApi", provider = "generic", displayName = "Legacy", iconKey = "http" }));
        var definitionId = definition.GetProperty("definitionId").GetGuid();
        var versionId = definition.GetProperty("definitionVersionId").GetGuid();
        var etag = (await checker.GetAsync($"/api/v1/connector-definitions/versions/{versionId}")).Headers.ETag!.Tag;
        Assert.Equal(HttpStatusCode.NoContent, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{versionId}/publish", etag))).StatusCode);
        var legacy = await JsonAsync(await maker.PostAsJsonAsync("/api/v1/connections", new { definitionId, name = FixedTestData.UniqueName("lc"), baseUrl = Base }));
        var refused = await maker.PutAsJsonAsync($"/api/v1/connections/{legacy.GetProperty("connectionId").GetGuid()}/wizard", new { typeKey = "rest-api", name = "n", baseUrl = Base, operations = Operations(("a", "/a")) });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("DEFINITION_NOT_OWNED", Code(await JsonAsync(refused)));
    }

    /// <summary>W18 over HTTP, end to end: submit 201; the submitter is 403 MAKER_CHECKER; a missing If-Match is 428; wrong hashes are 409 SUBMISSION_STALE; a second person approves 204 and the connection is Active with its definition Published; the legacy routes then refuse the owned objects of the next edit (409 USE_CONNECTION_APPROVAL); every decision is audited with the hashes.</summary>
    [Fact]
    public async Task OneApproval_EndToEnd()
    {
        var (maker, checker, _) = await AdminsAsync();
        var created = await CreateAsync(maker, "invoke", ("list_vendors", "/vendors"));
        var submitted = await maker.PostAsync($"/api/v1/connections/{created.ConnectionId}/submit", null);
        Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        var submissionId = (await JsonAsync(submitted)).GetProperty("submissionId").GetGuid();

        var viewResponse = await checker.GetAsync($"/api/v1/connections/submissions/{submissionId}");
        var view = await JsonAsync(viewResponse);
        var etag = viewResponse.Headers.ETag!.Tag;
        var echo = new { manifestSha256 = view.GetProperty("manifestSha256").GetString(), revisionSha256 = view.GetProperty("revisionSha256").GetString() };
        Assert.Equal("new", view.GetProperty("definition").GetProperty("kind").GetString());
        Assert.Equal("added", view.GetProperty("definition").GetProperty("operations")[0].GetProperty("change").GetString());
        // build-project-connections-b B3b: the wire shape of the additions (an HTTP connection: no write-rights result, nothing blocked, no queries).
        Assert.Equal(JsonValueKind.Null, view.GetProperty("writeRights").ValueKind);
        Assert.False(view.GetProperty("queryApprovalBlocked").GetBoolean());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("queryApprovalBlockedCode").ValueKind);
        Assert.Equal(JsonValueKind.Null, view.GetProperty("queryApprovalBlockedMessage").ValueKind);
        Assert.Empty(view.GetProperty("queriesAdded").EnumerateArray());
        Assert.Empty(view.GetProperty("queriesRemoved").EnumerateArray());
        Assert.Equal(0, view.GetProperty("itemsAdded").GetInt32());
        Assert.Equal(JsonValueKind.Null, view.GetProperty("definition").GetProperty("operations")[0].GetProperty("sql").ValueKind);
        Assert.Contains(view.GetProperty("contributors").EnumerateArray(), c => c.GetGuid() == _tenant.Users["Admin"]);
        var approval = view.GetProperty("approval");
        Assert.True(approval.GetProperty("canApprove").GetBoolean());
        Assert.Equal("CAN_APPROVE", approval.GetProperty("reasonCode").GetString());
        Assert.False(approval.GetProperty("noEligibleApprover").GetBoolean());
        Assert.Equal(JsonValueKind.Array, approval.GetProperty("eligibleApprovers").ValueKind);
        Assert.False(string.IsNullOrEmpty(approval.GetProperty("reason").GetString()));

        var own = await maker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", etag, echo));
        Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode);
        Assert.Equal("MAKER_CHECKER", Code(await JsonAsync(own)));
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", null, echo))).StatusCode);
        var wrong = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", etag, new { manifestSha256 = new string('a', 64), revisionSha256 = echo.revisionSha256 }));
        Assert.Equal(HttpStatusCode.Conflict, wrong.StatusCode);
        Assert.Equal("SUBMISSION_STALE", Code(await JsonAsync(wrong)));

        var legacyActivate = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/revisions/{created.RevisionId}/activate", etag));
        Assert.Equal(HttpStatusCode.Conflict, legacyActivate.StatusCode);
        Assert.Equal("USE_CONNECTION_APPROVAL", Code(await JsonAsync(legacyActivate)));
        var versionEtag = (await checker.GetAsync($"/api/v1/connector-definitions/versions/{created.VersionId}")).Headers.ETag!.Tag;
        var legacyPublish = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{created.VersionId}/publish", versionEtag));
        Assert.Equal(HttpStatusCode.Conflict, legacyPublish.StatusCode);
        Assert.Equal("USE_CONNECTION_APPROVAL", Code(await JsonAsync(legacyPublish)));

        var approved = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", etag, echo));
        Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
        var detail = await JsonAsync(await maker.GetAsync($"/api/v1/connections/{created.ConnectionId}"));
        Assert.Equal(created.RevisionId, detail.GetProperty("connection").GetProperty("activeRevisionId").GetGuid());
        Assert.True(detail.GetProperty("connection").GetProperty("definitionOwned").GetBoolean());
        var published = await JsonAsync(await maker.GetAsync($"/api/v1/connector-definitions/versions/{created.VersionId}"));
        Assert.Equal("Published", published.GetProperty("status").GetString());
        Assert.Equal(echo.manifestSha256, published.GetProperty("manifestSha256").GetString());
        var latest = await JsonAsync(await maker.GetAsync($"/api/v1/connections/{created.ConnectionId}/submission"));
        Assert.Equal("Approved", latest.GetProperty("submission").GetProperty("status").GetString());

        var rows = await AuditAsync(_tenant.TenantId, "connectors.connection.%");
        // build-platform-audit QA-07: the submit route is [Audited] AND its adapter writes the same type; exactly one row, never a duplicate.
        var submittedRow = Assert.Single(rows, r => r.EventType == "connectors.connection.submitted" && r.Attributes.Contains(echo.manifestSha256!, StringComparison.Ordinal));
        Assert.Equal("Granted", submittedRow.Outcome);
        Assert.Contains(rows, r => r.EventType == "connectors.connection.approved" && r.Outcome == "Denied" && r.Reason == "MAKER_CHECKER");
        Assert.Contains(rows, r => r.EventType == "connectors.connection.approved" && r.Outcome == "Denied" && r.Reason == "SUBMISSION_STALE");
        Assert.Contains(rows, r => r.EventType == "connectors.connection.approved" && r.Outcome == "Granted" && r.Attributes.Contains(echo.revisionSha256!, StringComparison.Ordinal));
        // SE-B09: the Granted approved row carries the query and item counts (zero for an HTTP connection) and no key text.
        Assert.Contains(rows, r => r.EventType == "connectors.connection.approved" && r.Outcome == "Granted" && r.Attributes.Contains("queriesAdded", StringComparison.Ordinal)
            && r.Attributes.Contains("queriesRemoved", StringComparison.Ordinal) && r.Attributes.Contains("itemsAdded", StringComparison.Ordinal) && !r.Attributes.Contains("queryKeysAdded", StringComparison.Ordinal));
        Assert.DoesNotContain(rows, r => r.Attributes.Contains("https://", StringComparison.Ordinal));
    }

    /// <summary>build-email-intake deliverable 1 over HTTP: with the Mailbox engine registered (a host pinned to HttpApi plus Mailbox/imap) the card is available; the wizard save (type mailbox, details, scope) is 201 with the details
    /// stored on the Draft revision; a plaintext security is 400; the author cannot approve (403 MAKER_CHECKER); a second Admin approves (204) and the revision is Active.</summary>
    [Fact]
    public async Task MailboxWizard_OverHttp()
    {
        using var mailboxHost = _fixture.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
            }));
            builder.ConfigureTestServices(services => PinEngines(services, relational: false, mailbox: true));
        });
        var (maker, checker, _) = await AdminsAsync(mailboxHost);
        var cards = (await JsonAsync(await maker.GetAsync("/api/v1/connection-types"))).EnumerateArray().ToList();
        var card = cards.Single(c => c.GetProperty("typeKey").GetString() == "mailbox");
        Assert.Equal("available", card.GetProperty("status").GetString());
        Assert.DoesNotContain(card.GetProperty("formSchema").GetProperty("fields").EnumerateArray(), f => f.GetProperty("name").GetString()!.Contains("password", StringComparison.OrdinalIgnoreCase));

        var plaintext = await maker.PostAsJsonAsync("/api/v1/connections/wizard", new
        {
            typeKey = "mailbox", name = FixedTestData.UniqueName("mb"), credentialScopeName = "mailbox-intake",
            mailbox = new { protocol = "imap", server = "imap.example.test", port = 143, security = "none" },
        });
        Assert.Equal(HttpStatusCode.BadRequest, plaintext.StatusCode);

        var response = await maker.PostAsJsonAsync("/api/v1/connections/wizard", new
        {
            typeKey = "mailbox", name = FixedTestData.UniqueName("mb"), description = "Supplier invoices", credentialScopeName = "mailbox-intake",
            mailbox = new { protocol = "imap", server = "imap.example.test", port = 993, security = "implicitTls" },
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        var connectionId = body.GetProperty("connectionId").GetGuid();
        var revisionId = body.GetProperty("revisionId").GetGuid();
        var details = await JsonAsync(await maker.GetAsync($"/api/v1/connections/{connectionId}/revisions/{revisionId}/mailbox-details"));
        Assert.Equal("imap.example.test", details.GetProperty("server").GetString());
        Assert.Equal("implicitTls", details.GetProperty("security").GetString());

        var submitted = await maker.PostAsync($"/api/v1/connections/{connectionId}/submit", null);
        Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        var submissionId = (await JsonAsync(submitted)).GetProperty("submissionId").GetGuid();
        var viewResponse = await checker.GetAsync($"/api/v1/connections/submissions/{submissionId}");
        var view = await JsonAsync(viewResponse);
        var etag = viewResponse.Headers.ETag!.Tag;
        var echo = new { manifestSha256 = view.GetProperty("manifestSha256").GetString(), revisionSha256 = view.GetProperty("revisionSha256").GetString() };
        Assert.Contains(view.GetProperty("revision").EnumerateArray(), c => c.GetProperty("field").GetString() == "server");

        var own = await maker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", etag, echo));
        Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode);
        Assert.Equal("MAKER_CHECKER", Code(await JsonAsync(own)));
        var approved = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", etag, echo));
        Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionRevisions WHERE RevisionId = @R AND Status = N'Active';", ("@R", revisionId)));
    }

    /// <summary>
    /// build-browser-connection-wizard A1 and A2 over HTTP: with the Browser engine registered the card is available (its JSON: group Services, icon browser, engine Browser, provider playwright,
    /// the browserOpen test, no Discover options, a closed form with a startUrl and an optional login scope); the save (type browser, the browser details) is 201 and the connection detail gives the
    /// details back (resume); browserOpen is 202 for it with no submission, 400 TEST_KIND_INVALID for a REST connection; a finished row reads back with code, status, elapsed and sameOrigin; the author cannot
    /// approve (403 MAKER_CHECKER) and a second Admin approves (204) with no Discover step.
    /// </summary>
    [Fact]
    public async Task BrowserWizard_OverHttp()
    {
        using var browserHost = _fixture.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
            }));
            builder.ConfigureTestServices(services => PinEngines(services, relational: false, browser: true));
        });
        var (maker, checker, _) = await AdminsAsync(browserHost);
        var card = (await JsonAsync(await maker.GetAsync("/api/v1/connection-types"))).EnumerateArray().Single(c => c.GetProperty("typeKey").GetString() == "browser");
        Assert.Equal(("available", "Services", "browser", "Browser", "playwright", "Browser (website)"), (
            card.GetProperty("status").GetString(), card.GetProperty("group").GetString(), card.GetProperty("iconKey").GetString(), card.GetProperty("engine").GetString(),
            card.GetProperty("provider").GetString(), card.GetProperty("displayName").GetString()));
        Assert.Equal("browserOpen", card.GetProperty("test").GetProperty("kind").GetString());
        Assert.Equal(0, card.GetProperty("discover").GetArrayLength());
        var fields = card.GetProperty("formSchema").GetProperty("fields").EnumerateArray().ToList();
        Assert.Contains(fields, f => f.GetProperty("name").GetString() == "startUrl" && f.GetProperty("type").GetString() == "url" && f.GetProperty("required").GetBoolean());
        Assert.Contains(fields, f => f.GetProperty("name").GetString() == "scope" && f.GetProperty("type").GetString() == "credential-scope" && !f.GetProperty("required").GetBoolean());
        Assert.DoesNotContain(fields, f => f.GetProperty("name").GetString()!.Contains("password", StringComparison.OrdinalIgnoreCase));

        var refused = await maker.PostAsJsonAsync("/api/v1/connections/wizard", new { typeKey = "browser", name = FixedTestData.UniqueName("bw"), browser = new { startUrl = "ftp://api.example.test/" } });
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);

        var response = await maker.PostAsJsonAsync("/api/v1/connections/wizard", new
        {
            typeKey = "browser", name = FixedTestData.UniqueName("bw"), description = "Supplier portal", credentialScopeName = "portal-login",
            browser = new { startUrl = Base + "/login", sessionMode = "perNode", screenshotOnFailure = true, screenshotPerStep = false, trace = false, acceptDownloads = true },
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonAsync(response);
        var connectionId = body.GetProperty("connectionId").GetGuid();

        // Resume: the Draft revision of the connection detail rebuilds the form.
        var detail = await JsonAsync(await maker.GetAsync($"/api/v1/connections/{connectionId}"));
        var revision = detail.GetProperty("revisions").EnumerateArray().Single(r => r.GetProperty("status").GetString() == "Draft");
        Assert.Equal(Base + "/login", revision.GetProperty("baseUrl").GetString());
        Assert.Equal("Browser", revision.GetProperty("credentialTargetType").GetString());
        Assert.Equal("portal-login", revision.GetProperty("credentialScopeName").GetString());
        var parameters = JsonDocument.Parse(revision.GetProperty("parametersJson").GetString()!).RootElement;
        Assert.Equal("perNode", parameters.GetProperty("sessionMode").GetString());
        Assert.True(parameters.GetProperty("acceptDownloads").GetBoolean());

        // The Test step: browserOpen is accepted for a Browser connection without a submission, refused for REST.
        var requested = await maker.PostAsJsonAsync($"/api/v1/connections/{connectionId}/tests", new { kind = "browserOpen" });
        Assert.Equal(HttpStatusCode.Accepted, requested.StatusCode);
        var test = await JsonAsync(requested);
        Assert.Equal(("BrowserOpen", "Pending"), (test.GetProperty("kind").GetString(), test.GetProperty("status").GetString()));
        var testId = test.GetProperty("testId").GetGuid();
        await PersonaTenant.ScalarAsync(
            "UPDATE connectors.ConnectionTests SET Status = N'Running', ClaimedAt = SYSUTCDATETIME() WHERE TestId = @I; UPDATE connectors.ConnectionTests SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), ResultCode = N'OK', HttpStatus = 200, ElapsedMs = 640, CredentialMode = N'NotNeeded', PreviewJson = N'{\"sameOrigin\":false}' WHERE TestId = @I; SELECT 1;",
            ("@I", testId));
        var read = await JsonAsync(await maker.GetAsync($"/api/v1/connections/{connectionId}/tests/{testId}"));
        Assert.Equal(("Completed", "OK", 200, 640, false), (read.GetProperty("status").GetString(), read.GetProperty("resultCode").GetString(), read.GetProperty("httpStatus").GetInt32(), read.GetProperty("elapsedMs").GetInt32(), read.GetProperty("sameOrigin").GetBoolean()));

        var rest = await CreateAsync(maker);
        var wrongKind = await maker.PostAsJsonAsync($"/api/v1/connections/{rest.ConnectionId}/tests", new { kind = "browserOpen" });
        Assert.Equal(HttpStatusCode.BadRequest, wrongKind.StatusCode);
        Assert.Equal("TEST_KIND_INVALID", Code(await JsonAsync(wrongKind)));

        // One approval, no Discover.
        var submitted = await maker.PostAsync($"/api/v1/connections/{connectionId}/submit", null);
        Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        var submissionId = (await JsonAsync(submitted)).GetProperty("submissionId").GetGuid();
        var viewResponse = await checker.GetAsync($"/api/v1/connections/submissions/{submissionId}");
        var view = await JsonAsync(viewResponse);
        var etag = viewResponse.Headers.ETag!.Tag;
        var echo = new { manifestSha256 = view.GetProperty("manifestSha256").GetString(), revisionSha256 = view.GetProperty("revisionSha256").GetString() };
        Assert.False(view.GetProperty("awaitingDiscovery").GetBoolean());
        Assert.Contains(view.GetProperty("revision").EnumerateArray(), c => c.GetProperty("field").GetString() == "browserPer" && c.GetProperty("after").GetString() == "One browser per step");
        var own = await maker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", etag, echo));
        Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode);
        Assert.Equal("MAKER_CHECKER", Code(await JsonAsync(own)));
        var approved = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", etag, echo));
        Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
    }

    /// <summary>EI-R07, EI-R04 over HTTP: a THIRD Admin who saves the Draft's mailbox details through PUT .../draft/mailbox-details becomes a contributor: after the maker
    /// submits, that third person's approval is refused 403 MAKER_CHECKER, and a fourth person (neither maker nor contributor) approves. The save is audited
    /// connectors.mailbox-details.saved Granted and the Test request connectors.test.requested (kind MailboxTest).</summary>
    [Fact]
    public async Task MailboxDetails_ThirdPersonSave_ThenRefusedAsApprover()
    {
        using var mailboxHost = _fixture.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
            }));
            builder.ConfigureTestServices(services => PinEngines(services, relational: false, mailbox: true));
        });
        var (maker, checker, _) = await AdminsAsync(mailboxHost);
        using var third = await ClientForAsync(await _held.SpareUserAsync("Admin"), mailboxHost);
        var response = await maker.PostAsJsonAsync("/api/v1/connections/wizard", new
        {
            typeKey = "mailbox", name = FixedTestData.UniqueName("mb3"), credentialScopeName = "mailbox-intake",
            mailbox = new { protocol = "imap", server = "imap.example.test", port = 993, security = "implicitTls" },
        });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var connectionId = (await JsonAsync(response)).GetProperty("connectionId").GetGuid();

        var saved = await third.PutAsJsonAsync($"/api/v1/connections/{connectionId}/draft/mailbox-details", new { protocol = "imap", server = "imap2.example.test", port = 993, security = "implicitTls" });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await maker.PostAsJsonAsync($"/api/v1/connections/{connectionId}/mailbox-jobs", new { kind = "test" })).StatusCode);

        var submitted = await maker.PostAsync($"/api/v1/connections/{connectionId}/submit", null);
        Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        var submissionId = (await JsonAsync(submitted)).GetProperty("submissionId").GetGuid();
        var viewResponse = await checker.GetAsync($"/api/v1/connections/submissions/{submissionId}");
        var view = await JsonAsync(viewResponse);
        var etag = viewResponse.Headers.ETag!.Tag;
        var echo = new { manifestSha256 = view.GetProperty("manifestSha256").GetString(), revisionSha256 = view.GetProperty("revisionSha256").GetString() };

        var byContributor = await third.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", etag, echo));
        Assert.Equal(HttpStatusCode.Forbidden, byContributor.StatusCode);
        Assert.Equal("MAKER_CHECKER", Code(await JsonAsync(byContributor)));
        Assert.Equal(HttpStatusCode.NoContent, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", etag, echo))).StatusCode);

        Assert.Contains(await AuditAsync(_tenant.TenantId, "connectors.mailbox-details.saved"), r => r.Outcome == "Granted" && r.Attributes.Contains("imap2.example.test:993", StringComparison.Ordinal));
        Assert.Contains(await AuditAsync(_tenant.TenantId, "connectors.test.requested"), r => r.Outcome == "Granted" && r.Attributes.Contains("MailboxTest", StringComparison.Ordinal));
    }

    /// <summary>F8 over HTTP (build-send-email-step): on an approved mailbox connection that can send, "Send a test email to me" answers 202 once; a second request while that job is Pending answers 429
    /// ProblemDetails with extensions.code TEST_RATE_LIMITED and the plain sentence in extensions.message, writes no second job, and is audited email.sent Denied TEST_RATE_LIMITED; once the first job
    /// is finished (Completed) a new request is accepted again.</summary>
    /// <remarks>Steps: create a mailbox connection with send details through the wizard; the maker submits and a second Admin approves; post sendTest (202); post again (429, code and sentence, one job row);
    /// read the Denied audit record; mark the job Completed and post again (202).</remarks>
    [Fact]
    public async Task SendTest_WhileOneIsOpen_Is429WithCodeAndSentence_ThenAcceptedAfterItFinishes()
    {
        using var mailboxHost = _fixture.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
            }));
            builder.ConfigureTestServices(services => PinEngines(services, relational: false, mailbox: true));
        });
        var (maker, checker, _) = await AdminsAsync(mailboxHost);
        var created = await maker.PostAsJsonAsync("/api/v1/connections/wizard", new
        {
            typeKey = "mailbox", name = FixedTestData.UniqueName("mbs"), credentialScopeName = "mailbox-intake",
            mailbox = new
            {
                protocol = "imap", server = "imap.example.test", port = 993, security = "implicitTls",
                send = new { smtpServer = "smtp.example.test", smtpPort = 587, smtpSecurity = "startTls", sendAs = "robot@example.test" },
            },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var connectionId = (await JsonAsync(created)).GetProperty("connectionId").GetGuid();
        var submitted = await maker.PostAsync($"/api/v1/connections/{connectionId}/submit", null);
        Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        var submissionId = (await JsonAsync(submitted)).GetProperty("submissionId").GetGuid();
        var viewResponse = await checker.GetAsync($"/api/v1/connections/submissions/{submissionId}");
        var view = await JsonAsync(viewResponse);
        var echo = new { manifestSha256 = view.GetProperty("manifestSha256").GetString(), revisionSha256 = view.GetProperty("revisionSha256").GetString() };
        Assert.Equal(HttpStatusCode.NoContent, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", viewResponse.Headers.ETag!.Tag, echo))).StatusCode);

        // Each POST carries its own Idempotency-Key, so the second is a new request and not a replay of the first.
        async Task<HttpResponseMessage> SendTestAsync()
        {
            maker.DefaultRequestHeaders.Remove("Idempotency-Key");
            maker.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
            return await maker.PostAsJsonAsync($"/api/v1/connections/{connectionId}/mailbox-jobs", new { kind = "sendTest" });
        }

        var first = await SendTestAsync();
        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var jobId = (await JsonAsync(first)).GetProperty("jobId").GetGuid();

        var limited = await SendTestAsync();
        Assert.Equal((HttpStatusCode)429, limited.StatusCode);
        var body = await JsonAsync(limited);
        Assert.Equal("TEST_RATE_LIMITED", Code(body)); // ProblemDetails extensions serialise as top-level members
        Assert.Equal("A test email is already being sent. Wait for it to finish.", body.GetProperty("message").GetString());
        Assert.Equal(1L, await ScalarAsync("SELECT COUNT(*) FROM intake.MailboxJobs WHERE TenantId = @T AND ConnectionId = @C AND Kind = N'SendTest';", ("@T", _tenant.TenantId), ("@C", connectionId)));
        Assert.Contains(await AuditAsync(_tenant.TenantId, "email.sent"), r => r.Outcome == "Denied" && r.Reason == "TEST_RATE_LIMITED");

        await using (var connection = new SqlConnection(TestSupport.ConnectionString))
        {
            await connection.OpenAsync();
            await using var finish = connection.CreateCommand();
            finish.CommandText = "UPDATE intake.MailboxJobs SET Status = N'Completed', ClaimedAt = SYSUTCDATETIME(), CompletedAt = SYSUTCDATETIME(), ResultCode = N'OK' WHERE JobId = @J;";
            finish.Parameters.AddWithValue("@J", jobId);
            await finish.ExecuteNonQueryAsync();
        }

        Assert.Equal(HttpStatusCode.Accepted, (await SendTestAsync()).StatusCode);
    }

    /// <summary>W19 server side over HTTP (binding rule, build-destination-simplification): the approver's credential line names the connection's own destination and says the credential goes
    /// there only, with no list to maintain; a withdrawn submission is 204 and then not approvable.</summary>
    [Fact]
    public async Task CredentialLine_NamesTheOwnDestination_AndWithdraw()
    {
        var (maker, checker, _) = await AdminsAsync();
        var scope = await NewScopeAsync();
        var created = await CreateAsync(maker, scope, ("list_vendors", "/vendors"));
        var first = await JsonAsync(await maker.PostAsync($"/api/v1/connections/{created.ConnectionId}/submit", null));
        var afterView = await JsonAsync(await checker.GetAsync($"/api/v1/connections/submissions/{first.GetProperty("submissionId").GetGuid()}"));

        Assert.Equal("listed", afterView.GetProperty("credential").GetProperty("hostStatus").GetString());
        Assert.Contains($"Credential {scope} will be sent to api.example.test:443", afterView.GetProperty("credential").GetProperty("text").GetString());
        Assert.Contains("this connection's destination only", afterView.GetProperty("credential").GetProperty("text").GetString());

        var submissionId = first.GetProperty("submissionId").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await maker.PostAsync($"/api/v1/connections/submissions/{submissionId}/withdraw", null)).StatusCode);
        var gone = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", afterView.GetProperty("revisionRowVersion").GetString(),
            new { manifestSha256 = afterView.GetProperty("manifestSha256").GetString(), revisionSha256 = afterView.GetProperty("revisionSha256").GetString() }));
        Assert.Equal(HttpStatusCode.Conflict, gone.StatusCode);
        Assert.Equal("SUBMISSION_NOT_PENDING", Code(await JsonAsync(gone)));
        Assert.Contains((await AuditAsync(_tenant.TenantId, "connectors.connection.submission-withdrawn")), r => r.Outcome == "Granted");
    }

    /// <summary>Owner decision 2026-11-25: the approver's credential line carries serverApproved, computed on the server by the shared binding rule. False for the first connection of a scope; true for a second
    /// connection whose destination the scope is already approved for (the save response says credentialApprovedForDestination too). It is information only: the second connection still has to be approved (the approve call is still needed, and the maker may not do it).</summary>
    [Fact]
    public async Task CredentialLine_ServerApproved_OnlyWhenTheScopeIsAlreadyApprovedForThisDestination()
    {
        var (maker, checker, _) = await AdminsAsync();
        var scope = await NewScopeAsync();
        var first = await CreateAsync(maker, scope, ("list_vendors", "/vendors"));
        var firstSubmitted = await JsonAsync(await maker.PostAsync($"/api/v1/connections/{first.ConnectionId}/submit", null));
        var firstSubmissionId = firstSubmitted.GetProperty("submissionId").GetGuid();
        var firstResponse = await checker.GetAsync($"/api/v1/connections/submissions/{firstSubmissionId}");
        var firstView = await JsonAsync(firstResponse);
        Assert.False(firstView.GetProperty("credential").TryGetProperty("serverApproved", out var before) && before.GetBoolean());
        var echo = new { manifestSha256 = firstView.GetProperty("manifestSha256").GetString(), revisionSha256 = firstView.GetProperty("revisionSha256").GetString() };
        Assert.Equal(HttpStatusCode.NoContent, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{firstSubmissionId}/approve", firstResponse.Headers.ETag!.Tag, echo))).StatusCode);

        var secondCreate = await maker.PostAsJsonAsync("/api/v1/connections/wizard", new
        {
            typeKey = "rest-api", name = FixedTestData.UniqueName("w"), description = "Wizard test", baseUrl = Base, credentialScopeName = scope,
            operations = Operations(new[] { ("list_vendors", "/vendors") }),
        });
        Assert.Equal(HttpStatusCode.Created, secondCreate.StatusCode);
        var second = await JsonAsync(secondCreate);
        Assert.True(second.GetProperty("credentialApprovedForDestination").GetBoolean());
        var secondSubmitted = await JsonAsync(await maker.PostAsync($"/api/v1/connections/{second.GetProperty("connectionId").GetGuid()}/submit", null));
        var secondView = await JsonAsync(await checker.GetAsync($"/api/v1/connections/submissions/{secondSubmitted.GetProperty("submissionId").GetGuid()}"));

        Assert.True(secondView.GetProperty("credential").GetProperty("serverApproved").GetBoolean());
        Assert.Equal("Pending", secondSubmitted.GetProperty("status").GetString());
    }

    /// <summary>W15 over HTTP: a sample request is 202 on the Draft revision; a URL elsewhere is 400 SAMPLE_URL_NOT_UNDER_BASE_URL; a secret in it is 400 TEST_PATH_INVALID with the plain message; the discovery audit carries the host only.</summary>
    [Fact]
    public async Task SampleRequest_OverHttp()
    {
        var (maker, _, _) = await AdminsAsync();
        var created = await CreateAsync(maker);

        var accepted = await maker.PostAsJsonAsync($"/api/v1/connections/{created.ConnectionId}/tests", new { kind = "sampleRequest", url = Base + "/vendors/12?page=2" });
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var test = await JsonAsync(accepted);
        Assert.Equal(("SampleRequest", "Pending"), (test.GetProperty("kind").GetString(), test.GetProperty("status").GetString()));
        var testId = test.GetProperty("testId").GetGuid();
        Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE TestId = @I AND RequestPath = N'/vendors/12?page=2' AND RevisionId = @R;", ("@I", testId), ("@R", created.RevisionId)));
        Assert.Equal(HttpStatusCode.OK, (await maker.GetAsync($"/api/v1/connections/{created.ConnectionId}/tests/{testId}")).StatusCode);

        await ExecAsync("UPDATE connectors.ConnectionTests SET Status = N'Expired', CompletedAt = SYSUTCDATETIME(), RequestPath = NULL WHERE TestId = @I;", ("@I", testId));
        var elsewhere = await maker.PostAsJsonAsync($"/api/v1/connections/{created.ConnectionId}/tests", new { kind = "sampleRequest", url = "https://other.example.test/v1/vendors" });
        var secret = await maker.PostAsJsonAsync($"/api/v1/connections/{created.ConnectionId}/tests", new { kind = "sampleRequest", url = Base + "/vendors?api_key=abc123" });

        Assert.Equal(HttpStatusCode.BadRequest, elsewhere.StatusCode);
        Assert.Equal("SAMPLE_URL_NOT_UNDER_BASE_URL", Code(await JsonAsync(elsewhere)));
        var secretBody = await secret.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, secret.StatusCode);
        Assert.Contains("TEST_PATH_INVALID", secretBody, StringComparison.Ordinal);
        Assert.Contains("Remove credentials from the URL", secretBody, StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", secretBody, StringComparison.Ordinal);
        var discovery = (await AuditAsync(_tenant.TenantId, "connectors.discovery.requested")).Single(r => r.Attributes.Contains(testId.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Granted", discovery.Outcome);
        Assert.Contains("api.example.test:443", discovery.Attributes, StringComparison.Ordinal);
        Assert.DoesNotContain("vendors", discovery.Attributes, StringComparison.Ordinal);
    }

    /// <summary>W16 over HTTP: a request is 202 with a Pending job; a signed link is 400 IMPORT_URL_SIGNED, a metadata address 400 IMPORT_URL_INVALID; a second open job is 409; the job is private to its requester (another Admin gets 404); accept before the Runner finished is 409 IMPORT_NOT_READY; the audit carries the host only.</summary>
    [Fact]
    public async Task ImportByUrl_OverHttp()
    {
        var (maker, checker, _) = await AdminsAsync();
        const string url = "https://api.example.test/specs/openapi.json";

        var signed = await maker.PostAsJsonAsync("/api/v1/connector-definitions/import/url", new { format = "openapi", url = url + "?X-Amz-Signature=abc123" });
        var offList = await maker.PostAsJsonAsync("/api/v1/connector-definitions/import/url", new { format = "openapi", url = "https://169.254.169.254/o.json" }); // a fixed protection, not a list
        var accepted = await maker.PostAsJsonAsync("/api/v1/connector-definitions/import/url", new { format = "openapi", url = url + "?version=2" });
        var second = await maker.PostAsJsonAsync("/api/v1/connector-definitions/import/url", new { format = "openapi", url });

        Assert.Equal("IMPORT_URL_SIGNED", Code(await JsonAsync(signed)));
        Assert.Equal("IMPORT_URL_INVALID", Code(await JsonAsync(offList)));
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var job = await JsonAsync(accepted);
        var jobId = job.GetProperty("jobId").GetGuid();
        Assert.Equal("Pending", job.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("IMPORT_ALREADY_OPEN", Code(await JsonAsync(second)));
        Assert.Equal(HttpStatusCode.OK, (await maker.GetAsync($"/api/v1/connector-definitions/import/url/{jobId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await checker.GetAsync($"/api/v1/connector-definitions/import/url/{jobId}")).StatusCode);
        var notReady = await maker.PostAsJsonAsync($"/api/v1/connector-definitions/import/url/{jobId}/accept", new { key = FixedTestData.UniqueName("k") });
        Assert.Equal("IMPORT_NOT_READY", Code(await JsonAsync(notReady)));

        var rows = await AuditAsync(_tenant.TenantId, "connectors.discovery.requested");
        Assert.Contains(rows, r => r.Outcome == "Denied" && r.Reason == "IMPORT_URL_SIGNED");
        var granted = Assert.Single(rows, r => r.Outcome == "Granted" && r.Attributes.Contains(jobId.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.Contains("api.example.test", granted.Attributes, StringComparison.Ordinal);
        Assert.DoesNotContain("specs", string.Join('\n', rows.Select(r => r.Attributes)), StringComparison.Ordinal);
        Assert.DoesNotContain("abc123", string.Join('\n', rows.Select(r => r.Attributes)), StringComparison.Ordinal);
    }

    /// <summary>Draft tools from the Review step: 409 CONNECTION_NOT_APPROVED before the approval; 201 with a draft per operation after it; a project the caller cannot reach (another tenant's) is 404; the tools are Drafts, never published.</summary>
    [Fact]
    public async Task DraftTools_OverHttp()
    {
        await ExecAsync(@"
IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorOperations WHERE ConnectorType = N'HttpApi' AND OperationKey = N'definition')
    INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, CredentialScopeHint, Risk, Status, MinConnectorVersion, SortOrder, SchemaVersion, Source)
    VALUES (N'HttpApi', N'definition', N'Definition operation', N'Definitions', N'Arranged row.', N'{}', N'{}', N'Read', NULL, N'Normal', N'Available', N'1.0.0', 20, 1, N'Builtin');");
        var (maker, checker, _) = await AdminsAsync();
        await using var isolation = await TestSupport.IsolationLock.AcquireAsync(); // lock order: Settings (held by the class), then Isolation
        var foreign = await PersonaTenant.CreateIsolationAsync();
        var foreignProject = await NewProjectAsync(foreign.TenantId, foreign.Users["Admin"]);
        var created = await CreateAsync(maker, null, ("list_vendors", "/vendors"), ("get_vendor", "/vendors/{id}"));

        var early = await maker.PostAsJsonAsync($"/api/v1/connections/{created.ConnectionId}/draft-tools", new { });
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("CONNECTION_NOT_APPROVED", Code(await JsonAsync(early)));

        var submissionId = (await JsonAsync(await maker.PostAsync($"/api/v1/connections/{created.ConnectionId}/submit", null))).GetProperty("submissionId").GetGuid();
        var viewResponse = await checker.GetAsync($"/api/v1/connections/submissions/{submissionId}");
        var view = await JsonAsync(viewResponse);
        Assert.Equal(HttpStatusCode.NoContent, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", viewResponse.Headers.ETag!.Tag,
            new { manifestSha256 = view.GetProperty("manifestSha256").GetString(), revisionSha256 = view.GetProperty("revisionSha256").GetString() }))).StatusCode);

        var generated = await maker.PostAsJsonAsync($"/api/v1/connections/{created.ConnectionId}/draft-tools", new { });
        Assert.Equal(HttpStatusCode.Created, generated.StatusCode);
        var tools = (await JsonAsync(generated)).EnumerateArray().ToList();
        Assert.Equal(new[] { "get_vendor", "list_vendors" }, tools.Select(t => t.GetProperty("operationKey").GetString()).OrderBy(k => k).ToArray());
        foreach (var tool in tools)
        {
            Assert.Equal(1, await ScalarAsync("SELECT COUNT(*) FROM agents.ToolVersions WHERE ToolVersionId = @V AND Status = N'Draft';", ("@V", tool.GetProperty("toolVersionId").GetGuid())));
        }

        var foreignProjectResponse = await maker.PostAsJsonAsync($"/api/v1/connections/{created.ConnectionId}/draft-tools", new { projectId = foreignProject });
        Assert.Equal(HttpStatusCode.NotFound, foreignProjectResponse.StatusCode);
        using var viewer = await ClientForAsync(_tenant.Users["Viewer"]);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync($"/api/v1/connections/{created.ConnectionId}/draft-tools", new { })).StatusCode);
    }

    /// <summary>
    /// WA-F08 over HTTP: POST api/v1/connector-definitions/import/preview parses a file with the same importer and limits and returns the proposal (manifest, hint, skipped, warnings) with nothing stored;
    /// a bad format is 400 IMPORT_FORMAT_INVALID, a file over the body limit 413, a persona without connectors.manage 403, no token 401; it is audited as a discovery request (kind ImportFile).
    /// </summary>
    [Fact]
    public async Task FilePreview_OverHttp_StoresNothing()
    {
        var (maker, _, _) = await AdminsAsync();
        using var viewer = await ClientForAsync(_tenant.Users["Viewer"]);
        using var anonymous = _factory.CreateClient();
        const string petstore = "{\"openapi\":\"3.0.0\",\"info\":{\"title\":\"Mini\",\"version\":\"1\"},\"servers\":[{\"url\":\"https://api.example.test/v1\"}],\"paths\":{\"/vendors\":{\"get\":{\"operationId\":\"listVendors\",\"summary\":\"List vendors\",\"responses\":{\"200\":{\"description\":\"ok\"}}}}}}";
        var before = await ScalarAsync("SELECT (SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE TenantId = @T) + (SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE TenantId = @T) + (SELECT COUNT(*) FROM connectors.SpecImportJobs WHERE TenantId = @T);", ("@T", _tenant.TenantId));

        var ok = await maker.PostAsJsonAsync("/api/v1/connector-definitions/import/preview", new { format = "openapi", content = petstore });
        var badFormat = await maker.PostAsJsonAsync("/api/v1/connector-definitions/import/preview", new { format = "soap", content = "{}" });
        var tooLarge = await maker.PostAsJsonAsync("/api/v1/connector-definitions/import/preview", new { format = "openapi", content = new string('x', 2 * 1024 * 1024 + 1) });

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var preview = await JsonAsync(ok);
        Assert.Equal("https://api.example.test/v1", preview.GetProperty("hint").GetProperty("baseUrl").GetString());
        Assert.Equal("HttpApi", JsonDocument.Parse(preview.GetProperty("manifestJson").GetString()!).RootElement.GetProperty("engine").GetString());
        Assert.True(preview.TryGetProperty("skipped", out _) && preview.TryGetProperty("warnings", out _));
        Assert.Equal("IMPORT_FORMAT_INVALID", Code(await JsonAsync(badFormat)));
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode); // the import body limit filter answers 413 before the service sees the file
        Assert.Equal(before, await ScalarAsync("SELECT (SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE TenantId = @T) + (SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE TenantId = @T) + (SELECT COUNT(*) FROM connectors.SpecImportJobs WHERE TenantId = @T);", ("@T", _tenant.TenantId)));
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PostAsJsonAsync("/api/v1/connector-definitions/import/preview", new { format = "openapi", content = petstore })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/v1/connector-definitions/import/preview", new { format = "openapi", content = petstore })).StatusCode);
        var rows = await AuditAsync(_tenant.TenantId, "connectors.discovery.requested");
        Assert.Contains(rows, r => r.Outcome == "Granted" && r.Attributes.Contains("ImportFile", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.Outcome == "Denied" && r.Reason == "IMPORT_FORMAT_INVALID");
    }

    /// <summary>WA-F01 over HTTP: the legacy draft save and the file imports into the OWNED definition of a wizard connection are 409 USE_CONNECTION_WIZARD and change nothing.</summary>
    [Fact]
    public async Task LegacyDraftRoutes_RefuseAnOwnedDefinition()
    {
        var (maker, _, _) = await AdminsAsync();
        var created = await CreateAsync(maker, null, ("list_vendors", "/vendors"));
        var manifest = await (await maker.GetAsync($"/api/v1/connector-definitions/versions/{created.VersionId}/export")).Content.ReadAsStringAsync();

        var save = await maker.PutAsJsonAsync($"/api/v1/connector-definitions/{created.DefinitionId}/draft", new { manifest = JsonDocument.Parse(manifest).RootElement });
        var import = await maker.PostAsJsonAsync("/api/v1/connector-definitions/import/manifest", new { content = manifest, definitionId = created.DefinitionId });
        var openApi = await maker.PostAsJsonAsync("/api/v1/connector-definitions/import/openapi", new { content = "{}", definitionId = created.DefinitionId });

        foreach (var response in new[] { save, import, openApi })
        {
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("USE_CONNECTION_WIZARD", Code(await JsonAsync(response)));
        }
    }

    /// <summary>The list contract of the Console over HTTP: every connection carries typeKey, target (host only) and toolCount; the submission view carries submitterName and contributorNames beside the ids.</summary>
    [Fact]
    public async Task ListAndSubmissionView_Contracts()
    {
        var (maker, checker, _) = await AdminsAsync();
        var created = await CreateAsync(maker, null, ("list_vendors", "/vendors"));
        var submissionId = (await JsonAsync(await maker.PostAsync($"/api/v1/connections/{created.ConnectionId}/submit", null))).GetProperty("submissionId").GetGuid();

        var list = (await JsonAsync(await maker.GetAsync("/api/v1/connections"))).EnumerateArray().Single(c => c.GetProperty("connectionId").GetGuid() == created.ConnectionId);
        var view = await JsonAsync(await checker.GetAsync($"/api/v1/connections/submissions/{submissionId}"));

        Assert.Equal(("rest-api", "api.example.test", 0), (list.GetProperty("typeKey").GetString(), list.GetProperty("target").GetString(), list.GetProperty("toolCount").GetInt32()));
        Assert.Equal(view.GetProperty("contributors").GetArrayLength(), view.GetProperty("contributorNames").GetArrayLength());
        Assert.False(string.IsNullOrEmpty(view.GetProperty("submitterName").GetString()));
        Assert.All(view.GetProperty("contributorNames").EnumerateArray(), p =>
        {
            Assert.NotEqual(Guid.Empty, p.GetProperty("userId").GetGuid());
            Assert.False(string.IsNullOrEmpty(p.GetProperty("displayName").GetString()));
        });
    }

    /// <summary>W16: the Platform API never fetches: the engine's named HTTP clients are not configured in this host and none of the wizard, approval, import or draft tool services (nor the import store) takes an HTTP client, a Broker client or a network type.</summary>
    [Fact]
    public void PlatformApiNeverFetches()
    {
        var services = _factory.Services;
        var clients = (Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.Extensions.Http.HttpClientFactoryOptions>?)services.GetService(typeof(Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.Extensions.Http.HttpClientFactoryOptions>));
        foreach (var name in new[] { "AgentToolkit.HttpEngine", AgentPlatform.AgentToolkit.Infrastructure.ExternalServices.HttpApiConnector.HttpClientName })
        {
            var options = clients?.Get(name);
            Assert.True(options is null || (options.HttpClientActions.Count == 0 && options.HttpMessageHandlerBuilderActions.Count == 0), $"named client {name} is configured in the Platform API");
        }

        using var scope = services.CreateScope();
        foreach (var service in new object[]
        {
            scope.ServiceProvider.GetRequiredService<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionWizardService>(),
            scope.ServiceProvider.GetRequiredService<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionApprovalService>(),
            scope.ServiceProvider.GetRequiredService<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.ISpecImportService>(),
            scope.ServiceProvider.GetRequiredService<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionDraftToolService>(),
            scope.ServiceProvider.GetRequiredService<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.ISpecImportStore>(),
            scope.ServiceProvider.GetRequiredService<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionApprovalStore>(),
        })
        {
            foreach (var constructor in service.GetType().GetConstructors())
            {
                Assert.DoesNotContain(constructor.GetParameters(), p => p.ParameterType.Name.Contains("Broker", StringComparison.OrdinalIgnoreCase)
                    || p.ParameterType.Name.Contains("HttpClient", StringComparison.OrdinalIgnoreCase)
                    || p.ParameterType.Namespace?.StartsWith("System.Net", StringComparison.Ordinal) == true);
            }
        }
    }

    /// <summary>Runs a statement with parameters on the test database.</summary>
    private static async Task ExecAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Creates a project in a tenant.</summary>
    private static async Task<Guid> NewProjectAsync(Guid tenantId, Guid createdBy)
    {
        var id = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 1, @U, SYSUTCDATETIME());", ("@P", id), ("@T", tenantId), ("@N", "wiz-" + id.ToString("N")), ("@U", createdBy));
        return id;
    }
}
