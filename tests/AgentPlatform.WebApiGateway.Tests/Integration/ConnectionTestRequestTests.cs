// File: ConnectionTestRequestTests.cs
// Control W11 of the connection wizard threat model (docs/architecture/threat-models/connection-wizard.md 5.3): the request side of a credentialed test, over HTTP against the REAL
// Platform API host (real JWT validation, database personas, the real ConnectionService and SQL store, the shared audit component writing audit.AuditEvents):
//   * a test uses GET (the default) or HEAD only (400 TEST_METHOD_NOT_ALLOWED);
//   * a test request path is validated as hard as a request target (400 TEST_PATH_INVALID, the text never echoed): dot segments, double slash, backslash, '@', '#', encoded traversal,
//     over-long paths, too many or oddly named query pairs, secret-like query names and values, and the name of the parameter the manifest's credential occupies;
//   * a valid request is accepted (202) and stores only the ids, the kind, the method and the path (the Runner clears the path when the row completes);
//   * the limits: one open test per connection (409, as before), 10 per tenant per minute (429, as before), and the NEW 10 per requesting user per rolling 10 minutes and 20 per
//     connection per rolling hour (429 with code TEST_RATE_LIMITED);
//   * every request and every refusal is audited as connectors.test.requested (the refusal code, never the path).
// Queue step 16: every test holds the fixed Test Settings tenant through HeldTenants (InitializeAsync and DisposeAsync): the subject is the per-user, per-connection and per-tenant request limits,
// which are counted from the tenant's own rows; the second Admin is the fixed Maker+Checker user granted the Admin persona. The definition keys and connection names carry the "tst" prefix.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The request side of a credentialed test over HTTP; see this file's header.</summary>
public sealed class ConnectionTestRequestTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string AllowedHost = "api.example.test";

    private readonly WebApplicationFactory<Program> _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _tenant = null!;

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real, running Platform API host.</param>
    public ConnectionTestRequestTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Holds the fixed Test Settings tenant with one user per persona (the per-tenant, per-user and per-connection limits are counted from the tenant's own rows).</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync();
        _tenant = _held.Tenant;
    }

    /// <summary>Releases the held tenant (the test requests are cleared and the tenant is reset).</summary>
    /// <returns>A task that completes when the lock is released.</returns>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    private async Task<HttpClient> ClientForAsync(Guid userId)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId, _tenant.TenantId));
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken);
        client.DefaultRequestHeaders.Add("Idempotency-Key", Guid.NewGuid().ToString());
        return client;
    }

    private static string Manifest(object auth) => JsonSerializer.Serialize(new
    {
        manifestVersion = 1, engine = "HttpApi", provider = "generic", version = "1.0.0",
        display = new { name = "Users", description = "Reads users.", iconKey = "http" },
        auth,
        connectionParameters = new { type = "object", properties = new { }, additionalProperties = false },
        operations = new[] { new { key = "get_user", displayName = "Get user", category = "Users", description = "One user.", http = new { method = "GET", path = "/users/{id}", recordsPath = "" }, parameters = new[] { new { name = "id", @in = "path", type = "string", required = true } } } },
    });

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    /// <summary>Creates a published definition (maker, then a second Admin publishes) and a connection with a Draft revision; returns the connection id and the maker's client.</summary>
    private async Task<(Guid ConnectionId, Guid RevisionId, HttpClient Maker)> NewConnectionAsync(object? auth = null)
    {
        var second = await _held.SecondAsync("Admin");
        var maker = await ClientForAsync(_tenant.Users["Admin"]);
        using var checker = await ClientForAsync(second);
        var key = FixedTestData.UniqueName("def");
        var created = await maker.PostAsJsonAsync("/api/v1/connector-definitions", new { key, engine = "HttpApi", provider = "generic", displayName = "Users API", description = "d", iconKey = "http", manifest = JsonDocument.Parse(Manifest(auth ?? new { type = "none" })).RootElement });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonAsync(created);
        var definitionId = body.GetProperty("definitionId").GetGuid();
        var versionId = body.GetProperty("definitionVersionId").GetGuid();
        var etag = (await checker.GetAsync($"/api/v1/connector-definitions/versions/{versionId}")).Headers.ETag!.Tag;
        using var publish = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{versionId}/publish");
        publish.Headers.TryAddWithoutValidation("If-Match", etag);
        Assert.Equal(HttpStatusCode.NoContent, (await checker.SendAsync(publish)).StatusCode);

        var connection = await maker.PostAsJsonAsync("/api/v1/connections", new { definitionId, name = FixedTestData.UniqueName("conn"), description = "d", baseUrl = $"https://{AllowedHost}/v1", credentialTargetType = "HttpApi", credentialScopeName = "invoke" });
        Assert.Equal(HttpStatusCode.Created, connection.StatusCode);
        var connectionBody = await JsonAsync(connection);
        return (connectionBody.GetProperty("connectionId").GetGuid(), connectionBody.GetProperty("revisionId").GetGuid(), maker);
    }

    private static async Task<(HttpStatusCode Status, string? Code)> RequestAsync(HttpClient client, Guid connectionId, object body)
    {
        var response = await client.PostAsJsonAsync($"/api/v1/connections/{connectionId}/tests", body);
        var json = response.IsSuccessStatusCode ? default : await JsonAsync(response);
        return (response.StatusCode, json.ValueKind == JsonValueKind.Object && json.TryGetProperty("code", out var code) ? code.GetString() : null);
    }

    private static async Task<long> CountAsync(string sql, params (string Name, object Value)[] parameters) => await PersonaTenant.ScalarAsync(sql, parameters);

    /// <summary>Inserts finished tests (older than a minute, so the tenant limit does not see them) to build up a user or connection count without waiting.</summary>
    private static async Task InsertFinishedTestsAsync(Guid tenantId, Guid connectionId, Guid revisionId, Guid requestedBy, int count, int minutesAgo)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        for (var i = 0; i < count; i++)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = @"INSERT INTO connectors.ConnectionTests (TenantId, ConnectionId, RevisionId, RequestedBy, RequestedAt, Status, ClaimedAt, CompletedAt, ResultCode, HttpStatus, ElapsedMs)
                                    VALUES (@T, @C, @R, @U, DATEADD(MINUTE, -@M, SYSUTCDATETIME()), N'Completed', DATEADD(MINUTE, -@M, SYSUTCDATETIME()), DATEADD(MINUTE, -@M, SYSUTCDATETIME()), N'OK', 200, 5);";
            command.Parameters.AddWithValue("@T", tenantId);
            command.Parameters.AddWithValue("@C", connectionId);
            command.Parameters.AddWithValue("@R", revisionId);
            command.Parameters.AddWithValue("@U", requestedBy);
            command.Parameters.AddWithValue("@M", minutesAgo);
            await command.ExecuteNonQueryAsync();
        }
    }

    /// <summary>W11: only GET (the default) and HEAD are accepted; any other method is 400 TEST_METHOD_NOT_ALLOWED and inserts nothing; an accepted HEAD stores kind, method and path.</summary>
    [Fact]
    public async Task OnlyGetOrHead()
    {
        var (connectionId, _, maker) = await NewConnectionAsync();
        using var _ = maker;

        foreach (var method in new[] { "POST", "PUT", "DELETE", "PATCH", "OPTIONS", "TRACE" })
        {
            Assert.Equal((HttpStatusCode.BadRequest, "TEST_METHOD_NOT_ALLOWED"), await RequestAsync(maker, connectionId, new { kind = "testRequest", method, path = "/users/1" }));
        }

        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C;", ("@C", connectionId)));

        Assert.Equal((HttpStatusCode.Accepted, null), await RequestAsync(maker, connectionId, new { kind = "testRequest", method = "head", path = "/users/1?page=2" }));
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C AND Kind = N'TestRequest' AND RequestMethod = N'HEAD' AND RequestPath = N'/users/1?page=2' AND Status = N'Pending';", ("@C", connectionId)));
    }

    /// <summary>W11: a plain reachability request (no body, as before) is accepted and keeps Kind Reachability with no method or path.</summary>
    [Fact]
    public async Task Reachability_KeepsWorking_WithoutABody()
    {
        var (connectionId, _, maker) = await NewConnectionAsync();
        using var _ = maker;

        var response = await maker.PostAsync($"/api/v1/connections/{connectionId}/tests", null);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C AND Kind = N'Reachability' AND RequestMethod IS NULL AND RequestPath IS NULL;", ("@C", connectionId)));
    }

    /// <summary>W11: hostile or malformed paths are all refused with TEST_PATH_INVALID, the code is the only thing echoed, and nothing is inserted.</summary>
    /// <param name="path">The submitted path.</param>
    [Theory]
    [InlineData("users/1")]
    [InlineData("//evil.example.org/x")]
    [InlineData("/a/../b")]
    [InlineData("/a/./b")]
    [InlineData("/a//b")]
    [InlineData("/a/%2e%2e/b")]
    [InlineData("/a/%252e%252e/b")]
    [InlineData("/a/b%2Fc")]
    [InlineData("/a\\b")]
    [InlineData("/a@b")]
    [InlineData("/a#frag")]
    [InlineData("/a b")]
    [InlineData("/a%zz")]
    [InlineData("/a%")]
    [InlineData("")]
    [InlineData("/a?")]
    [InlineData("/a?=1")]
    [InlineData("/a?n a=1")]
    [InlineData("/a?x=1&&y=2")]
    public async Task PathRules(string path)
    {
        var (connectionId, _, maker) = await NewConnectionAsync();
        using var _ = maker;

        var response = await maker.PostAsJsonAsync($"/api/v1/connections/{connectionId}/tests", new { kind = "testRequest", path });
        var text = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("TEST_PATH_INVALID", JsonDocument.Parse(text).RootElement.GetProperty("code").GetString());
        if (path.Length > 3)
        {
            Assert.DoesNotContain(path, text, StringComparison.Ordinal);
        }

        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C;", ("@C", connectionId)));
    }

    /// <summary>W11: a path longer than 1,024 characters and a query with more than 20 pairs are refused; a value over 256 characters is refused.</summary>
    [Fact]
    public async Task PathRules_Limits()
    {
        var (connectionId, _, maker) = await NewConnectionAsync();
        using var _ = maker;

        Assert.Equal((HttpStatusCode.BadRequest, "TEST_PATH_INVALID"), await RequestAsync(maker, connectionId, new { kind = "testRequest", path = "/" + new string('a', 1030) }));
        Assert.Equal((HttpStatusCode.BadRequest, "TEST_PATH_INVALID"), await RequestAsync(maker, connectionId, new { kind = "testRequest", path = "/a?" + string.Join('&', Enumerable.Range(0, 21).Select(i => "p" + i + "=1")) }));
        Assert.Equal((HttpStatusCode.BadRequest, "TEST_PATH_INVALID"), await RequestAsync(maker, connectionId, new { kind = "testRequest", path = "/a?p=" + new string('v', 257) }));
        Assert.Equal((HttpStatusCode.Accepted, null), await RequestAsync(maker, connectionId, new { kind = "testRequest", path = "/a?" + string.Join('&', Enumerable.Range(0, 20).Select(i => "p" + i + "=1")) }));
    }

    /// <summary>W11: a secret-like query name (token, api_key, password, signature...) or a secret-shaped value (a JWT, a Bearer text) is refused; nothing secret is stored.</summary>
    [Fact]
    public async Task SecretLikeQuery_Refused()
    {
        var (connectionId, _, maker) = await NewConnectionAsync();
        using var _ = maker;
        var jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2lnbmF0dXJl";

        foreach (var path in new[]
        {
            "/users?token=abc", "/users?api_key=abc", "/users?apikey=abc", "/users?password=abc", "/users?secret=abc", "/users?sig=abc", "/users?signature=abc", "/users?auth=abc",
            "/users?q=" + jwt, "/users?q=Bearer%20abcdef", "/users/" + jwt,
        })
        {
            Assert.Equal((HttpStatusCode.BadRequest, "TEST_PATH_INVALID"), await RequestAsync(maker, connectionId, new { kind = "testRequest", path }));
        }

        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM connectors.ConnectionTests WHERE ConnectionId = @C;", ("@C", connectionId)));
        Assert.Equal((HttpStatusCode.Accepted, null), await RequestAsync(maker, connectionId, new { kind = "testRequest", path = "/users?page=2&limit=10" }));
    }

    /// <summary>W11: a query parameter that is the very name the manifest's credential occupies (apiKey in the query) is refused: a typed value there is the credential-confusion case.</summary>
    [Fact]
    public async Task CredentialParameterName_Refused()
    {
        var (connectionId, _, maker) = await NewConnectionAsync(new { type = "apiKey", placement = new { @in = "query", name = "sessionid" } });
        using var _ = maker;

        Assert.Equal((HttpStatusCode.BadRequest, "TEST_PATH_INVALID"), await RequestAsync(maker, connectionId, new { kind = "testRequest", path = "/users?sessionid=1" }));
        Assert.Equal((HttpStatusCode.BadRequest, "TEST_PATH_INVALID"), await RequestAsync(maker, connectionId, new { kind = "testRequest", path = "/users?SessionId=1" }));
        Assert.Equal((HttpStatusCode.Accepted, null), await RequestAsync(maker, connectionId, new { kind = "testRequest", path = "/users?page=1" }));
    }

    /// <summary>W11: an unknown kind is refused (TEST_KIND_INVALID); sampleRequest is accepted by this route since part A2 and needs a URL under the base URL (SAMPLE_URL_NOT_UNDER_BASE_URL without one).</summary>
    [Fact]
    public async Task UnknownKind_Refused()
    {
        var (connectionId, _, maker) = await NewConnectionAsync();
        using var _ = maker;

        Assert.Equal((HttpStatusCode.BadRequest, "TEST_KIND_INVALID"), await RequestAsync(maker, connectionId, new { kind = "exploit", path = "/x" }));
        Assert.Equal((HttpStatusCode.BadRequest, "SAMPLE_URL_NOT_UNDER_BASE_URL"), await RequestAsync(maker, connectionId, new { kind = "sampleRequest", path = "/x" }));
    }

    /// <summary>W11: a user who already requested 10 tests in the last 10 minutes gets 429 with code TEST_RATE_LIMITED; another user is not affected.</summary>
    [Fact]
    public async Task PerUserLimit_429()
    {
        var (connectionId, revisionId, maker) = await NewConnectionAsync();
        using var _ = maker;
        await InsertFinishedTestsAsync(_tenant.TenantId, connectionId, revisionId, _tenant.Users["Admin"], 10, minutesAgo: 5);

        var limited = await RequestAsync(maker, connectionId, new { kind = "reachability" });

        Assert.Equal((HttpStatusCode)429, limited.Status);
        Assert.Equal("TEST_RATE_LIMITED", limited.Code);

        var other = await _held.SecondAsync("Admin");
        using var otherClient = await ClientForAsync(other);
        Assert.Equal((HttpStatusCode.Accepted, null), await RequestAsync(otherClient, connectionId, new { kind = "reachability" }));
    }

    /// <summary>W11: a connection that already received 20 tests in the last hour gets 429 with code TEST_RATE_LIMITED whoever asks; an older count does not block.</summary>
    [Fact]
    public async Task PerConnectionLimit_429()
    {
        var (connectionId, revisionId, maker) = await NewConnectionAsync();
        using var _ = maker;
        var other = await _held.SecondAsync("Admin");
        await InsertFinishedTestsAsync(_tenant.TenantId, connectionId, revisionId, other, 20, minutesAgo: 30);

        var limited = await RequestAsync(maker, connectionId, new { kind = "reachability" });
        Assert.Equal(((HttpStatusCode)429, "TEST_RATE_LIMITED"), limited);

        var (second, secondRevision, secondMaker) = await NewConnectionAsync();
        using var __ = secondMaker;
        await InsertFinishedTestsAsync(_tenant.TenantId, second, secondRevision, other, 20, minutesAgo: 90);
        Assert.Equal((HttpStatusCode.Accepted, null), await RequestAsync(secondMaker, second, new { kind = "reachability" }));
    }

    /// <summary>The C29 limits are unchanged: a second request while one is open is 409.</summary>
    [Fact]
    public async Task OneOpenTestPerConnection_409()
    {
        var (connectionId, _, maker) = await NewConnectionAsync();
        using var _ = maker;

        Assert.Equal((HttpStatusCode.Accepted, null), await RequestAsync(maker, connectionId, new { kind = "reachability" }));
        Assert.Equal(HttpStatusCode.Conflict, (await RequestAsync(maker, connectionId, new { kind = "reachability" })).Status);
    }

    /// <summary>W14 (Platform API part): every request and every refusal is audited as connectors.test.requested with ids and the refusal code only; the path never appears.</summary>
    [Fact]
    public async Task EveryRequestAndRefusal_IsAudited()
    {
        var (connectionId, _, maker) = await NewConnectionAsync();
        using var _ = maker;
        const string marker = "/zz-unique-path-marker-9d1f";

        await RequestAsync(maker, connectionId, new { kind = "testRequest", method = "POST", path = marker });   // Denied TEST_METHOD_NOT_ALLOWED
        await RequestAsync(maker, connectionId, new { kind = "testRequest", path = marker + "/../x" });          // Denied TEST_PATH_INVALID
        await RequestAsync(maker, connectionId, new { kind = "testRequest", path = marker });                    // Granted
        await RequestAsync(maker, connectionId, new { kind = "testRequest", path = marker });                    // Denied TEST_ALREADY_OPEN

        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT Outcome, ReasonCode, JSON_VALUE(Attributes, '$.kind'), JSON_VALUE(Attributes, '$.revisionState'), JSON_VALUE(Attributes, '$.expectedCredentialMode'), Attributes
                                FROM audit.AuditEvents WHERE EventType = N'connectors.test.requested' AND JSON_VALUE(Attributes, '$.connectionId') = @C ORDER BY Sequence;";
        command.Parameters.AddWithValue("@C", connectionId.ToString("D"));
        var rows = new List<(string Outcome, string? Reason, string? Kind, string? State, string? Mode, string Raw)>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add((reader.GetValue(0).ToString()!, reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetString(4), reader.GetString(5)));
        }

        // WA-F09: the REQUIRED Granted record is written BEFORE the row is inserted, so a request that then meets a state limit (here: a test is already open) leaves its Granted record
        // followed by a Denied record that carries the SAME test id (an audit trail can over-record, never under-record).
        Assert.Equal(new[] { "Denied:TEST_METHOD_NOT_ALLOWED", "Denied:TEST_PATH_INVALID", "Granted:-", "Granted:-", "Denied:TEST_ALREADY_OPEN" }, rows.Select(r => r.Outcome + ":" + (r.Reason ?? "-")).ToArray());
        Assert.Equal(System.Text.Json.JsonDocument.Parse(rows[3].Raw).RootElement.GetProperty("testId").GetString(), System.Text.Json.JsonDocument.Parse(rows[4].Raw).RootElement.GetProperty("testId").GetString());
        Assert.All(rows, r => Assert.DoesNotContain("zz-unique-path-marker", r.Raw, StringComparison.Ordinal));
        var granted = rows[2];
        Assert.Equal(("testrequest", "Draft"), (granted.Kind, granted.State));
        Assert.Contains(granted.Mode, new[] { "HostNotAllowed", "Used", "Unknown" });
    }

    /// <summary>W12/W22 (server side, binding rule): a test that ran without its credential carries the plain sentence that the credential goes only to the destination of an approved connection
    /// (old rows with the retired NoAllowedHosts mode read the same); a test that used it carries none.</summary>
    [Fact]
    public async Task TestReadBack_CarriesThePlainMessage_WhenTheCredentialWasWithheld()
    {
        var (connectionId, revisionId, maker) = await NewConnectionAsync();
        using var _ = maker;

        async Task<Guid> FinishedAsync(string mode)
        {
            var testId = Guid.NewGuid();
            await using var connection = new SqlConnection(TestSupport.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"INSERT INTO connectors.ConnectionTests (TestId, TenantId, ConnectionId, RevisionId, RequestedBy, RequestedAt, Status, ClaimedAt, CompletedAt, ResultCode, HttpStatus, ElapsedMs, CredentialMode)
                                    VALUES (@I, @T, @C, @R, @U, DATEADD(HOUR, -3, SYSUTCDATETIME()), N'Completed', SYSUTCDATETIME(), SYSUTCDATETIME(), N'HTTP_STATUS', 401, 5, @M);";
            command.Parameters.AddWithValue("@I", testId);
            command.Parameters.AddWithValue("@T", _tenant.TenantId);
            command.Parameters.AddWithValue("@C", connectionId);
            command.Parameters.AddWithValue("@R", revisionId);
            command.Parameters.AddWithValue("@U", _tenant.Users["Admin"]);
            command.Parameters.AddWithValue("@M", mode);
            await command.ExecuteNonQueryAsync();
            return testId;
        }

        var notAllowed = await JsonAsync(await maker.GetAsync($"/api/v1/connections/{connectionId}/tests/{await FinishedAsync("HostNotAllowed")}"));
        var noList = await JsonAsync(await maker.GetAsync($"/api/v1/connections/{connectionId}/tests/{await FinishedAsync("NoAllowedHosts")}"));
        var used = await JsonAsync(await maker.GetAsync($"/api/v1/connections/{connectionId}/tests/{await FinishedAsync("Used")}"));

        const string Expected = "Credential invoke was not sent: it goes only to the destination of an approved connection (submit this connection for approval first, and keep its destination unchanged while another approved connection uses the credential).";
        Assert.Equal(Expected, notAllowed.GetProperty("credentialMessage").GetString());
        Assert.Equal(Expected, noList.GetProperty("credentialMessage").GetString());
        Assert.Equal(JsonValueKind.Null, used.GetProperty("credentialMessage").ValueKind);
        Assert.Equal("HostNotAllowed", notAllowed.GetProperty("credentialMode").GetString());
    }
}
