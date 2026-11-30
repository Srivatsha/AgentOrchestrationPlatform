// File: ConnectionDataHttpTests.cs
// The Data tab's routes and the query tests (build-project-connections-b D3, D4, slice B3a) over HTTP against the REAL Platform API host: real JWT validation, database personas, the real data and
// query test services over the real SQL stores and triggers, and the shared audit component writing audit.AuditEvents (the service-level proofs are in the AgentCatalog suite). Proven here:
//   * the JSON shapes the Console builds on (data-items, queries/check, the save result, query-tests POST and GET), each with the status codes of D3;
//   * SQL and reads-from are hidden from a Viewer (agents.view only) and shown to an Admin (SE-B14);
//   * the data saves audit catalog.connection.draft-saved with variant "data", the action, key, key count and item count (a refused save is a Denied row with its code) and NO audit row of the
//     tenant, of any type, holds the SQL text or a sample value (SE-B09);
//   * the query test request: 202 { jobId } with Cache-Control: no-store, the same header on the GET, 409 CONNECTION_NOT_ACTIVE with no job, 400 QUERY_INVALID with a Denied row, another user with
//     connectors.manage gets 404 and a Viewer 403 (SE-B16), and an audit store that is down answers 503 and inserts no job (SE-B09).
// Queue step 16: every test holds the fixed Test Settings tenant through HeldTenants (InitializeAsync and DisposeAsync): the audit proofs read the tenant's whole trail ("no row carries a
// value"), so they read from the time of the hold, and the query test limits are counted from the tenant's rows. The second Admin is the fixed Maker+Checker user granted the Admin persona.
// Connection names carry the "tst-" prefix.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The Data tab routes and the query tests over HTTP.</summary>
public sealed class ConnectionDataHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IAsyncLifetime
{
    private const string VendorQuery = "SELECT VendorId, Name FROM dbo.Vendors WHERE VendorId = @id";

    private const string Proposal = """
        {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1.0.0","display":{"name":"proposal","description":"d"},"auth":{"type":"databaseLogin"},
         "operations":[
          {"key":"read_orders","displayName":"Read Orders","description":"Reads rows of dbo.Orders (read-only).","kind":"readTable","object":{"schema":"dbo","name":"Orders"},
           "columns":[{"name":"OrderId","type":"int"},{"name":"Supplier","type":"nvarchar"}],"keyColumns":["OrderId"]}]}
        """;

    private readonly PrincipalKindHttpTests.PlatformFactory _fixture;
    private readonly WebApplicationFactory<Program> _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _tenant = null!;

    /// <summary>A fixed set of registered engines: HttpApi and Relational with the SqlServer provider.</summary>
    private sealed class PinnedEngines : IRegisteredEngineSource
    {
        /// <inheritdoc/>
        public Task<RegisteredEngines> GetAsync(CancellationToken cancellationToken) =>
            Task.FromResult(new RegisteredEngines(new Dictionary<string, IReadOnlySet<string>>
            {
                ["HttpApi"] = new HashSet<string> { "generic" },
                ["Relational"] = new HashSet<string> { "SqlServer" },
            }));
    }

