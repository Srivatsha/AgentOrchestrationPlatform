// File: ConnectorFrameworkHttpTests.cs
// HTTP-level tests of the connector authoring routes (build-connector-framework part 1; controls C1, C2, C5, C6, C9, C14, C27) against
// the real Gateway host, real JWT validation, the real permission handler and the real database personas (migration 0045 seeds
// connectors.manage and connectors.publish to Admin only; reads need agents.view). Persona matrix: every route, every persona. Then an
// end-to-end flow with two Admins of one tenant (maker and checker), a tenant isolation probe from a second tenant (the same status and the
// same problem body for a foreign id and a random id), the 413 limit of the import routes, the shape of validation errors (masked paths,
// no secret text in any body), and the C27 rule that the Platform API host holds no data-source client. Routes() feeds the route
// enumeration test, which proves every policy route has a matrix entry.
// Queue step 16: every test holds the fixed Test Settings tenant through HeldTenants (InitializeAsync and DisposeAsync; the tenant isolation test also takes Test Isolation as tenant B, after Settings):
// the tests count the tenant's definitions and read its audit trail, and the second Admin is the fixed Maker+Checker user granted the Admin persona. Definition keys and connection names carry the
// "tst-" prefix (published definition versions and active connections are immutable and stay behind).

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Connector definition and connection routes over HTTP.</summary>
public sealed class ConnectorFrameworkHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string AllowedHost = "api.example.test";

    private static readonly string[] Everyone = { "Admin", "Project Owner", "Author", "Approver", "Viewer" };
    private static readonly string[] NoneOnly = { PersonaTenant.None };
    private static readonly string[] AdminOnly = { "Admin" };
    private static readonly string[] NotAdmin = { "Project Owner", "Author", "Approver", "Viewer", PersonaTenant.None };

    // Migration 0062: the Approver persona holds connectors.publish (publish and activate) but never connectors.manage.
    private static readonly string[] AdminAndApprover = { "Admin", "Approver" };
    private static readonly string[] NotAdminOrApprover = { "Project Owner", "Author", "Viewer", PersonaTenant.None };

    private readonly WebApplicationFactory<Program> _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _tenant = null!;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Gateway host.</param>
    public ConnectorFrameworkHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds the tenant with one user per persona.</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync();
        _tenant = _held.Tenant;
    }

    /// <summary>Nothing to clean up: every row belongs to a throwaway tenant.</summary>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    /// <summary>Every connector authoring route: method, path ({RANDOM} tokens), personas admitted, personas refused.</summary>
    public static IEnumerable<object[]> Routes()
    {
        // reads need agents.view
        yield return new object[] { "GET", "/api/v1/connector-definitions", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/connector-definitions/{RANDOM}", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/connector-definitions/versions/{RANDOM}", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/connector-definitions/versions/{RANDOM}/export", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/connections", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/connections/{RANDOM}", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/connections/revisions/{RANDOM}", Everyone, NoneOnly };
        yield return new object[] { "GET", "/api/v1/connections/{RANDOM}/tests/{RANDOM}", Everyone, NoneOnly };
        // writes need connectors.manage (Admin)
        yield return new object[] { "POST", "/api/v1/connector-definitions", AdminOnly, NotAdmin };
        yield return new object[] { "PUT", "/api/v1/connector-definitions/{RANDOM}/draft", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connector-definitions/{RANDOM}/archive", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connector-definitions/versions/{RANDOM}/deprecate", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connector-definitions/versions/{RANDOM}/archive", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connector-definitions/import/openapi", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connector-definitions/import/postman", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connector-definitions/import/manifest", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connections", AdminOnly, NotAdmin };
        yield return new object[] { "PUT", "/api/v1/connections/{RANDOM}", AdminOnly, NotAdmin };
        yield return new object[] { "PUT", "/api/v1/connections/{RANDOM}/draft", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connections/{RANDOM}/discard-draft", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connections/{RANDOM}/archive", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/connections/{RANDOM}/tests", AdminOnly, NotAdmin };
        // publish and activate need connectors.publish (Admin and Approver)
        yield return new object[] { "POST", "/api/v1/connector-definitions/versions/{RANDOM}/publish", AdminAndApprover, NotAdminOrApprover };
        yield return new object[] { "POST", "/api/v1/connections/revisions/{RANDOM}/activate", AdminAndApprover, NotAdminOrApprover };
    }

    private static string Fill(string path)
    {
        while (path.Contains("{RANDOM}", StringComparison.Ordinal))
        {
            var index = path.IndexOf("{RANDOM}", StringComparison.Ordinal);
            path = path.Remove(index, "{RANDOM}".Length).Insert(index, Guid.NewGuid().ToString());
        }

        return path;
    }

    private async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), Fill(path));
        if (method is "POST" or "PUT")
        {
            request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>C6: no token is 401 on every connector route.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task NoToken_Is401(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        _ = refused;
        using var client = await _tenant.ClientAsync(_factory, null);
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, method, path));
    }

    /// <summary>C6: a persona without the route's permission is 403 (persona matrix).</summary>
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

    /// <summary>C6: a persona holding the permission gets past authorization (neither 401 nor 403).</summary>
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

    /// <summary>C6: migration 0045 seeds connectors.manage to Admin only; connectors.publish is Admin plus (migration 0062) Approver.</summary>
    [Fact]
    public async Task SeededGrants_AreAdminOnly()
    {
        foreach (var code in new[] { "connectors.manage", "connectors.publish" })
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

            Assert.Equal(code == "connectors.publish" ? new[] { "Admin", "Approver" } : new[] { "Admin" }, actual);
        }
    }

    private async Task<HttpClient> ClientForAsync(PersonaTenant tenant, Guid userId)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId, tenant.TenantId));
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client;
    }

    private static string Manifest(string version = "1.0.0", string? extraHeaderValue = null) => JsonSerializer.Serialize(new
    {
        manifestVersion = 1, engine = "HttpApi", provider = "generic", version,
        display = new { name = "Users", description = "Reads users.", iconKey = "http" },
        auth = new { type = "none" },
        headers = extraHeaderValue is null ? null : new Dictionary<string, string> { ["X-Custom"] = extraHeaderValue },
        connectionParameters = new { type = "object", properties = new { region = new { type = "string", @enum = new[] { "eu", "us" } } }, additionalProperties = false },
        operations = new[] { new { key = "get_user", displayName = "Get user", category = "Users", description = "One user.", http = new { method = "GET", path = "/users/{id}", recordsPath = "" }, parameters = new[] { new { name = "id", @in = "path", type = "string", required = true } } } },
    }, new JsonSerializerOptions { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull });

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static string Key() => FixedTestData.UniqueName("k");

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

    /// <summary>End to end over HTTP with two Admins: create 201, ETag on read, the author's publish is 403 with code MAKER_CHECKER, the second Admin's publish needs If-Match (428, 400, then 409 when stale, then 204), export returns the manifest, and the connection flow activates by a second person.</summary>
    [Fact]
    public async Task DefinitionAndConnectionFlow_EndToEnd()
    {
        var second = await _held.SecondAsync("Admin");
        using var maker = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        using var checker = await ClientForAsync(_tenant, second);

        var create = await maker.PostAsJsonAsync("/api/v1/connector-definitions", new { key = Key(), engine = "HttpApi", provider = "generic", displayName = "Users API", description = "d", iconKey = "http", manifest = JsonDocument.Parse(Manifest()).RootElement });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var created = await JsonAsync(create);
        var definitionId = created.GetProperty("definitionId").GetGuid();
        var versionId = created.GetProperty("definitionVersionId").GetGuid();

        var read = await maker.GetAsync($"/api/v1/connector-definitions/versions/{versionId}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var etag = read.Headers.ETag!.Tag;
        Assert.Equal("Draft", (await JsonAsync(read)).GetProperty("status").GetString());

        // C4: the author is refused with 403 and the code MAKER_CHECKER (the author holds connectors.publish as an Admin)
        var own = await maker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{versionId}/publish", etag));
        Assert.Equal(HttpStatusCode.Forbidden, own.StatusCode);
        Assert.Equal("MAKER_CHECKER", (await JsonAsync(own)).GetProperty("code").GetString());

        // C5: 428 without If-Match, 400 malformed, 409 stale, then success
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{versionId}/publish", null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{versionId}/publish", "\"nope\""))).StatusCode);
        var save = await maker.PutAsJsonAsync($"/api/v1/connector-definitions/{definitionId}/draft", new { manifest = JsonDocument.Parse(Manifest("1.0.1")).RootElement });
        Assert.Equal(HttpStatusCode.OK, save.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{versionId}/publish", etag))).StatusCode);
        Assert.Equal("Draft", (await JsonAsync(await checker.GetAsync($"/api/v1/connector-definitions/versions/{versionId}"))).GetProperty("status").GetString());
        var fresh = (await checker.GetAsync($"/api/v1/connector-definitions/versions/{versionId}")).Headers.ETag!.Tag;
        Assert.Equal(HttpStatusCode.NoContent, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{versionId}/publish", fresh))).StatusCode);

        var export = await checker.GetAsync($"/api/v1/connector-definitions/versions/{versionId}/export");
        Assert.Equal("application/json", export.Content.Headers.ContentType!.MediaType);
        var exported = await export.Content.ReadAsStringAsync();
        Assert.DoesNotContain(_tenant.TenantId.ToString(), exported, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("1.0.1", JsonDocument.Parse(exported).RootElement.GetProperty("version").GetString());

        // connections: a base URL refused by a fixed protection (a cloud metadata address; there is no host list) is a 400 with coded errors; a good one creates a draft
        // revision a second person activates
        var bad = await maker.PostAsJsonAsync("/api/v1/connections", new { definitionId, name = Key(), baseUrl = "https://169.254.169.254/", parameters = new { region = "eu" } });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("BASE_URL_PRIVATE_ADDRESS", (await JsonAsync(bad)).GetProperty("errors")[0].GetProperty("code").GetString());

        var connection = await maker.PostAsJsonAsync("/api/v1/connections", new { definitionId, name = Key(), description = "d", baseUrl = $"https://{AllowedHost}/v1", parameters = new { region = "eu" }, credentialTargetType = "HttpApi", credentialScopeName = "invoke", maxRecordsPerCall = 200 });
        Assert.Equal(HttpStatusCode.Created, connection.StatusCode);
        var connectionBody = await JsonAsync(connection);
        var connectionId = connectionBody.GetProperty("connectionId").GetGuid();
        var revisionId = connectionBody.GetProperty("revisionId").GetGuid();
        var revisionRead = await checker.GetAsync($"/api/v1/connections/revisions/{revisionId}");
        var revisionTag = revisionRead.Headers.ETag!.Tag;

        var ownActivate = await maker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/revisions/{revisionId}/activate", revisionTag));
        Assert.Equal(HttpStatusCode.Forbidden, ownActivate.StatusCode);
        Assert.Equal("MAKER_CHECKER", (await JsonAsync(ownActivate)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/revisions/{revisionId}/activate", null))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/revisions/{revisionId}/activate", revisionTag))).StatusCode);
        var detail = await JsonAsync(await checker.GetAsync($"/api/v1/connections/{connectionId}"));
        Assert.Equal(revisionId, detail.GetProperty("connection").GetProperty("activeRevisionId").GetGuid());

        // C18 (a): a PUT cannot change the base URL (the field is not part of the request)
        var rename = await maker.PutAsJsonAsync($"/api/v1/connections/{connectionId}", new { name = Key(), description = "x", baseUrl = "https://evil.example.org/" });
        Assert.Equal(HttpStatusCode.NoContent, rename.StatusCode);
        var after = await JsonAsync(await checker.GetAsync($"/api/v1/connections/{connectionId}"));
        Assert.Equal($"https://{AllowedHost}/v1", after.GetProperty("revisions")[0].GetProperty("baseUrl").GetString());

        // C27/C28: a test request returns 202 and a Pending row; reading it returns only the generic fields
        var test = await maker.PostAsJsonAsync($"/api/v1/connections/{connectionId}/tests", new { });
        Assert.Equal(HttpStatusCode.Accepted, test.StatusCode);
        var testBody = await JsonAsync(test);
        Assert.Equal("Pending", testBody.GetProperty("status").GetString());
        var testId = testBody.GetProperty("testId").GetGuid();
        var testRead = await JsonAsync(await checker.GetAsync($"/api/v1/connections/{connectionId}/tests/{testId}"));
        Assert.Equal(JsonValueKind.Null, testRead.GetProperty("resultCode").ValueKind);
        Assert.Equal(HttpStatusCode.Conflict, (await maker.PostAsJsonAsync($"/api/v1/connections/{connectionId}/tests", new { })).StatusCode);
    }

    /// <summary>C9: a literal secret in a manifest is a 400 whose body holds masked paths and codes only, never the secret; nothing is written.</summary>
    [Fact]
    public async Task LiteralSecret_Is400_WithoutTheSecretInTheBody()
    {
        using var admin = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        const string Secret = "Bearer sk-live-never-echo-this-0123456789";
        var before = await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE TenantId = @T", ("@T", _tenant.TenantId));

        var response = await admin.PostAsJsonAsync("/api/v1/connector-definitions", new { key = Key(), engine = "HttpApi", provider = "generic", displayName = "x", iconKey = "http", manifest = JsonDocument.Parse(Manifest(extraHeaderValue: Secret)).RootElement });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("sk-live", text, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, text, StringComparison.Ordinal);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal("MANIFEST_INVALID", body.GetProperty("code").GetString());
        Assert.Contains(body.GetProperty("errors").EnumerateArray(), e => e.GetProperty("code").GetString() == "LITERAL_SECRET" && e.GetProperty("path").GetString()!.StartsWith("$.headers", StringComparison.Ordinal));
        Assert.Equal(before, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitions WHERE TenantId = @T", ("@T", _tenant.TenantId)));
    }

    /// <summary>C2: tenant B gets the same status and the same problem (type, title, status) for tenant A's ids as for random ids, on every read and write route; nothing of A changes.</summary>
    [Fact]
    public async Task TenantIsolation_ForeignIdsLookLikeRandomIds()
    {
        await using var isolation = await TestSupport.IsolationLock.AcquireAsync(); // lock order: Settings (held by the class), then Isolation
        var tenantB = await PersonaTenant.CreateIsolationAsync();
        using var adminA = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        using var adminB = await ClientForAsync(tenantB, tenantB.Users["Admin"]);
        var created = await JsonAsync(await adminA.PostAsJsonAsync("/api/v1/connector-definitions", new { key = Key(), engine = "HttpApi", provider = "generic", displayName = "A", iconKey = "http", manifest = JsonDocument.Parse(Manifest()).RootElement }));
        var definitionId = created.GetProperty("definitionId").GetGuid();
        var versionId = created.GetProperty("definitionVersionId").GetGuid();
        var connection = await JsonAsync(await adminA.PostAsJsonAsync("/api/v1/connections", new { definitionId, name = Key(), baseUrl = $"https://{AllowedHost}/v1", parameters = new { region = "eu" } }));
        var connectionId = connection.GetProperty("connectionId").GetGuid();
        var revisionId = connection.GetProperty("revisionId").GetGuid();

        async Task<(HttpStatusCode Status, string Problem)> Call(HttpMethod method, string url, object? body = null, string? etag = "\"0000000000000000\"")
        {
            using var request = new HttpRequestMessage(method, url);
            if (etag is not null && url.EndsWith("/publish", StringComparison.Ordinal) | url.EndsWith("/activate", StringComparison.Ordinal))
            {
                request.Headers.TryAddWithoutValidation("If-Match", etag);
            }

            if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            using var response = await adminB.SendAsync(request);
            var text = await response.Content.ReadAsStringAsync();
            var problem = text.Length == 0 ? string.Empty : $"{JsonDocument.Parse(text).RootElement.GetProperty("type")}|{JsonDocument.Parse(text).RootElement.GetProperty("title")}|{JsonDocument.Parse(text).RootElement.GetProperty("status")}";
            return (response.StatusCode, problem);
        }

        var manifest = JsonDocument.Parse(Manifest()).RootElement;
        async Task<List<(HttpStatusCode, string)>> Probe(Guid d, Guid v, Guid c, Guid r) => new()
        {
            await Call(HttpMethod.Get, $"/api/v1/connector-definitions/{d}"),
            await Call(HttpMethod.Get, $"/api/v1/connector-definitions/versions/{v}"),
            await Call(HttpMethod.Get, $"/api/v1/connector-definitions/versions/{v}/export"),
            await Call(HttpMethod.Put, $"/api/v1/connector-definitions/{d}/draft", new { manifest }),
            await Call(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{v}/publish"),
            await Call(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{v}/deprecate"),
            await Call(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{v}/archive"),
            await Call(HttpMethod.Post, $"/api/v1/connector-definitions/{d}/archive"),
            await Call(HttpMethod.Get, $"/api/v1/connections/{c}"),
            await Call(HttpMethod.Get, $"/api/v1/connections/revisions/{r}"),
            await Call(HttpMethod.Put, $"/api/v1/connections/{c}", new { name = "x" }),
            await Call(HttpMethod.Put, $"/api/v1/connections/{c}/draft", new { baseUrl = $"https://{AllowedHost}/z" }),
            await Call(HttpMethod.Post, $"/api/v1/connections/revisions/{r}/activate"),
            await Call(HttpMethod.Post, $"/api/v1/connections/{c}/discard-draft"),
            await Call(HttpMethod.Post, $"/api/v1/connections/{c}/archive"),
            await Call(HttpMethod.Post, $"/api/v1/connections/{c}/tests", new { }),
            await Call(HttpMethod.Get, $"/api/v1/connections/{c}/tests/{Guid.NewGuid()}"),
        };

        var foreign = await Probe(definitionId, versionId, connectionId, revisionId);
        var random = await Probe(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        Assert.Equal(random, foreign);
        Assert.All(foreign, f => Assert.Equal(HttpStatusCode.NotFound, f.Item1));

        Assert.DoesNotContain(connectionId.ToString(), await (await adminB.GetAsync("/api/v1/connections?includeArchived=true")).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(definitionId.ToString(), await (await adminB.GetAsync("/api/v1/connector-definitions?includeArchived=true")).Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Draft", await ScalarTextAsync("SELECT Status FROM connectors.ConnectorDefinitionVersions WHERE DefinitionVersionId = @I", versionId));
        Assert.Equal("Draft", await ScalarTextAsync("SELECT Status FROM connectors.ConnectionRevisions WHERE RevisionId = @I", revisionId));
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C", ("@C", connectionId)));
    }

    /// <summary>C14: an import body above 2 MiB is 413 before it is read; a body just inside is read and refused on its content.</summary>
    [Fact]
    public async Task ImportBodyLimit_Is413Above2MiB()
    {
        using var admin = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        foreach (var route in new[] { "openapi", "postman", "manifest" })
        {
            var tooBig = new StringContent(JsonSerializer.Serialize(new { content = new string('x', 3 * 1024 * 1024), key = Key() }), Encoding.UTF8, "application/json");
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await admin.PostAsync($"/api/v1/connector-definitions/import/{route}", tooBig)).StatusCode);
        }

        var inside = new StringContent(JsonSerializer.Serialize(new { content = "not an openapi document", key = Key() }), Encoding.UTF8, "application/json");
        var response = await admin.PostAsync("/api/v1/connector-definitions/import/openapi", inside);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    /// <summary>C14 (Q9): the limit is exact at the route: a body of exactly 2 MiB (2,097,152 bytes) is read and refused on its content (400), one byte more is 413; the same for each of the three import routes.</summary>
    [Fact]
    public async Task ImportBodyLimit_IsExactAt2MiB()
    {
        using var admin = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        const int Limit = 2 * 1024 * 1024;
        foreach (var route in new[] { "openapi", "postman", "manifest" })
        {
            string Body(int total)
            {
                var shell = JsonSerializer.Serialize(new { content = string.Empty, key = Key() });
                return JsonSerializer.Serialize(new { content = new string('x', total - Encoding.UTF8.GetByteCount(shell)), key = Key() });
            }

            var exact = Body(Limit);
            Assert.Equal(Limit, Encoding.UTF8.GetByteCount(exact));
            var accepted = await admin.PostAsync($"/api/v1/connector-definitions/import/{route}", new StringContent(exact, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, accepted.StatusCode); // read and refused on its content, not on its size

            var over = Body(Limit + 1);
            Assert.Equal(Limit + 1, Encoding.UTF8.GetByteCount(over));
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await admin.PostAsync($"/api/v1/connector-definitions/import/{route}", new StringContent(over, Encoding.UTF8, "application/json"))).StatusCode);
        }
    }

    /// <summary>C14, C15: an OpenAPI import over HTTP returns the draft ids, the connection hint and the skipped operations; an alias bomb is a 400 with its code.</summary>
    [Fact]
    public async Task OpenApiImport_OverHttp()
    {
        using var admin = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        var text = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "petstore.openapi.json"));
        var response = await admin.PostAsJsonAsync("/api/v1/connector-definitions/import/openapi", new { content = text, key = Key() });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonAsync(response);
        Assert.Equal("https://petstore.example.test/v1", body.GetProperty("hint").GetProperty("baseUrl").GetString());
        Assert.Equal(2, body.GetProperty("skipped").GetArrayLength());
        Assert.Matches("^[0-9A-F]{16}$", body.GetProperty("rowVersion").GetString()!.ToUpperInvariant());

        var bomb = await admin.PostAsJsonAsync("/api/v1/connector-definitions/import/openapi", new { content = "openapi: 3.0.0\na: &x [1]\nb: *x\n", key = Key() });
        Assert.Equal(HttpStatusCode.BadRequest, bomb.StatusCode);
        Assert.Equal("IMPORT_YAML_ALIASES_NOT_SUPPORTED", (await JsonAsync(bomb)).GetProperty("code").GetString());
    }

    /// <summary>C27: the Platform API host holds no data-source client: the HTTP engine's and the legacy connector's named clients are not configured, no connector registry and no Credential Broker client resolve.</summary>
    [Fact]
    public void NoDataSourceEgress()
    {
        var services = _factory.Services;
        var clients = (Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.Extensions.Http.HttpClientFactoryOptions>?)services.GetService(typeof(Microsoft.Extensions.Options.IOptionsMonitor<Microsoft.Extensions.Http.HttpClientFactoryOptions>));
        foreach (var name in new[] { "AgentToolkit.HttpEngine", AgentPlatform.AgentToolkit.Infrastructure.ExternalServices.HttpApiConnector.HttpClientName })
        {
            var options = clients?.Get(name);
            Assert.True(options is null || (options.HttpClientActions.Count == 0 && options.HttpMessageHandlerBuilderActions.Count == 0), $"named client {name} is configured in the Platform API");
        }

        Assert.Null(services.GetService(typeof(AgentPlatform.AgentToolkit.Application.Interfaces.IConnectorRegistry)));
        // The connector services depend on no HTTP or Credential Broker type (the Gateway's other features, such as Assets, bring their own broker client;
        // the connector path never uses one): inspect the constructors of the real resolved services.
        using var scope = services.CreateScope();
        foreach (var service in new object[]
        {
            scope.ServiceProvider.GetRequiredService<AgentPlatform.AgentCatalog.Application.Connectors.IConnectionService>(),
            scope.ServiceProvider.GetRequiredService<AgentPlatform.AgentCatalog.Application.Connectors.IConnectorDefinitionService>(),
        })
        {
            var parameters = service.GetType().GetConstructors().Single().GetParameters();
            Assert.DoesNotContain(parameters, p => p.ParameterType.Name.Contains("Broker", StringComparison.OrdinalIgnoreCase)
                || p.ParameterType.Name.Contains("HttpClient", StringComparison.OrdinalIgnoreCase)
                || p.ParameterType.Namespace?.StartsWith("System.Net", StringComparison.Ordinal) == true);
        }
    }

    /// <summary>Part 2 item 0: PUT /api/v1/tools/{id}/draft accepts connectorDefinitionVersionId, connectionId, definitionOperationKey and maxRecordsPerCall and the saved version row holds the pin; a partial pin is a 400; a foreign pin is a 400.</summary>
    [Fact]
    public async Task ToolDraft_PinFields_AreMappedToThePin()
    {
        var second = await _held.SecondAsync("Admin");
        using var maker = await ClientForAsync(_tenant, _tenant.Users["Admin"]);
        using var checker = await ClientForAsync(_tenant, second);
        var created = await JsonAsync(await maker.PostAsJsonAsync("/api/v1/connector-definitions", new { key = Key(), engine = "HttpApi", provider = "generic", displayName = "Pin API", iconKey = "http", manifest = JsonDocument.Parse(Manifest()).RootElement }));
        var definitionId = created.GetProperty("definitionId").GetGuid();
        var versionId = created.GetProperty("definitionVersionId").GetGuid();
        var etag = (await checker.GetAsync($"/api/v1/connector-definitions/versions/{versionId}")).Headers.ETag!.Tag;
        Assert.Equal(HttpStatusCode.NoContent, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{versionId}/publish", etag))).StatusCode);
        var connection = await JsonAsync(await maker.PostAsJsonAsync("/api/v1/connections", new { definitionId, name = Key(), baseUrl = $"https://{AllowedHost}/v1", parameters = new { region = "eu" }, credentialTargetType = "HttpApi", credentialScopeName = "invoke", maxRecordsPerCall = 200 }));
        var connectionId = connection.GetProperty("connectionId").GetGuid();
        var revisionId = connection.GetProperty("revisionId").GetGuid();
        var revisionTag = (await checker.GetAsync($"/api/v1/connections/revisions/{revisionId}")).Headers.ETag!.Tag;
        Assert.Equal(HttpStatusCode.NoContent, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/revisions/{revisionId}/activate", revisionTag))).StatusCode);

        var tool = await JsonAsync(await maker.PostAsJsonAsync("/api/v1/tools", new { name = Key(), description = "Reads a user." }));
        var toolId = tool.GetProperty("toolId").GetGuid();

        var partial = await maker.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new { connectorType = "HttpApi", operationConfigJson = "{}", inputSchemaJson = "{}", sideEffect = "ReadOnly", connectionId });
        Assert.Equal(HttpStatusCode.BadRequest, partial.StatusCode);

        var foreign = await maker.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new { connectorType = "HttpApi", operationConfigJson = "{}", inputSchemaJson = "{}", sideEffect = "ReadOnly", connectorDefinitionVersionId = Guid.NewGuid(), connectionId, definitionOperationKey = "get_user" });
        Assert.Equal(HttpStatusCode.BadRequest, foreign.StatusCode);

        var saved = await maker.PutAsJsonAsync($"/api/v1/tools/{toolId}/draft", new { connectorType = "HttpApi", operationConfigJson = "{}", inputSchemaJson = "{}", sideEffect = "ReadOnly", connectorDefinitionVersionId = versionId, connectionId, definitionOperationKey = "get_user", maxRecordsPerCall = 5 });
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var toolVersionId = (await JsonAsync(saved)).GetProperty("toolVersionId").GetGuid();
        Assert.Equal(versionId.ToString(), await ScalarTextAsync("SELECT CONVERT(NVARCHAR(40), ConnectorDefinitionVersionId) FROM agents.ToolVersions WHERE ToolVersionId = @I", toolVersionId), ignoreCase: true);
        Assert.Equal(connectionId.ToString(), await ScalarTextAsync("SELECT CONVERT(NVARCHAR(40), ConnectionId) FROM agents.ToolVersions WHERE ToolVersionId = @I", toolVersionId), ignoreCase: true);
        Assert.Equal("get_user", await ScalarTextAsync("SELECT DefinitionOperationKey FROM agents.ToolVersions WHERE ToolVersionId = @I", toolVersionId));
        Assert.Equal("5", await ScalarTextAsync("SELECT CONVERT(NVARCHAR(10), MaxRecordsPerCall) FROM agents.ToolVersions WHERE ToolVersionId = @I", toolVersionId));
    }

    private static async Task<string> ScalarTextAsync(string sql, Guid id)
    {
        await using var connection = new Microsoft.Data.SqlClient.SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@I", id);
        return Convert.ToString(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture)!;
    }
}
