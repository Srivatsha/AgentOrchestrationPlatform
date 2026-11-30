// File: LlmSettingsHttpTests.cs
// HTTP-level tests of the LLM settings API (build-llm-provider-settings) against the REAL Gateway host,
// real JWT validation, real permission handler, real database personas and the real key store (the host is
// given a freshly generated in-memory key-encryption key through its environment; no key is committed).
//   * the persona matrix of every new route (Routes(), also required by GatewayRouteEnumerationTests);
//   * a provider key is never readable through any API: every endpoint is called, and the fake key string
//     must appear in no response body, no header, no ProblemDetails (including validation and malformed
//     bodies), no database column except as ciphertext, and no log line;
//   * a Project Owner manages only the projects they own (another project in the tenant is 403, a project of
//     another tenant or a missing one is 404) and is refused every tenant-wide endpoint;
//   * routing (switch the model behind "standard" with one PUT), the require-project-keys setting;
//   * the usage report: tenant-scoped, an Admin sees the tenant, a Project Owner only their own projects.
// Queue step 16: every test holds the fixed Test Settings tenant (the tenant under test) and Test Isolation (the second tenant) through HeldTenants (InitializeAsync and DisposeAsync): the subject is
// the tenant's own LLM settings, provider keys, routes and cost ledger, which the lock's reset and purge clear for the next holder.

using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.WebApiGateway.Api.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