    /// <summary>Creates the class over a host that registers the Relational engine.</summary>
    /// <param name="fixture">The real Platform API host.</param>
    public ConnectionDataHttpTests(PrincipalKindHttpTests.PlatformFactory fixture)
    {
        _fixture = fixture;
        _factory = fixture.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IRegisteredEngineSource>();
            services.AddScoped<IRegisteredEngineSource>(_ => new PinnedEngines());
        }));
    }

    /// <summary>Holds the fixed Test Settings tenant with one user per persona (the audit trail of the tenant and its query test limits are read whole).</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync();
        _tenant = _held.Tenant;
    }

    /// <summary>Releases the held tenant (the jobs are cleared and the tenant is reset).</summary>
    /// <returns>A task that completes when the lock is released.</returns>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    /// <summary>Test helper: client for.</summary>
    private async Task<HttpClient> ClientForAsync(Guid userId, WebApplicationFactory<Program>? factory = null)
    {
        var client = (factory ?? _factory).CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId, _tenant.TenantId));
        response.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken);
        return client;
    }

    /// <summary>Runs one statement on the test database (a test oracle that plays the Runner).</summary>
    private static async Task ExecuteAsync(string sql, params (string Name, object Value)[] parameters)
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

    /// <summary>Test helper: json.</summary>
    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    /// <summary>Test helper: code.</summary>
    private static string Code(JsonElement problem) => problem.TryGetProperty("code", out var code) ? code.GetString()! : string.Empty;

    /// <summary>Test helper: with if match.</summary>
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

    private static readonly object Relational = new { server = "db1.example.test", port = 1433, database = "DemoLab", encryptMode = "Mandatory" };

    /// <summary>Creates a SQL Server connection through the wizard (a Draft only).</summary>
    private static async Task<(Guid ConnectionId, string Name)> CreateAsync(HttpClient maker)
    {
        var name = FixedTestData.UniqueName("d");
        var created = await maker.PostAsJsonAsync("/api/v1/connections/wizard", new { typeKey = "sql-server", name, description = "d", credentialScopeName = "db-read", relational = Relational });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        return ((await JsonAsync(created)).GetProperty("connectionId").GetGuid(), name);
    }

    /// <summary>Creates a SQL Server connection, runs a Discover (the test plays the Runner), ticks read_orders, submits and has a second Admin approve it: ACTIVE with one table.</summary>
    private static async Task<Guid> ActiveAsync(HttpClient maker, HttpClient checker)
    {
        var (connectionId, name) = await CreateAsync(maker);
        var job = await maker.PostAsJsonAsync($"/api/v1/connections/{connectionId}/relational-jobs", new { kind = "discover" });
        Assert.Equal(HttpStatusCode.Accepted, job.StatusCode);
        var jobId = (await JsonAsync(job)).GetProperty("jobId").GetGuid();
        await ExecuteAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'test' WHERE JobId = @J;", ("@J", jobId));
        await ExecuteAsync(
            "UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK', ObjectCount = 1, ColumnCount = 2, Truncated = 0, ProposalJson = @P WHERE JobId = @J;",
            ("@J", jobId), ("@P", Proposal));
        var put = await maker.PutAsJsonAsync($"/api/v1/connections/{connectionId}/wizard", new
        {
            typeKey = "sql-server", name, description = "d", credentialScopeName = "db-read", relational = Relational, discovery = new { jobId, keys = new[] { "read_orders" } },
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        await ApproveAsync(maker, checker, connectionId);
        return connectionId;
    }

    /// <summary>Test helper: approve.</summary>
    private static async Task ApproveAsync(HttpClient maker, HttpClient checker, Guid connectionId)
    {
        var submitted = await maker.PostAsync($"/api/v1/connections/{connectionId}/submit", null);
        Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        var submissionId = (await JsonAsync(submitted)).GetProperty("submissionId").GetGuid();
        var viewResponse = await checker.GetAsync($"/api/v1/connections/submissions/{submissionId}");
        var view = await JsonAsync(viewResponse);
        var echo = new { manifestSha256 = view.GetProperty("manifestSha256").GetString(), revisionSha256 = view.GetProperty("revisionSha256").GetString() };
        var approved = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", viewResponse.Headers.ETag!.Tag, echo));
        Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);
    }

    /// <summary>Test helper: admins.</summary>
    private async Task<(HttpClient Maker, HttpClient Checker)> AdminsAsync(WebApplicationFactory<Program>? factory = null) =>
        (await ClientForAsync(_tenant.Users["Admin"], factory), await ClientForAsync(await _held.SecondAsync("Admin"), factory));

    /// <summary>Test helper: query body.</summary>
    private static object QueryBody(string sql = VendorQuery, string? key = null) => new
    {
        key, displayName = "Vendor by id", description = "Finds one vendor.", sql,
        parameters = new[] { new { name = "id", type = "integer", required = true } },
        columns = new[] { new { name = "VendorId", type = "int" }, new { name = "Name", type = "nvarchar" } },
    };

    /// <summary>Test helper: audit.</summary>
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

    /// <summary>D3 over HTTP: the list, query save, check, refusal body, remove and DATA_ITEM_REQUIRED have the documented shapes and codes; SQL is hidden from a Viewer; the saves are audited with keys and counts and never the SQL.</summary>
    [Fact]
    public async Task DataRoutes_Shapes_Visibility_AndAudit()
    {
        var (maker, checker) = await AdminsAsync();
        using var viewer = await ClientForAsync(_tenant.Users["Viewer"]);
        var connectionId = await ActiveAsync(maker, checker);
        var baseUrl = $"/api/v1/connections/{connectionId}";

        var list = await JsonAsync(await maker.GetAsync(baseUrl + "/data-items"));
        var table = list.GetProperty("items")[0];
        Assert.Equal(("read_orders", "approved", "tableOrView", "dbo.Orders"), (table.GetProperty("key").GetString(), table.GetProperty("status").GetString(), table.GetProperty("kind").GetString(), table.GetProperty("schemaObject").GetString()));
        Assert.True(list.GetProperty("canEdit").GetBoolean());
        Assert.True(list.GetProperty("owned").GetBoolean());
        Assert.Equal("Approved", list.GetProperty("submission").GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, table.GetProperty("sql").ValueKind);
        Assert.Equal("dbo.Orders", table.GetProperty("readsFrom")[0].GetString());

        var check = await JsonAsync(await maker.PostAsJsonAsync(baseUrl + "/queries/check", new { sql = VendorQuery }));
        Assert.True(check.GetProperty("accepted").GetBoolean());
        Assert.Equal("id", check.GetProperty("inputsFound")[0].GetString());
        Assert.Equal("dbo.Vendors", check.GetProperty("readsFrom")[0].GetString());
        var refusedCheck = await JsonAsync(await maker.PostAsJsonAsync(baseUrl + "/queries/check", new { sql = "DELETE FROM dbo.Vendors" }));
        Assert.False(refusedCheck.GetProperty("accepted").GetBoolean());
        Assert.Equal("QUERY_NOT_READ_ONLY", refusedCheck.GetProperty("code").GetString());
        Assert.DoesNotContain("Vendors", refusedCheck.GetProperty("message").GetString(), StringComparison.Ordinal);

        var saved = await maker.PutAsJsonAsync(baseUrl + "/data-items/queries", QueryBody());
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var result = await JsonAsync(saved);
        Assert.Equal(("query-saved", "vendor_by_id", 2, true), (result.GetProperty("action").GetString(), result.GetProperty("keys")[0].GetString(), result.GetProperty("itemCount").GetInt32(), result.GetProperty("saved").GetBoolean()));
        Assert.NotEqual(Guid.Empty, result.GetProperty("revisionId").GetGuid());

        var asAdmin = (await JsonAsync(await maker.GetAsync(baseUrl + "/data-items"))).GetProperty("items");
        var asViewer = (await JsonAsync(await viewer.GetAsync(baseUrl + "/data-items")));
        var query = asAdmin.EnumerateArray().Single(i => i.GetProperty("key").GetString() == "vendor_by_id");
        var viewerQuery = asViewer.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("key").GetString() == "vendor_by_id");
        Assert.Equal(("draft", "query", VendorQuery), (query.GetProperty("status").GetString(), query.GetProperty("kind").GetString(), query.GetProperty("sql").GetString()));
        Assert.Equal("dbo.Vendors", query.GetProperty("readsFrom")[0].GetString());
        Assert.Equal("id", query.GetProperty("inputs")[0].GetProperty("name").GetString());
        Assert.Equal("VendorId", query.GetProperty("columns")[0].GetProperty("name").GetString());
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null, false), (viewerQuery.GetProperty("sql").ValueKind, viewerQuery.GetProperty("readsFrom").ValueKind, asViewer.GetProperty("canEdit").GetBoolean()));
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.PutAsJsonAsync(baseUrl + "/data-items/queries", QueryBody())).StatusCode);

        var refused = await maker.PutAsJsonAsync(baseUrl + "/data-items/queries", QueryBody("DELETE FROM dbo.Vendors WHERE VendorId = @id"));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        var problem = await JsonAsync(refused);
        Assert.Equal("QUERY_INVALID", Code(problem));
        Assert.Equal(("QUERY_NOT_READ_ONLY", "$.sql"), (problem.GetProperty("errors")[0].GetProperty("code").GetString(), problem.GetProperty("errors")[0].GetProperty("path").GetString()));
        Assert.DoesNotContain("dbo.Vendors", problem.GetRawText(), StringComparison.Ordinal);

        var removed = await maker.DeleteAsync(baseUrl + "/data-items/vendor_by_id");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.Equal("item-removed", (await JsonAsync(removed)).GetProperty("action").GetString());
        var last = await maker.DeleteAsync(baseUrl + "/data-items/read_orders");
        Assert.Equal(HttpStatusCode.BadRequest, last.StatusCode);
        Assert.Equal("DATA_ITEM_REQUIRED", Code(await JsonAsync(last)));
        Assert.Equal(HttpStatusCode.NotFound, (await maker.DeleteAsync(baseUrl + "/data-items/no_such_key")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await maker.GetAsync($"/api/v1/connections/{Guid.NewGuid()}/data-items")).StatusCode);

        var rows = await AuditAsync(_tenant.TenantId, "catalog.connection.draft-saved");
        var granted = rows.Where(r => r.Outcome == "Granted" && r.Attributes.Contains("\"data\"", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, granted.Count);
        using (var first = JsonDocument.Parse(granted[0].Attributes))
        {
            Assert.Equal(("data", "query-saved", "vendor_by_id", 1, 2), (first.RootElement.GetProperty("variant").GetString(), first.RootElement.GetProperty("action").GetString(), first.RootElement.GetProperty("key").GetString(), first.RootElement.GetProperty("keyCount").GetInt32(), first.RootElement.GetProperty("itemCount").GetInt32()));
            Assert.Equal(connectionId, first.RootElement.GetProperty("connectionId").GetGuid());
            Assert.True(first.RootElement.TryGetProperty("revisionId", out _));
            Assert.True(first.RootElement.TryGetProperty("definitionVersionId", out _));
        }

        Assert.Contains(rows, r => r.Outcome == "Denied" && r.Reason == "QUERY_INVALID");
        Assert.Contains(rows, r => r.Outcome == "Denied" && r.Reason == "DATA_ITEM_REQUIRED");
        var everything = await AuditAsync(_tenant.TenantId, "%");
        Assert.DoesNotContain(everything, r => r.Attributes.Contains("Vendors", StringComparison.OrdinalIgnoreCase) || r.Attributes.Contains("SELECT", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>D4, SE-B01(1), SE-B09, SE-B16 over HTTP: a never-approved connection is 409 CONNECTION_NOT_ACTIVE with no job; a down audit store is 503 with no job; an accepted request is 202 { jobId } with Cache-Control: no-store; the GET has the documented shape and header; another Admin gets 404 and a Viewer 403; the audit rows carry ids, the text hash and counts, never the SQL or a value.</summary>
    [Fact]
    public async Task QueryTests_Request_Read_AndAudit()
    {
        var (maker, checker) = await AdminsAsync();
        using var viewer = await ClientForAsync(_tenant.Users["Viewer"]);
        var (fresh, _) = await CreateAsync(maker);
        var body = new
        {
            sql = VendorQuery, parameters = new[] { new { name = "id", type = "integer", required = true } }, sampleValues = new { id = 424242 }, columns = new[] { new { name = "Name", sensitive = true } },
        };
        var notActive = await maker.PostAsJsonAsync($"/api/v1/connections/{fresh}/query-tests", body);
        Assert.Equal(HttpStatusCode.Conflict, notActive.StatusCode);
        Assert.Equal("CONNECTION_NOT_ACTIVE", Code(await JsonAsync(notActive)));
        Assert.True(notActive.Headers.CacheControl?.NoStore);

        var connectionId = await ActiveAsync(maker, checker);
        using (var failing = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IAuditStore>(sp => new SelectivelyFailingAuditStore(ActivatorUtilities.CreateInstance<SqlAuditStore>(sp), new[] { "connectors.query.test-requested" }, grantedOnly: true))))))
        using (var failingMaker = await ClientForAsync(_tenant.Users["Admin"], failing))
        {
            var down = await failingMaker.PostAsJsonAsync($"/api/v1/connections/{connectionId}/query-tests", body);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, down.StatusCode);
            Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE ConnectionId = @C AND JobKind = N'QueryTest';", ("@C", connectionId)));
        }

        var bad = await maker.PostAsJsonAsync($"/api/v1/connections/{connectionId}/query-tests", new { sql = "DELETE FROM dbo.Vendors", parameters = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("QUERY_INVALID", Code(await JsonAsync(bad)));

        var accepted = await maker.PostAsJsonAsync($"/api/v1/connections/{connectionId}/query-tests", body);
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        Assert.True(accepted.Headers.CacheControl?.NoStore);
        var jobId = (await JsonAsync(accepted)).GetProperty("jobId").GetGuid();
        Assert.EndsWith($"/query-tests/{jobId}", accepted.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.Equal(1, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J AND JobKind = N'QueryTest' AND Status = N'Pending';", ("@J", jobId)));

        var read = await maker.GetAsync($"/api/v1/connections/{connectionId}/query-tests/{jobId}");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.True(read.Headers.CacheControl?.NoStore);
        var view = await JsonAsync(read);
        Assert.Equal(
            new[] { "cellsTruncated", "columns", "columnsTruncated", "elapsedMs", "expired", "message", "outcomeCode", "rowCount", "rows", "status", "truncated", "writeRights" },
            view.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(("Pending", false, 0), (view.GetProperty("status").GetString(), view.GetProperty("expired").GetBoolean(), view.GetProperty("rowCount").GetInt32()));

        var other = await ClientForAsync(await _held.SecondAsync("Admin"));
        var notYours = await other.GetAsync($"/api/v1/connections/{connectionId}/query-tests/{jobId}");
        Assert.Equal(HttpStatusCode.NotFound, notYours.StatusCode);
        Assert.True(notYours.Headers.CacheControl?.NoStore);
        Assert.Equal(HttpStatusCode.Forbidden, (await viewer.GetAsync($"/api/v1/connections/{connectionId}/query-tests/{jobId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await maker.GetAsync($"/api/v1/connections/{connectionId}/query-tests/{Guid.NewGuid()}")).StatusCode);

        // Revision cycle 1: a successful read of a finished result writes connectors.query.test-read with the connection, the job, the outcome code, the row count and the expired flag; never a row or a value.
        await ExecuteAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'test' WHERE JobId = @J;", ("@J", jobId));
        await ExecuteAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK', ElapsedMs = 3 WHERE JobId = @J;", ("@J", jobId));
        await ExecuteAsync(
            "UPDATE connectors.RelationalQueryTestPayloads SET SampleValuesJson = NULL, ResultJson = @R, ResultPurgeAfter = DATEADD(MINUTE, 15, SYSUTCDATETIME()) WHERE JobId = @J;",
            ("@J", jobId), ("@R", "{\"version\":1,\"outcomeCode\":\"OK\",\"message\":null,\"elapsedMs\":3,\"columns\":[{\"name\":\"VendorId\",\"sqlType\":\"int\",\"readable\":true}],\"columnsTruncated\":false,\"rows\":[[\"cellvalue-q7z\"]],\"rowCount\":1,\"truncated\":false,\"cellsTruncated\":false}"));
        var finished = await JsonAsync(await maker.GetAsync($"/api/v1/connections/{connectionId}/query-tests/{jobId}"));
        Assert.Equal((1, "OK"), (finished.GetProperty("rowCount").GetInt32(), finished.GetProperty("outcomeCode").GetString()));
        var reads = await AuditAsync(_tenant.TenantId, "connectors.query.test-read");
        Assert.Contains(reads, r => r.Outcome == "Denied"); // the other Admin's 404 and the unknown job's 404 go through the pipeline's denied row
        var lastGranted = reads.Last(r => r.Outcome == "Granted");
        using (var attributes = JsonDocument.Parse(lastGranted.Attributes))
        {
            var root = attributes.RootElement;
            Assert.Equal((connectionId, jobId, "OK", 1, false), (root.GetProperty("connectionId").GetGuid(), root.GetProperty("jobId").GetGuid(), root.GetProperty("outcomeCode").GetString(), root.GetProperty("rowCount").GetInt32(), root.GetProperty("expired").GetBoolean()));
        }

        Assert.DoesNotContain(reads, r => r.Attributes.Contains("cellvalue-q7z", StringComparison.Ordinal));

        var rows = await AuditAsync(_tenant.TenantId, "connectors.query.test-requested");
        Assert.Contains(rows, r => r.Outcome == "Denied" && r.Reason == "CONNECTION_NOT_ACTIVE");
        Assert.Contains(rows, r => r.Outcome == "Denied" && r.Reason == "QUERY_INVALID");
        var grantedRow = Assert.Single(rows, r => r.Outcome == "Granted");
        using (var attributes = JsonDocument.Parse(grantedRow.Attributes))
        {
            var root = attributes.RootElement;
            Assert.Equal(jobId, root.GetProperty("jobId").GetGuid());
            Assert.Equal(connectionId, root.GetProperty("connectionId").GetGuid());
            Assert.Equal((1, 1), (root.GetProperty("parameterCount").GetInt32(), root.GetProperty("sampleValueCount").GetInt32()));
            Assert.Equal(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(VendorQuery)).Select(b => b.ToString("x2")).Aggregate((a, b) => a + b), root.GetProperty("queryTextSha256").GetString());
            Assert.True(root.TryGetProperty("revisionId", out _));
        }

        var everything = await AuditAsync(_tenant.TenantId, "%");
        Assert.DoesNotContain(everything, r => r.Attributes.Contains("Vendors", StringComparison.OrdinalIgnoreCase) || r.Attributes.Contains("424242", StringComparison.Ordinal) || r.Attributes.Contains("SELECT", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(rows.Where(r => r.EventType != "connectors.query.test-requested"));
    }

    /// <summary>Revision cycle 1: the Discover job read carries objectKind on each proposed item (table, view, indexedView, materializedView) so the Add tables dialog can label the rows; any other text and a missing kind are null.</summary>
    [Fact]
    public async Task DiscoverJob_Items_CarryTheObjectKind()
    {
        var (maker, _) = await AdminsAsync();
        var (connectionId, _) = await CreateAsync(maker);
        var job = await maker.PostAsJsonAsync($"/api/v1/connections/{connectionId}/relational-jobs", new { kind = "discover" });
        var jobId = (await JsonAsync(job)).GetProperty("jobId").GetGuid();
        const string kinds = """
            {"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1.0.0","display":{"name":"proposal","description":"d"},"auth":{"type":"databaseLogin"},
             "operations":[
              {"key":"read_t","displayName":"Read T","description":"d","kind":"readTable","objectKind":"table","object":{"schema":"dbo","name":"T"},"columns":[{"name":"a","type":"int"}],"keyColumns":["a"]},
              {"key":"read_v","displayName":"Read V","description":"d","kind":"readTable","objectKind":"view","object":{"schema":"dbo","name":"V"},"columns":[{"name":"a","type":"int"}],"keyColumns":["a"]},
              {"key":"read_i","displayName":"Read I","description":"d","kind":"readTable","objectKind":"indexedView","object":{"schema":"dbo","name":"I"},"columns":[{"name":"a","type":"int"}],"keyColumns":["a"]},
              {"key":"read_m","displayName":"Read M","description":"d","kind":"readTable","objectKind":"materializedView","object":{"schema":"dbo","name":"M"},"columns":[{"name":"a","type":"int"}],"keyColumns":["a"]},
              {"key":"read_x","displayName":"Read X","description":"d","kind":"readTable","objectKind":"weird text","object":{"schema":"dbo","name":"X"},"columns":[{"name":"a","type":"int"}],"keyColumns":["a"]},
              {"key":"read_n","displayName":"Read N","description":"d","kind":"readTable","object":{"schema":"dbo","name":"N"},"columns":[{"name":"a","type":"int"}],"keyColumns":["a"]}]}
            """;
        await ExecuteAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'test' WHERE JobId = @J;", ("@J", jobId));
        await ExecuteAsync(
            "UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK', ObjectCount = 6, ColumnCount = 6, Truncated = 0, ProposalJson = @P WHERE JobId = @J;",
            ("@J", jobId), ("@P", kinds));

        var view = await JsonAsync(await maker.GetAsync($"/api/v1/connections/{connectionId}/relational-jobs/{jobId}"));

        var items = view.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("key").GetString()!, i => i.GetProperty("objectKind"));
        Assert.Equal(new[] { "table", "view", "indexedView", "materializedView" }, new[] { "read_t", "read_v", "read_i", "read_m" }.Select(k => items[k].GetString()).ToArray());
        Assert.Equal(JsonValueKind.Null, items["read_x"].ValueKind);
        Assert.Equal(JsonValueKind.Null, items["read_n"].ValueKind);
    }

    /// <summary>The legacy definition routes enforce D5 over HTTP: PUT draft with a published key and other SQL is 400 OPERATION_KEY_REUSED, audited Denied with that reason.</summary>
    [Fact]
    public async Task LegacyDraftRoute_RefusesAKeyReuse_AndAuditsTheDenial()
    {
        var (maker, checker) = await AdminsAsync();
        string Manifest(string sql) => $$"""{"manifestVersion":1,"engine":"Relational","provider":"SqlServer","version":"1.0.0","display":{"name":"Lab","description":"d"},"auth":{"type":"databaseLogin"},"operations":[{"key":"get_po","displayName":"Get","description":"d","kind":"approvedQuery","sql":"{{sql}}","parameters":[{"name":"po","type":"string","required":true,"maxLength":40}],"columns":[{"name":"PoNumber","type":"varchar"}]}]}""";
        var created = await maker.PostAsJsonAsync("/api/v1/connector-definitions", new { key = FixedTestData.UniqueName("rel"), engine = "Relational", provider = "SqlServer", displayName = "Lab", description = "d", iconKey = "database", manifest = JsonDocument.Parse(Manifest("SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber = @po")).RootElement });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await JsonAsync(created);
        var definitionId = body.GetProperty("definitionId").GetGuid();
        var versionId = body.GetProperty("definitionVersionId").GetGuid();
        var etag = (await checker.GetAsync($"/api/v1/connector-definitions/versions/{versionId}")).Headers.ETag!.Tag;
        Assert.Equal(HttpStatusCode.NoContent, (await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connector-definitions/versions/{versionId}/publish", etag))).StatusCode);

        var refused = await maker.PutAsJsonAsync($"/api/v1/connector-definitions/{definitionId}/draft", new { manifest = JsonDocument.Parse(Manifest("SELECT PoNumber FROM dbo.PurchaseOrders WHERE PoNumber = @po AND PoNumber IS NOT NULL")).RootElement });

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("OPERATION_KEY_REUSED", Code(await JsonAsync(refused)));
        var rows = await AuditAsync(_tenant.TenantId, "catalog.connector-definition.draft-saved");
        Assert.Contains(rows, r => r.Outcome == "Denied" && r.Reason == "OPERATION_KEY_REUSED");
    }

    /// <summary>
    /// SE-B11 (owner change 2026-11-27), SE-B09, SE-B14 over HTTP with the REAL audit adapter: a submission that adds a query is blocked until a Connection Test (the test plays the Runner) found the login
    /// read-only: the view says so (writeRights null, queryApprovalBlocked true with the fixed code and message), the approve is 409 WRITABLE_LOGIN_NOT_ALLOWED and audited Denied; after a clean Test the view is
    /// not blocked and the approve is 204 with a Granted row carrying the counts and the key; the SQL reaches an Admin's view but not a Viewer's; no audit row holds SQL text.
    /// </summary>
    [Fact]
    public async Task QueryApproval_NeedsAReadOnlyCheck_OverHttp()
    {
        var (maker, checker) = await AdminsAsync();
        using var viewer = await ClientForAsync(_tenant.Users["Viewer"]);
        var connectionId = await ActiveAsync(maker, checker);
        var baseUrl = $"/api/v1/connections/{connectionId}";
        Assert.Equal(HttpStatusCode.OK, (await maker.PutAsJsonAsync(baseUrl + "/data-items/queries", QueryBody())).StatusCode);
        var submitted = await maker.PostAsync(baseUrl + "/submit", null);
        Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        var submissionId = (await JsonAsync(submitted)).GetProperty("submissionId").GetGuid();

        var viewResponse = await checker.GetAsync($"/api/v1/connections/submissions/{submissionId}");
        var view = await JsonAsync(viewResponse);
        var echo = new { manifestSha256 = view.GetProperty("manifestSha256").GetString(), revisionSha256 = view.GetProperty("revisionSha256").GetString() };
        Assert.Equal(JsonValueKind.Null, view.GetProperty("writeRights").ValueKind);
        Assert.True(view.GetProperty("queryApprovalBlocked").GetBoolean());
        Assert.Equal("WRITABLE_LOGIN_NOT_ALLOWED", view.GetProperty("queryApprovalBlockedCode").GetString());
        Assert.Equal("This connection's login can change data. Ask your DBA for a read-only login, then check the login again.", view.GetProperty("queryApprovalBlockedMessage").GetString());
        Assert.Equal("vendor_by_id", view.GetProperty("queriesAdded")[0].GetString());
        var row = view.GetProperty("definition").GetProperty("operations").EnumerateArray().Single(o => o.GetProperty("key").GetString() == "vendor_by_id");
        Assert.Equal(("approvedQuery", "Query", VendorQuery, "dbo.Vendors"), (row.GetProperty("kind").GetString(), row.GetProperty("kindLabel").GetString(), row.GetProperty("sql").GetString(), row.GetProperty("readsFrom")[0].GetString()));
        Assert.Equal(JsonValueKind.Null, row.GetProperty("testedAt").ValueKind);
        Assert.Equal("id", row.GetProperty("parameters")[0].GetProperty("name").GetString());
        Assert.Equal("VendorId", row.GetProperty("columns")[0].GetProperty("name").GetString());
        var hidden = (await JsonAsync(await viewer.GetAsync($"/api/v1/connections/submissions/{submissionId}"))).GetProperty("definition").GetProperty("operations").EnumerateArray().Single(o => o.GetProperty("key").GetString() == "vendor_by_id");
        Assert.Equal((JsonValueKind.Null, JsonValueKind.Null), (hidden.GetProperty("sql").ValueKind, hidden.GetProperty("readsFrom").ValueKind));

        var refused = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", viewResponse.Headers.ETag!.Tag, echo));
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("WRITABLE_LOGIN_NOT_ALLOWED", Code(await JsonAsync(refused)));

        var test = await maker.PostAsJsonAsync($"/api/v1/connections/{connectionId}/relational-jobs", new { kind = "test" });
        Assert.Equal(HttpStatusCode.Accepted, test.StatusCode);
        var testId = (await JsonAsync(test)).GetProperty("jobId").GetGuid();
        await ExecuteAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = N'test' WHERE JobId = @J;", ("@J", testId));
        // The Runner records the digest of the pair and destination it tested (migration 0073); the approval accepts the Test only for the revision's current target.
        var tested = WriteRightsTarget.Hash("Relational", "db-read", "db1.example.test", 1433, "DemoLab");
        await ExecuteAsync("UPDATE connectors.RelationalIntrospectionJobs SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), OutcomeCode = N'OK', ElapsedMs = 5, TestedTargetSha256 = @H WHERE JobId = @J;", ("@J", testId), ("@H", tested));

        var again = await checker.GetAsync($"/api/v1/connections/submissions/{submissionId}");
        var checkedView = await JsonAsync(again);
        Assert.False(checkedView.GetProperty("queryApprovalBlocked").GetBoolean());
        Assert.Equal((true, false), (checkedView.GetProperty("writeRights").GetProperty("checked").GetBoolean(), checkedView.GetProperty("writeRights").GetProperty("loginCanWrite").GetBoolean()));
        var approved = await checker.SendAsync(WithIfMatch(HttpMethod.Post, $"/api/v1/connections/submissions/{submissionId}/approve", again.Headers.ETag!.Tag, echo));
        Assert.Equal(HttpStatusCode.NoContent, approved.StatusCode);

        var rows = await AuditAsync(_tenant.TenantId, "connectors.connection.approved");
        Assert.Contains(rows, r => r.Outcome == "Denied" && r.Reason == "WRITABLE_LOGIN_NOT_ALLOWED");
        var granted = rows.Where(r => r.Outcome == "Granted" && r.Attributes.Contains("queryKeysAdded", StringComparison.Ordinal)).ToList();
        using (var attributes = JsonDocument.Parse(Assert.Single(granted).Attributes))
        {
            Assert.Equal((1, 0, 0, "vendor_by_id"), (attributes.RootElement.GetProperty("queriesAdded").GetInt32(), attributes.RootElement.GetProperty("queriesRemoved").GetInt32(), attributes.RootElement.GetProperty("itemsAdded").GetInt32(), attributes.RootElement.GetProperty("queryKeysAdded").GetString()));
        }

        var everything = await AuditAsync(_tenant.TenantId, "%");
        Assert.DoesNotContain(everything, r => r.Attributes.Contains("Vendors", StringComparison.OrdinalIgnoreCase) || r.Attributes.Contains("SELECT", StringComparison.OrdinalIgnoreCase));
    }
}