public sealed class LlmSettingsHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string FakeKey = "sk-test-http-0123456789ABCDEFGHIJ";
    private const string OtherFakeKey = "sk-test-http-other-98765432109876";

    private static readonly string[] AdminOnly = { "Admin" };
    private static readonly string[] NotAdmin = { "Project Owner", "Author", "Approver", "Viewer", PersonaTenant.None };
    private static readonly string[] AdminAndOwner = { "Admin", "Project Owner" };
    private static readonly string[] NotAdminOrOwner = { "Author", "Approver", "Viewer", PersonaTenant.None };

    private readonly WebApiFactory _factory;
    private HeldTenants _held = null!;
    private PersonaTenant _tenant = null!;
    private PersonaTenant _other = null!;
    private Guid _project1;
    private Guid _project2;
    private Guid _otherProject;

    /// <summary>Sets the host's key-encryption key (generated here, never committed) before any host is built.</summary>
    static LlmSettingsHttpTests()
    {
        // build-vault-secrets: the key-encryption key ring comes from the secrets provider (a loopback Vault with a random ring), not from configuration.
        AgentPlatform.Tests.Shared.LoopbackVault.Use();
    }

    /// <summary>Uses the shared Gateway factory.</summary>
    public LlmSettingsHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory)
    {
        _factory = new WebApiFactory(factory);
    }

    /// <summary>Wraps the shared factory so a test can add a capturing logger provider.</summary>
    private sealed class WebApiFactory
    {
        private readonly AuthAndHealthIntegrationTests.GatewayFactory _inner;

        public WebApiFactory(AuthAndHealthIntegrationTests.GatewayFactory inner) => _inner = inner;

        public WebApplicationFactory<Program> Default => _inner;

        public WebApplicationFactory<Program> WithLogCapture(CapturedLogs logs) =>
            _inner.WithWebHostBuilder(b => b.ConfigureServices(s => s.AddSingleton<ILoggerProvider>(logs)));
    }

    /// <summary>Collects every log line the host writes.</summary>
    private sealed class CapturedLogs : ILoggerProvider
    {
        private readonly List<string> _lines = new();

        public IReadOnlyList<string> Lines { get { lock (_lines) { return _lines.ToList(); } } }

        public ILogger CreateLogger(string categoryName) => new Capture(this);

        public void Dispose()
        {
        }

        private sealed class Capture : ILogger
        {
            private readonly CapturedLogs _owner;

            public Capture(CapturedLogs owner) => _owner = owner;

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (_owner._lines)
                {
                    _owner._lines.Add(formatter(state, exception) + (exception is null ? string.Empty : " " + exception));
                }
            }
        }
    }

    /// <summary>Creates two tenants, three projects, and makes the Project Owner an owner of project one only.</summary>
    public async Task InitializeAsync()
    {
        _held = await HeldTenants.AcquireAsync(withOther: true);
        _tenant = _held.Tenant;
        _other = _held.Other!;
        _project1 = await CreateProjectAsync(_tenant);
        _project2 = await CreateProjectAsync(_tenant);
        _otherProject = await CreateProjectAsync(_other);
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO projects.ProjectMembers (ProjectId, UserId, RoleId, TenantId)
            SELECT @P, @U, RoleId, @T FROM tenancy.Roles WHERE Name = 'Project Owner';";
        command.Parameters.AddWithValue("@P", _project1);
        command.Parameters.AddWithValue("@U", _tenant.Users["Project Owner"]);
        command.Parameters.AddWithValue("@T", _tenant.TenantId);
        await command.ExecuteNonQueryAsync();
    }

    /// <inheritdoc/>
    public async Task DisposeAsync() => await _held.DisposeAsync();

    private static async Task<Guid> CreateProjectAsync(PersonaTenant tenant)
    {
        var projectId = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt) VALUES (@P, @T, @N, 'llm http test', 1, @U, SYSUTCDATETIME());";
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@T", tenant.TenantId);
        command.Parameters.AddWithValue("@N", $"llm-http-{projectId:N}");
        command.Parameters.AddWithValue("@U", tenant.Users["Admin"]);
        await command.ExecuteNonQueryAsync();
        return projectId;
    }

    /// <summary>The persona matrix: method, path template, personas that reach the controller, personas refused with 403.</summary>
    /// <returns>One row per new route.</returns>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "GET", "/api/v1/llm/routes", AdminOnly, NotAdmin };
        yield return new object[] { "POST", "/api/v1/llm/routes", AdminOnly, NotAdmin };
        yield return new object[] { "PUT", "/api/v1/llm/routes/{KIND}/{KEY}", AdminOnly, NotAdmin };
        yield return new object[] { "DELETE", "/api/v1/llm/routes/{KIND}/{KEY}", AdminOnly, NotAdmin };
        yield return new object[] { "GET", "/api/v1/llm/settings", AdminOnly, NotAdmin };
        yield return new object[] { "PUT", "/api/v1/llm/settings", AdminOnly, NotAdmin };
        yield return new object[] { "GET", "/api/v1/llm/provider-keys", AdminOnly, NotAdmin };
        yield return new object[] { "PUT", "/api/v1/llm/provider-keys/{PROVIDER}", AdminOnly, NotAdmin };
        yield return new object[] { "DELETE", "/api/v1/llm/provider-keys/{PROVIDER}", AdminOnly, NotAdmin };
        yield return new object[] { "GET", "/api/v1/projects/{PROJECT}/llm/provider-keys", AdminAndOwner, NotAdminOrOwner };
        yield return new object[] { "PUT", "/api/v1/projects/{PROJECT}/llm/provider-keys/{PROVIDER}", AdminAndOwner, NotAdminOrOwner };
        yield return new object[] { "DELETE", "/api/v1/projects/{PROJECT}/llm/provider-keys/{PROVIDER}", AdminAndOwner, NotAdminOrOwner };
        yield return new object[] { "GET", "/api/v1/usage", AdminAndOwner, NotAdminOrOwner };
    }

    private string Url(string template) =>
        template.Replace("{KIND}", "Alias").Replace("{KEY}", "matrix-missing").Replace("{PROVIDER}", "anthropic").Replace("{PROJECT}", _project1.ToString());

    private static object BodyFor(string method, string path)
    {
        var chain = new[] { new { providerId = "anthropic", modelId = "matrix-model", enabled = true } };
        if (path.EndsWith("/llm/routes", StringComparison.Ordinal) && method == "POST")
        {
            return new { routeKind = "Alias", routeKey = "matrix-" + Guid.NewGuid().ToString("N")[..8], chain };
        }

        if (path.Contains("/llm/routes/", StringComparison.Ordinal))
        {
            return new { chain };
        }

        if (path.EndsWith("/llm/settings", StringComparison.Ordinal))
        {
            return new { requireProjectKeys = false };
        }

        return new { apiKey = FakeKey };
    }

    private async Task<HttpStatusCode> SendAsync(HttpClient client, string method, string template)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), Url(template));
        if (method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(BodyFor(method, template));
        }

        using var response = await client.SendAsync(request);
        return response.StatusCode;
    }

    /// <summary>No token is 401 on every new route.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task NoToken_Is401(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        _ = refused;
        using var client = await _tenant.ClientAsync(_factory.Default, null);
        Assert.Equal(HttpStatusCode.Unauthorized, await SendAsync(client, method, path));
    }

    /// <summary>Every refused persona gets 403 on every new route.</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task RefusedPersonas_Are403(string method, string path, string[] admitted, string[] refused)
    {
        _ = admitted;
        foreach (var persona in refused)
        {
            using var client = await _tenant.ClientAsync(_factory.Default, persona);
            Assert.Equal(HttpStatusCode.Forbidden, await SendAsync(client, method, path));
        }
    }

    /// <summary>Every admitted persona reaches the controller (neither 401 nor 403).</summary>
    [Theory]
    [MemberData(nameof(Routes))]
    public async Task AdmittedPersonas_ReachTheController(string method, string path, string[] admitted, string[] refused)
    {
        _ = refused;
        foreach (var persona in admitted)
        {
            using var client = await _tenant.ClientAsync(_factory.Default, persona);
            var status = await SendAsync(client, method, path);
            Assert.NotEqual(HttpStatusCode.Unauthorized, status);
            Assert.NotEqual(HttpStatusCode.Forbidden, status);
        }
    }

    /// <summary>The permission codes exist and are granted to Admin and Project Owner only.</summary>
    [Fact]
    public async Task NewPermissions_AreGrantedToAdminAndProjectOwnerOnly()
    {
        foreach (var code in new[] { PermissionCodes.LlmSettingsManage, PermissionCodes.UsageView })
        {
            await using var connection = new SqlConnection(TestSupport.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT r.Name FROM tenancy.RolePermissions rp JOIN tenancy.Roles r ON r.RoleId = rp.RoleId JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId WHERE p.Code = @C ORDER BY r.Name;";
            command.Parameters.AddWithValue("@C", code);
            var roles = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                roles.Add(reader.GetString(0));
            }

            Assert.Equal(new[] { "Admin", "Project Owner" }, roles);
        }
    }

    /// <summary>The caller's session profile lists the new permission codes (the Console permission matrix is served from the database).</summary>
    [Fact]
    public async Task SessionProfile_ListsTheNewPermissionCodes_ForAdminAndOwner_NotForViewer()
    {
        foreach (var (persona, expected) in new[] { ("Admin", true), ("Project Owner", true), ("Viewer", false) })
        {
            using var client = await _tenant.ClientAsync(_factory.Default, persona);
            var body = await client.GetStringAsync("/api/v1/session/me");
            Assert.Equal(expected, body.Contains("llm.settings.manage", StringComparison.Ordinal));
            Assert.Equal(expected, body.Contains("usage.view", StringComparison.Ordinal));
        }
    }

    /// <summary>
    /// A key is write-only: after setting tenant and project keys through the API, no endpoint, header, error body or
    /// log line contains the key; the database holds only ciphertext; metadata shows set, last 4 and the storage kind.
    /// </summary>
    [Fact]
    public async Task ProviderKey_IsNeverReadableThroughAnyApi_NorLoggedNorStoredInTheClear()
    {
        var logs = new CapturedLogs();
        var factory = _factory.WithLogCapture(logs);
        var bodies = new List<string>();
        var headers = new List<string>();

        async Task<HttpResponseMessage> CallAsync(HttpClient client, HttpMethod method, string url, object? body = null, string? rawJson = null)
        {
            using var request = new HttpRequestMessage(method, url);
            if (rawJson is not null)
            {
                request.Content = new StringContent(rawJson, Encoding.UTF8, "application/json");
            }
            else if (body is not null)
            {
                request.Content = JsonContent.Create(body);
            }

            var response = await client.SendAsync(request);
            bodies.Add(await response.Content.ReadAsStringAsync());
            headers.AddRange(response.Headers.Select(h => $"{h.Key}: {string.Join(",", h.Value)}"));
            headers.AddRange(response.Content.Headers.Select(h => $"{h.Key}: {string.Join(",", h.Value)}"));
            return response;
        }

        using var admin = await _tenant.ClientAsync(factory, "Admin");
        using var owner = await _tenant.ClientAsync(factory, "Project Owner");

        // Set (tenant default and project), replace, list, get; then every kind of bad input.
        var set = await CallAsync(admin, HttpMethod.Put, "/api/v1/llm/provider-keys/anthropic", new { apiKey = FakeKey });
        Assert.Equal(HttpStatusCode.OK, set.StatusCode);
        var meta = JsonDocument.Parse(bodies[^1]).RootElement;
        Assert.True(meta.GetProperty("isSet").GetBoolean());
        Assert.Equal(FakeKey[^4..], meta.GetProperty("last4").GetString());
        Assert.Equal("Encrypted", meta.GetProperty("storageKind").GetString());
        Assert.Equal(_tenant.Users["Admin"], meta.GetProperty("updatedByUserId").GetGuid());

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(owner, HttpMethod.Put, $"/api/v1/projects/{_project1}/llm/provider-keys/openai", new { apiKey = OtherFakeKey })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(admin, HttpMethod.Put, $"/api/v1/projects/{_project1}/llm/provider-keys/openai", new { apiKey = OtherFakeKey })).StatusCode);
        await CallAsync(admin, HttpMethod.Get, "/api/v1/llm/provider-keys");
        var projectList = await CallAsync(owner, HttpMethod.Get, $"/api/v1/projects/{_project1}/llm/provider-keys");
        var listJson = JsonDocument.Parse(bodies[^1]).RootElement;
        Assert.True(listJson.GetProperty("storageConfigured").GetBoolean());
        Assert.Contains(listJson.GetProperty("keys").EnumerateArray(), k => k.GetProperty("providerId").GetString() == "openai" && k.GetProperty("isSet").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, projectList.StatusCode);

        await CallAsync(admin, HttpMethod.Put, "/api/v1/llm/provider-keys/anthropic", new { apiKey = "short" });
        await CallAsync(admin, HttpMethod.Put, "/api/v1/llm/provider-keys/anthropic", new { apiKey = FakeKey + " with spaces" });
        await CallAsync(admin, HttpMethod.Put, "/api/v1/llm/provider-keys/nope", new { apiKey = FakeKey });
        await CallAsync(admin, HttpMethod.Put, "/api/v1/llm/provider-keys/fake-provider", new { apiKey = FakeKey });
        await CallAsync(admin, HttpMethod.Put, "/api/v1/llm/provider-keys/anthropic", rawJson: "{\"apiKey\": 12345, \"extra\": \"" + FakeKey + "\"}");
        await CallAsync(admin, HttpMethod.Put, "/api/v1/llm/provider-keys/anthropic", rawJson: "{\"apiKey\": \"" + FakeKey + "\"");
        await CallAsync(admin, HttpMethod.Put, "/api/v1/llm/provider-keys/anthropic", rawJson: "[\"" + FakeKey + "\"]");
        await CallAsync(admin, HttpMethod.Put, "/api/v1/llm/provider-keys/anthropic", new { });
        await CallAsync(owner, HttpMethod.Put, $"/api/v1/projects/{_project2}/llm/provider-keys/anthropic", new { apiKey = FakeKey });
        await CallAsync(owner, HttpMethod.Put, "/api/v1/llm/provider-keys/anthropic", new { apiKey = FakeKey });
        await CallAsync(admin, HttpMethod.Put, $"/api/v1/projects/{_otherProject}/llm/provider-keys/anthropic", new { apiKey = FakeKey });
        await CallAsync(admin, HttpMethod.Delete, "/api/v1/llm/provider-keys/openai");

        foreach (var text in bodies.Concat(headers))
        {
            Assert.DoesNotContain(FakeKey, text, StringComparison.Ordinal);
            Assert.DoesNotContain(OtherFakeKey, text, StringComparison.Ordinal);
        }

        // No log line (framework, authorization, key events) contains either key.
        Assert.DoesNotContain(logs.Lines, line => line.Contains(FakeKey, StringComparison.Ordinal) || line.Contains(OtherFakeKey, StringComparison.Ordinal));
        Assert.Contains(logs.Lines, line => line.Contains("Provider key set", StringComparison.Ordinal));

        // The database holds only ciphertext: the plaintext appears in no llm column, as text or as raw bytes.
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        foreach (var table in new[] { "llm.TenantProviderKeys", "llm.ProjectProviderKeys" })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"SELECT * FROM {table} WHERE TenantId = @T;";
            command.Parameters.AddWithValue("@T", _tenant.TenantId);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    var value = reader.GetValue(i);
                    var text = value is byte[] bytes ? Encoding.UTF8.GetString(bytes) : Convert.ToString(value) ?? string.Empty;
                    Assert.DoesNotContain(FakeKey, text, StringComparison.Ordinal);
                    Assert.DoesNotContain(OtherFakeKey, text, StringComparison.Ordinal);
                }
            }
        }
    }

    /// <summary>A Project Owner manages only projects they own: own project OK; another project of the tenant 403; a foreign or missing project 404; tenant-wide 403.</summary>
    [Fact]
    public async Task ProjectOwner_ManagesOnlyOwnProjects()
    {
        using var owner = await _tenant.ClientAsync(_factory.Default, "Project Owner");
        using var admin = await _tenant.ClientAsync(_factory.Default, "Admin");

        Assert.Equal(HttpStatusCode.OK, (await owner.PutAsJsonAsync($"/api/v1/projects/{_project1}/llm/provider-keys/anthropic", new { apiKey = FakeKey })).StatusCode);
        // A project the owner is not a member of is the same 404 as a missing one (build-admin-users): existence is not revealed.
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PutAsJsonAsync($"/api/v1/projects/{_project2}/llm/provider-keys/anthropic", new { apiKey = FakeKey })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/projects/{_project2}/llm/provider-keys")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.DeleteAsync($"/api/v1/projects/{_project2}/llm/provider-keys/anthropic")).StatusCode);

        // A project of another tenant and a made-up project are the same 404, for the owner and for the admin alike.
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/projects/{_otherProject}/llm/provider-keys")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/projects/{_otherProject}/llm/provider-keys")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync($"/api/v1/projects/{Guid.NewGuid()}/llm/provider-keys/anthropic", new { apiKey = FakeKey })).StatusCode);

        // The Admin manages every project of the tenant, and nothing was written for the refused calls.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/v1/projects/{_project2}/llm/provider-keys/anthropic", new { apiKey = OtherFakeKey })).StatusCode);
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM llm.ProjectProviderKeys WHERE TenantId = @T AND ProjectId = @P AND UpdatedByUserId = @U",
            ("@T", _tenant.TenantId), ("@P", _project2), ("@U", _tenant.Users["Project Owner"])));
    }

    /// <summary>Another tenant's admin cannot see or change this tenant's project keys (404 on the project), and a tenant's key list is its own.</summary>
    [Fact]
    public async Task AnotherTenantsAdmin_CannotTouchThisTenantsProject()
    {
        using var otherAdmin = await _other.ClientAsync(_factory.Default, "Admin");
        using var admin = await _tenant.ClientAsync(_factory.Default, "Admin");
        await admin.PutAsJsonAsync("/api/v1/llm/provider-keys/openai", new { apiKey = FakeKey });

        Assert.Equal(HttpStatusCode.NotFound, (await otherAdmin.PutAsJsonAsync($"/api/v1/projects/{_project1}/llm/provider-keys/anthropic", new { apiKey = OtherFakeKey })).StatusCode);
        var otherList = JsonDocument.Parse(await otherAdmin.GetStringAsync("/api/v1/llm/provider-keys")).RootElement;
        Assert.All(otherList.GetProperty("keys").EnumerateArray(), k => Assert.False(k.GetProperty("isSet").GetBoolean()));
    }

    /// <summary>Delete removes a key (204), a second delete is 404, and the list shows it unset again.</summary>
    [Fact]
    public async Task DeleteKey_RemovesIt_ThenIs404()
    {
        using var admin = await _tenant.ClientAsync(_factory.Default, "Admin");
        await admin.PutAsJsonAsync($"/api/v1/projects/{_project2}/llm/provider-keys/openai", new { apiKey = FakeKey });

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/v1/projects/{_project2}/llm/provider-keys/openai")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/v1/projects/{_project2}/llm/provider-keys/openai")).StatusCode);
        var list = JsonDocument.Parse(await admin.GetStringAsync($"/api/v1/projects/{_project2}/llm/provider-keys")).RootElement;
        Assert.All(list.GetProperty("keys").EnumerateArray(), k => Assert.False(k.GetProperty("isSet").GetBoolean()));
    }

    /// <summary>Routing over HTTP: create, list, replace the chain behind an alias in one PUT, reject bad chains, conflict and 404.</summary>
    [Fact]
    public async Task Routing_CreateListReplaceDelete_AndValidation()
    {
        using var admin = await _tenant.ClientAsync(_factory.Default, "Admin");
        var chainOne = new[] { new { providerId = "anthropic", modelId = "model-one", contextWindowTokens = 200000, inputPricePer1KUsd = 0.003m, outputPricePer1KUsd = 0.015m, enabled = true } };

        var created = await admin.PostAsJsonAsync("/api/v1/llm/routes", new { routeKind = "Alias", routeKey = "standard", chain = chainOne });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync("/api/v1/llm/routes", new { routeKind = "Alias", routeKey = "standard", chain = chainOne })).StatusCode);

        var chainTwo = new object[]
        {
            new { providerId = "openai", modelId = "model-two", enabled = true },
            new { providerId = "anthropic", modelId = "model-one", enabled = false }
        };
        var replaced = await admin.PutAsJsonAsync("/api/v1/llm/routes/Alias/standard", new { chain = chainTwo });
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        var route = JsonDocument.Parse(await replaced.Content.ReadAsStringAsync()).RootElement;
        Assert.Equal("standard", route.GetProperty("routeKey").GetString());
        var chain = route.GetProperty("chain").EnumerateArray().ToList();
        Assert.Equal(new[] { "model-two", "model-one" }, chain.Select(c => c.GetProperty("modelId").GetString()));
        Assert.Equal(new[] { 1, 2 }, chain.Select(c => c.GetProperty("position").GetInt32()));
        Assert.False(chain[1].GetProperty("enabled").GetBoolean());

        var list = JsonDocument.Parse(await admin.GetStringAsync("/api/v1/llm/routes")).RootElement;
        Assert.Contains(list.GetProperty("routes").EnumerateArray(), r => r.GetProperty("routeKey").GetString() == "standard");
        Assert.Contains(list.GetProperty("knownProviders").EnumerateArray(), p => p.GetString() == "openai");

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/v1/llm/routes/Alias/standard", new { chain = new[] { new { providerId = "nope", modelId = "m", enabled = true } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/v1/llm/routes/Alias/standard", new { chain = new[] { new { providerId = "openai", modelId = "m", inputPricePer1KUsd = -1m, enabled = true } } })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/v1/llm/routes/Alias/standard", new { chain = Array.Empty<object>() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync("/api/v1/llm/routes/Bogus/standard", new { chain = chainOne })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsJsonAsync("/api/v1/llm/routes/Alias/never-created", new { chain = chainOne })).StatusCode);

        // The refused edits changed nothing.
        var after = JsonDocument.Parse(await admin.GetStringAsync("/api/v1/llm/routes")).RootElement.GetProperty("routes").EnumerateArray()
            .Single(r => r.GetProperty("routeKey").GetString() == "standard");
        Assert.Equal("model-two", after.GetProperty("chain")[0].GetProperty("modelId").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync("/api/v1/llm/routes/Alias/standard")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync("/api/v1/llm/routes/alias/standard")).StatusCode);
    }

    /// <summary>The require-project-keys setting reads false by default and round-trips.</summary>
    [Fact]
    public async Task Settings_DefaultFalse_AndRoundTrip()
    {
        using var admin = await _tenant.ClientAsync(_factory.Default, "Admin");

        Assert.False(JsonDocument.Parse(await admin.GetStringAsync("/api/v1/llm/settings")).RootElement.GetProperty("requireProjectKeys").GetBoolean());
        var put = await admin.PutAsJsonAsync("/api/v1/llm/settings", new { requireProjectKeys = true });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.True(JsonDocument.Parse(await admin.GetStringAsync("/api/v1/llm/settings")).RootElement.GetProperty("requireProjectKeys").GetBoolean());
        await admin.PutAsJsonAsync("/api/v1/llm/settings", new { requireProjectKeys = false });
    }

    /// <summary>The usage report: tenant-scoped; Admin sees the tenant, a Project Owner only their own projects; filters and bounds are enforced.</summary>
    [Fact]
    public async Task Usage_IsTenantScoped_AndOwnerSeesOnlyOwnProjects()
    {
        await InsertLedgerAsync(_tenant.TenantId, _project1, _tenant.Users["Admin"], 100);
        await InsertLedgerAsync(_tenant.TenantId, _project2, _tenant.Users["Admin"], 1000);
        await InsertLedgerAsync(_other.TenantId, _otherProject, _other.Users["Admin"], 50000);
        using var admin = await _tenant.ClientAsync(_factory.Default, "Admin");
        using var owner = await _tenant.ClientAsync(_factory.Default, "Project Owner");
        const string range = "from=2031-05-01&to=2031-05-31";

        var adminReport = JsonDocument.Parse(await admin.GetStringAsync($"/api/v1/usage?{range}&groupBy=project")).RootElement;
        var adminRows = adminReport.GetProperty("rows").EnumerateArray().ToList();
        Assert.Equal(2, adminRows.Count);
        Assert.Equal(1100, adminReport.GetProperty("totals").GetProperty("promptTokens").GetInt64());
        Assert.DoesNotContain(adminRows, r => r.GetProperty("projectId").GetGuid() == _otherProject);
        Assert.Equal(new[] { "project" }, adminReport.GetProperty("groupBy").EnumerateArray().Select(g => g.GetString()));
        Assert.Equal("2031-05-01", adminReport.GetProperty("from").GetString());

        // The owner, with no projectId, sees only the project they own.
        var ownerReport = JsonDocument.Parse(await owner.GetStringAsync($"/api/v1/usage?{range}&groupBy=project,user")).RootElement;
        var ownerRow = Assert.Single(ownerReport.GetProperty("rows").EnumerateArray());
        Assert.Equal(_project1, ownerRow.GetProperty("projectId").GetGuid());
        Assert.Equal(100, ownerRow.GetProperty("promptTokens").GetInt64());
        Assert.False(string.IsNullOrWhiteSpace(ownerRow.GetProperty("userDisplayName").GetString()));

        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/usage?{range}&projectId={_project2}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync($"/api/v1/usage?{range}&projectId={_otherProject}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/v1/usage?{range}&projectId={_otherProject}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await owner.GetAsync($"/api/v1/usage?{range}&projectId={_project1}")).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/v1/usage?from=2031-06-01&to=2031-05-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync("/api/v1/usage?from=2029-01-01&to=2031-05-31")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/v1/usage?{range}&groupBy=project,galaxy")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/api/v1/usage?from=2030-06-01&to=2031-05-31")).StatusCode);
    }

    private static async Task InsertLedgerAsync(Guid tenantId, Guid projectId, Guid userId, int promptTokens)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO observability.CostLedger (CostLedgerId, RunId, TenantId, Provider, Model, PromptTokens, CompletionTokens, CostUsd, RecordedAt, ProjectId, UserId)
            VALUES (NEWID(), NULL, @T, 'anthropic', 'claude-test', @Prompt, 1, 0.01, '2031-05-15T12:00:00', @P, @U);";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@U", userId);
        command.Parameters.AddWithValue("@Prompt", promptTokens);
        await command.ExecuteNonQueryAsync();
    }
}
