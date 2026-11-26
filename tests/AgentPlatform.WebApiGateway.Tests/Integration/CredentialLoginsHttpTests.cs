// File: CredentialLoginsHttpTests.cs
// [DB] build-browser-connection-wizard A4 over HTTP against the REAL Platform API host (real JWT validation, database personas, the real login service, the real SQL scope registry and asset
// reader, the real Assets service, the real Development credentials file and the shared audit component writing audit.AuditEvents):
//   * routes: no token 401; a persona without connectors.manage 403; a service principal refused; capabilities say canAdd; GET lists saved logins by connection type (never a value, only the
//     caller's tenant); POST derives the target type and the scope from the connection type and name (a client-sent scope or target type is ignored), stores the login in the credentials file,
//     creates the tenant-default Credential asset and registers the scope; collisions take -2; REST is refused; a taken asset name is 409; bad fields are 400 naming the field; an oversize or
//     malformed body is a fixed 400; PUT replaces the stored login (204) for a tenant-registered scope and is the SAME 404 for a missing asset, another tenant's asset and a platform-list scope;
//     the rate limit is 429 LOGIN_RATE_LIMITED; with no login store the routes answer 501 LOGIN_STORE_NOT_CONFIGURED and write nothing.
//   * secrets: no response, audit row (every column), log line or problem body ever holds the username or password, including for refused requests and a request whose body has hostile
//     members; Cache-Control: no-store; the audit pipeline cannot harvest the body (the routes bind no body parameter and the event declares no username or password attribute).
//   * audit: Granted rows (required, first) carry the target type and scope name; a refusal is Denied with its fixed code; when the required audit write fails the answer is 503 and nothing is
//     stored (no file row, no scope row, no asset).
//   * revision cycle 1 (Security findings): SE-L01 replacing a login an ACTIVE connection uses needs connectors.publish (403 PUBLISH_REQUIRED, audited Denied with the count, nothing written), the
//     list carries activeConnectionCount and the connection detail carries who replaced the login and when; SE-L02 a pair on the platform list AND the tenant list is the same 404 and the vault is
//     untouched; SE-L04 the Platform API's own platform secret provider and store answer "not found" for the written credentials/... name; SE-L05 refused attempts beyond the per-user budget are 429
//     with no audit row beyond the budget's rows.
//   * host composition: CredentialLogins:Store None registers the "not configured" vault; Development outside the Development environment, without a credentials file or any other value stops the host.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.PlatformApi;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using AgentPlatform.WebApiGateway.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The login routes over HTTP; see this file's header.</summary>
public sealed class CredentialLoginsHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IDisposable
{
    private const string Collection = "/api/v1/credential-logins";
    private const string Username = "svc-account-9c1e";
    private const string Password = "Pa55!word-with-unique-marker-7d2f";

    private readonly PrincipalKindHttpTests.PlatformFactory _fixture;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cred-login-http-" + Guid.NewGuid().ToString("N"));
    private readonly CapturingLoggerProvider _logs = new();
    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over its own derived host with the Development login store and a temporary credentials file.</summary>
    /// <param name="fixture">The real Platform API host (with the service key pair).</param>
    public CredentialLoginsHttpTests(PrincipalKindHttpTests.PlatformFactory fixture)
    {
        _fixture = fixture;
        Directory.CreateDirectory(_folder);
        _factory = fixture.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("CredentialLogins:Store", "Development");
            builder.UseSetting(CredentialLoginHost.DevelopmentFileKey, FilePath); // the WRITER's own key (SE-L04): the host's platform secret provider is not given the file
            builder.ConfigureLogging(logging => logging.AddProvider(_logs));
        });
    }

    private string FilePath => Path.Combine(_folder, "dev-logins.json");

    /// <summary>Disposes the derived host and deletes the temporary folder.</summary>
    public void Dispose()
    {
        _factory.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static object Add(string type = "browser", string connection = "Acme Portal", string login = "Portal login", string user = Username, string password = Password) =>
        new { connectionType = type, connectionName = connection, loginName = login, username = user, password };

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    private static async Task<List<AuditRow>> LoginAuditAsync(Guid tenant) =>
        await AuditRows.QueryAsync("TenantId = @t AND EventType LIKE N'credentials.login.%'", ("@t", tenant));

    private static async Task<string> TextAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return Convert.ToString(await command.ExecuteScalarAsync()) ?? string.Empty;
    }

    private void AssertNoSecretAnywhere(params string[] texts)
    {
        foreach (var text in texts.Concat(_logs.Entries.Select(e => e.Message)))
        {
            Assert.DoesNotContain(Username, text, StringComparison.Ordinal);
            Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        }
    }

    private static string AssertDoesNotLeak(string body)
    {
        Assert.DoesNotContain(Username, body, StringComparison.Ordinal);
        Assert.DoesNotContain(Password, body, StringComparison.Ordinal);
        return body;
    }

    // ------------------------------------------------------------------ who may call

    /// <summary>No token is 401 on every route.</summary>
    [Fact]
    public async Task NoToken_Is401()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, null);

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Collection + "/capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Collection + "?connectionType=browser")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(Collection, Add())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync(Collection + "/" + Guid.NewGuid(), new { username = "u", password = "p" })).StatusCode);
    }

    /// <summary>Every persona except Admin and Project Owner lacks connectors.manage: 403 on every route, and nothing is stored; the refusal is audited and holds no value.</summary>
    [Theory]
    [InlineData("Author")]
    [InlineData("Approver")]
    [InlineData("Viewer")]
    [InlineData(PersonaTenant.None)]
    public async Task PersonaWithoutConnectorsManage_Is403(string persona)
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, persona);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Collection + "/capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Collection + "?connectionType=browser")).StatusCode);
        using var post = await client.PostAsJsonAsync(Collection, Add());
        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
        AssertDoesNotLeak(await post.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(Collection + "/" + Guid.NewGuid(), new { username = Username, password = Password })).StatusCode);

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.False(File.Exists(FilePath) && (await File.ReadAllTextAsync(FilePath)).Contains(tenant.TenantId.ToString(), StringComparison.Ordinal));
        var audit = await AuditRows.QueryAsync("TenantId = @t AND EventType LIKE N'credentials.login.%' OR (TenantId = @t AND CalledEndpoint LIKE N'%credential-logins%')", ("@t", tenant.TenantId));
        Assert.All(audit, r => Assert.DoesNotContain(Password, r.AllText, StringComparison.Ordinal));
        AssertNoSecretAnywhere();
    }

    /// <summary>A service principal (a validly signed Runner token) is refused on every route: these are user routes.</summary>
    [Fact]
    public async Task ServicePrincipal_IsRefused()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var claims = new[]
        {
            new Claim("sub", "agent-runner"), new Claim("client_id", "agent-runner"), new Claim("tenant_id", tenant.TenantId.ToString()), new Claim("token_use", "service"),
        };
        var now = DateTime.UtcNow;
        var token = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler().WriteToken(new System.IdentityModel.Tokens.Jwt.JwtSecurityToken(
            "agentplatform-agent-runner", "agentplatform-platform-api-internal", claims, now, now.AddMinutes(2),
            new Microsoft.IdentityModel.Tokens.SigningCredentials(new Microsoft.IdentityModel.Tokens.RsaSecurityKey(PrincipalKindHttpTests.PlatformFactory.RunnerKey), Microsoft.IdentityModel.Tokens.SecurityAlgorithms.RsaSha256)));
        using var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Collection + "/capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Collection, Add())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync(Collection + "/" + Guid.NewGuid(), new { username = "u", password = "p" })).StatusCode);
    }

    // ------------------------------------------------------------------ add

    /// <summary>Capabilities say canAdd with no reason, and every response is no-store.</summary>
    [Fact]
    public async Task Capabilities_AreOpen_AndNoStore()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, "Admin");

        using var response = await client.GetAsync(Collection + "/capabilities");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonOf(response);
        Assert.True(body.GetProperty("canAdd").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("reason").ValueKind);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The whole add: 201 with ids and names only, the derived scope and target type, the login in the credentials file, the asset, the registered scope and the audit rows; the secret is nowhere else.</summary>
    [Fact]
    public async Task Add_StoresTheLogin_DerivesTheScope_AndLeaksNothing()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, "Admin");

        using var response = await client.PostAsJsonAsync(Collection, new
        {
            connectionType = "browser", connectionName = "Acme Portal", loginName = "Portal login", username = Username, password = Password,
            scopeName = "evil-scope", targetType = "HttpApi", tenantId = Guid.NewGuid(), scope = "ignored", // a client cannot choose any of these
        });

        var text = AssertDoesNotLeak(await response.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(new[] { "assetId", "loginName", "scopeName", "targetType" }, body.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal("Browser", body.GetProperty("targetType").GetString());
        Assert.Equal("acme-portal", body.GetProperty("scopeName").GetString());
        Assert.Equal("Portal login", body.GetProperty("loginName").GetString());
        var assetId = body.GetProperty("assetId").GetGuid();

        // The Credential asset (tenant default) and the registered scope.
        Assert.Equal(1, await PersonaTenant.ScalarAsync(
            "SELECT COUNT(*) FROM assets.Assets WHERE AssetId = @A AND TenantId = @T AND ProjectId IS NULL AND AssetTypeId = 5 AND CredentialTargetType = N'Browser' AND CredentialScopeName = N'acme-portal';",
            ("@A", assetId), ("@T", tenant.TenantId)));
        Assert.Equal(1, await PersonaTenant.ScalarAsync(
            "SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T AND TargetType = N'Browser' AND ScopeName = N'acme-portal' AND LoginWrittenAt IS NOT NULL AND LoginWrittenBy = @U;",
            ("@T", tenant.TenantId), ("@U", tenant.Users["Admin"])));
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T AND CredentialScopeName = N'evil-scope';", ("@T", tenant.TenantId)));

        // The login went to the shared credentials file under the tenant, kind and scope, and nowhere in the platform database.
        var row = JsonDocument.Parse(await File.ReadAllTextAsync(FilePath)).RootElement.GetProperty("logins").EnumerateArray()
            .Single(r => r.GetProperty("tenantId").GetString() == tenant.TenantId.ToString("D"));
        Assert.Equal(("browser", "acme-portal", Username, Password), (row.GetProperty("kind").GetString(), row.GetProperty("scope").GetString(), row.GetProperty("username").GetString(), row.GetProperty("password").GetString()));
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T AND (TextValue LIKE @P OR JsonValue LIKE @P);", ("@T", tenant.TenantId), ("@P", "%" + Password + "%")));

        // Audit: one Granted row (written before the effect) with the closed attributes, and no value in any column.
        var audit = await LoginAuditAsync(tenant.TenantId);
        var granted = Assert.Single(audit);
        Assert.Equal(("credentials.login.stored", "Granted"), (granted.EventType, granted.Outcome));
        using var attributes = JsonDocument.Parse(granted.Attributes);
        Assert.Equal("Browser", attributes.RootElement.GetProperty("targetType").GetString());
        Assert.Equal("acme-portal", attributes.RootElement.GetProperty("scopeName").GetString());
        Assert.Equal(tenant.Users["Admin"], granted.UserId);
        AssertNoSecretAnywhere(granted.AllText, granted.Attributes);
    }

    /// <summary>The target type is derived from the connection type; REST is refused with LOGIN_TYPE_NOT_SUPPORTED (and audited Denied); the same connection name takes -2.</summary>
    [Fact]
    public async Task Add_DerivesTargetTypes_RefusesRest_AndSuffixesCollisions()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, "Admin");

        using var sql = await client.PostAsJsonAsync(Collection, Add("sql-server", "Erp DB", "Erp login"));
        using var mailbox = await client.PostAsJsonAsync(Collection, Add("mailbox", "Invoices Inbox", "Inbox login"));
        using var first = await client.PostAsJsonAsync(Collection, Add("browser", "Acme Portal", "Portal login"));
        using var second = await client.PostAsJsonAsync(Collection, Add("browser", "Acme Portal", "Portal login two"));
        using var rest = await client.PostAsJsonAsync(Collection, Add("rest-api", "Crm", "Crm login"));

        Assert.Equal("Relational", (await JsonOf(sql)).GetProperty("targetType").GetString());
        Assert.Equal("Mailbox", (await JsonOf(mailbox)).GetProperty("targetType").GetString());
        Assert.Equal("acme-portal", (await JsonOf(first)).GetProperty("scopeName").GetString());
        Assert.Equal("acme-portal-2", (await JsonOf(second)).GetProperty("scopeName").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, rest.StatusCode);
        var problem = await JsonOf(rest);
        Assert.Equal("LOGIN_TYPE_NOT_SUPPORTED", problem.GetProperty("code").GetString());
        var audit = await LoginAuditAsync(tenant.TenantId);
        Assert.Contains(audit, r => r.Outcome == "Denied" && r.ReasonCode == "LOGIN_TYPE_NOT_SUPPORTED");
        Assert.Equal(4, audit.Count(r => r.Outcome == "Granted"));
        AssertNoSecretAnywhere(string.Join("|", audit.Select(r => r.AllText)));
    }

    /// <summary>A scope on the platform list cannot be squatted: the next free name is used instead, and the platform scope is untouched.</summary>
    [Fact]
    public async Task Add_NeverUsesAPlatformListScope()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var connection = "Platform Taken " + Guid.NewGuid().ToString("N")[..6];
        var baseScope = connection.ToLowerInvariant().Replace(' ', '-');
        await PersonaTenant.ScalarAsync("INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'Browser', @S); SELECT 1;", ("@S", baseScope));
        using var client = await tenant.ClientAsync(_factory, "Admin");

        using var response = await client.PostAsJsonAsync(Collection, Add("browser", connection, "Squat " + baseScope));

        Assert.Equal(baseScope + "-2", (await JsonOf(response)).GetProperty("scopeName").GetString());
    }

    /// <summary>An asset (of any type) already holding the name is 409 LOGIN_NAME_TAKEN; nothing is stored, and no Granted row is written.</summary>
    [Fact]
    public async Task Add_NameTaken_Is409_AndStoresNothing()
    {
        var tenant = await PersonaTenant.CreateAsync();
        await PersonaTenant.ScalarAsync("INSERT INTO assets.Assets (AssetId, TenantId, Name, AssetTypeId, TextValue) VALUES (NEWID(), @T, N'Taken name', 1, N'x'); SELECT 1;", ("@T", tenant.TenantId));
        using var client = await tenant.ClientAsync(_factory, "Admin");

        using var response = await client.PostAsJsonAsync(Collection, Add(login: "Taken name"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("LOGIN_NAME_TAKEN", (await JsonOf(response)).GetProperty("code").GetString());
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.DoesNotContain(await LoginAuditAsync(tenant.TenantId), r => r.Outcome == "Granted");
    }

    /// <summary>Bad fields are 400 LOGIN_INVALID naming the field only (never the value); nothing is stored.</summary>
    [Theory]
    [InlineData("password", "")]
    [InlineData("username", "")]
    [InlineData("connectionName", "   ")]
    [InlineData("loginName", "")]
    public async Task Add_InvalidField_Is400_NamingTheFieldOnly(string field, string value)
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, "Admin");
        var body = new Dictionary<string, string> { ["connectionType"] = "browser", ["connectionName"] = "Portal", ["loginName"] = "Portal login", ["username"] = Username, ["password"] = Password };
        body[field] = value;

        using var response = await client.PostAsJsonAsync(Collection, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await JsonOf(response);
        Assert.Equal(("LOGIN_INVALID", field), (problem.GetProperty("code").GetString(), problem.GetProperty("field").GetString()));
        AssertDoesNotLeak(problem.ToString());
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
    }

    /// <summary>A malformed body, a non-object body, a non-string member and an oversize body are fixed 400s that echo nothing (a hostile body must not reach a parser message).</summary>
    [Fact]
    public async Task Add_MalformedOrOversizeBody_IsAFixed400_ThatEchoesNothing()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, "Admin");
        var hostile = new[]
        {
            "{\"password\": " + Password + "}",
            "[\"" + Password + "\"]",
            "{\"connectionType\":\"browser\",\"connectionName\":\"x\",\"loginName\":\"y\",\"username\":\"" + Username + "\",\"password\":12345}",
            "{\"connectionType\":\"browser\",\"connectionName\":\"x\",\"loginName\":\"y\",\"username\":\"" + Username + "\",\"password\":\"" + new string('p', 9000) + "\"}",
            string.Empty,
        };

        foreach (var json in hostile)
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(Collection, content);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var text = AssertDoesNotLeak(await response.Content.ReadAsStringAsync());
            Assert.Contains("LOGIN_INVALID", text, StringComparison.Ordinal);
        }

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        AssertNoSecretAnywhere();
    }

    /// <summary>The 10-per-user rate limit answers 429 LOGIN_RATE_LIMITED; the limited request stores nothing and is audited Denied.</summary>
    [Fact]
    public async Task Add_IsRateLimited_Per_User()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, "Admin");
        for (var i = 0; i < 10; i++)
        {
            using var ok = await client.PostAsJsonAsync(Collection, Add("browser", "Site " + i, "Login " + i));
            Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        }

        using var limited = await client.PostAsJsonAsync(Collection, Add("browser", "Site eleven", "Login eleven"));

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("LOGIN_RATE_LIMITED", (await JsonOf(limited)).GetProperty("code").GetString());
        Assert.Equal(10, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.Contains(await LoginAuditAsync(tenant.TenantId), r => r.Outcome == "Denied" && r.ReasonCode == "LOGIN_RATE_LIMITED");
    }

    // ------------------------------------------------------------------ list

    /// <summary>The list shows the tenant's saved logins of the type with the connection count, never a value, and never another tenant's logins.</summary>
    [Fact]
    public async Task List_ShowsSavedLoginsByType_ForTheTenantOnly()
    {
        var tenant = await PersonaTenant.CreateAsync();
        var other = await PersonaTenant.CreateAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var otherAdmin = await other.ClientAsync(_factory, "Admin");
        using var added = await admin.PostAsJsonAsync(Collection, Add("browser", "Acme Portal", "Portal login"));
        using var mailbox = await admin.PostAsJsonAsync(Collection, Add("mailbox", "Inbox", "Inbox login"));
        using var foreign = await otherAdmin.PostAsJsonAsync(Collection, Add("browser", "Other Portal", "Other portal login"));
        var assetId = (await JsonOf(added)).GetProperty("assetId").GetGuid();

        using var response = await admin.GetAsync(Collection + "?connectionType=browser");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = AssertDoesNotLeak(await response.Content.ReadAsStringAsync());
        var item = Assert.Single(JsonDocument.Parse(text).RootElement.EnumerateArray());
        Assert.Equal(assetId, item.GetProperty("assetId").GetGuid());
        Assert.Equal(("Portal login", "Browser", "acme-portal", 0, 0), (item.GetProperty("name").GetString(), item.GetProperty("targetType").GetString(), item.GetProperty("scopeName").GetString(), item.GetProperty("connectionCount").GetInt32(), item.GetProperty("activeConnectionCount").GetInt32()));
        Assert.Equal(JsonValueKind.Null, item.GetProperty("projectId").ValueKind);
        Assert.DoesNotContain("Other Portal", text, StringComparison.Ordinal);
        using var rest = await admin.GetAsync(Collection + "?connectionType=rest-api");
        Assert.Equal(HttpStatusCode.BadRequest, rest.StatusCode);
        Assert.Equal("LOGIN_TYPE_NOT_SUPPORTED", (await JsonOf(rest)).GetProperty("code").GetString());
    }

    // ------------------------------------------------------------------ replace

    private async Task<(Guid AssetId, PersonaTenant Tenant)> AddedAsync(string persona = "Admin")
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, persona);
        using var response = await client.PostAsJsonAsync(Collection, Add());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return ((await JsonOf(response)).GetProperty("assetId").GetGuid(), tenant);
    }

    /// <summary>Replace answers 204 with no body, rewrites the stored login, audits Replaced with the asset id and holds no value anywhere.</summary>
    [Fact]
    public async Task Replace_RewritesTheStoredLogin()
    {
        var (assetId, tenant) = await AddedAsync();
        using var client = await tenant.ClientAsync(_factory, "Admin");

        using var response = await client.PutAsJsonAsync(Collection + "/" + assetId, new { username = "new-user-5b", password = "new-password-5b" });

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsStringAsync());
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        var row = JsonDocument.Parse(await File.ReadAllTextAsync(FilePath)).RootElement.GetProperty("logins").EnumerateArray()
            .Single(r => r.GetProperty("tenantId").GetString() == tenant.TenantId.ToString("D"));
        Assert.Equal(("new-user-5b", "new-password-5b"), (row.GetProperty("username").GetString(), row.GetProperty("password").GetString()));
        var replaced = (await LoginAuditAsync(tenant.TenantId)).Single(r => r.EventType == "credentials.login.replaced");
        Assert.Equal("Granted", replaced.Outcome);
        using var attributes = JsonDocument.Parse(replaced.Attributes);
        Assert.Equal(assetId, attributes.RootElement.GetProperty("assetId").GetGuid());
        Assert.DoesNotContain("new-password-5b", replaced.AllText, StringComparison.Ordinal);
        AssertNoSecretAnywhere(replaced.AllText);
    }

    /// <summary>Replace is the SAME 404 for a missing asset, another tenant's asset and a platform-list scope; no stored login changes.</summary>
    [Fact]
    public async Task Replace_EveryMiss_IsTheSame404()
    {
        var (foreignAsset, _) = await AddedAsync();
        var tenant = await PersonaTenant.CreateAsync();
        var platformScope = "p" + Guid.NewGuid().ToString("N")[..12];
        await PersonaTenant.ScalarAsync("INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'Browser', @S); SELECT 1;", ("@S", platformScope));
        var platformAsset = Guid.NewGuid();
        await PersonaTenant.ScalarAsync(
            "INSERT INTO assets.Assets (AssetId, TenantId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, N'Platform pointer', 5, N'Browser', @S); SELECT 1;",
            ("@A", platformAsset), ("@T", tenant.TenantId), ("@S", platformScope));
        using var client = await tenant.ClientAsync(_factory, "Admin");
        var before = await File.ReadAllTextAsync(FilePath);

        var bodies = new List<string>();
        foreach (var id in new[] { Guid.NewGuid(), foreignAsset, platformAsset })
        {
            using var response = await client.PutAsJsonAsync(Collection + "/" + id, new { username = "u", password = "p" });
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            bodies.Add(NormalisedProblem(await response.Content.ReadAsStringAsync()));
        }

        Assert.Single(bodies.Distinct());
        Assert.Equal(before, await File.ReadAllTextAsync(FilePath));
    }

    private static string NormalisedProblem(string json)
    {
        using var document = JsonDocument.Parse(json);
        return string.Join("|", document.RootElement.EnumerateObject().Where(p => p.Name is "title" or "status").Select(p => p.Name + "=" + p.Value));
    }

    /// <summary>A replace body with a missing or empty field is 400 LOGIN_INVALID and the stored login is unchanged.</summary>
    [Fact]
    public async Task Replace_InvalidBody_Is400()
    {
        var (assetId, tenant) = await AddedAsync();
        using var client = await tenant.ClientAsync(_factory, "Admin");
        var before = await File.ReadAllTextAsync(FilePath);

        using var empty = await client.PutAsJsonAsync(Collection + "/" + assetId, new { username = "u", password = "" });
        using var missing = await client.PutAsJsonAsync(Collection + "/" + assetId, new { username = "u" });

        Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(before, await File.ReadAllTextAsync(FilePath));
    }

    // ------------------------------------------------------------------ revision cycle 1 (SE-L01, SE-L02, SE-L04, SE-L05)

    /// <summary>Denies connectors.publish to chosen users (the database personas stay the authority; this only models a caller who holds connectors.manage without connectors.publish).</summary>
    private sealed class NoPublishChecker : IPermissionChecker
    {
        private readonly IPermissionChecker _inner;
        private readonly HashSet<Guid> _denied;

        public NoPublishChecker(IPermissionChecker inner, HashSet<Guid> denied)
        {
            _inner = inner;
            _denied = denied;
        }

        public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) =>
            _denied.Contains(userId) && permissionCode == "connectors.publish" ? Task.FromResult(false) : _inner.HasPermissionAsync(tenantId, userId, permissionCode);
    }

    private WebApplicationFactory<Program> HostWithoutPublishFor(params Guid[] users)
    {
        var denied = users.ToHashSet();
        return _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Scoped<IPermissionChecker>(sp => new NoPublishChecker(ActivatorUtilities.CreateInstance<AgentCatalogPermissionCheckerAdapter>(sp), denied)))));
    }

    /// <summary>Inserts a connection with one revision (Draft or Active) using the pair; returns the connection id.</summary>
    private static async Task<Guid> ConnectionUsingAsync(PersonaTenant tenant, string scope, string status)
    {
        var definition = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var admin = tenant.Users["Admin"];
        await PersonaTenant.ScalarAsync(
            "INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, N'HttpApi', N'generic', N'Test definition', N'globe', @U); SELECT 1;",
            ("@D", definition), ("@T", tenant.TenantId), ("@K", "d" + definition.ToString("N")[..12]), ("@U", admin));
        await PersonaTenant.ScalarAsync(
            "INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @U); SELECT 1;",
            ("@C", connection), ("@T", tenant.TenantId), ("@D", definition), ("@N", "conn-" + connection.ToString("N")), ("@U", admin));
        await PersonaTenant.ScalarAsync(
            "INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'https://portal.example.test/', N'Browser', @S, @U); SELECT 1;",
            ("@R", revision), ("@C", connection), ("@T", tenant.TenantId), ("@S", scope), ("@U", admin));
        if (status == "Active")
        {
            await PersonaTenant.ScalarAsync(
                "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R; UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C; SELECT 1;",
                ("@U", tenant.Users["Approver"]), ("@R", revision), ("@C", connection));
        }

        return connection;
    }

    /// <summary>SE-L01: replacing a login an ACTIVE connection uses needs connectors.publish: without it 403 PUBLISH_REQUIRED, audited Denied with the count, nothing written; with it 204 and a Granted row carrying the count; a pair used by Drafts only needs no publish; the list shows the count and the connection detail shows who replaced the login and when.</summary>
    [Fact]
    public async Task Replace_OfAPairUsedByAnActiveConnection_NeedsPublish_AndAuditsTheCount()
    {
        var (assetId, tenant) = await AddedAsync();
        var connection = await ConnectionUsingAsync(tenant, "acme-portal", "Active");
        var admin = tenant.Users["Admin"];
        using var noPublish = HostWithoutPublishFor(admin);
        using var limited = await tenant.ClientAsync(noPublish, "Admin");
        var before = await File.ReadAllTextAsync(FilePath);

        using var denied = await limited.PutAsJsonAsync(Collection + "/" + assetId, new { username = "new-user-5b", password = "new-password-5b" });

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("PUBLISH_REQUIRED", (await JsonOf(denied)).GetProperty("code").GetString());
        Assert.Equal(before, await File.ReadAllTextAsync(FilePath));
        var rows = (await LoginAuditAsync(tenant.TenantId)).Where(r => r.EventType == "credentials.login.replaced").ToList();
        var deniedRow = Assert.Single(rows);
        Assert.Equal(("Denied", "PUBLISH_REQUIRED"), (deniedRow.Outcome, deniedRow.ReasonCode));
        using (var attributes = JsonDocument.Parse(deniedRow.Attributes))
        {
            Assert.Equal(1, attributes.RootElement.GetProperty("activeConnectionCount").GetInt32());
            Assert.Equal(assetId, attributes.RootElement.GetProperty("assetId").GetGuid());
        }

        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T AND LoginReplacedAt IS NOT NULL;", ("@T", tenant.TenantId)));

        // The list tells the Console before it asks.
        using var list = await limited.GetAsync(Collection + "?connectionType=browser");
        Assert.Equal(1, Assert.Single(JsonDocument.Parse(await list.Content.ReadAsStringAsync()).RootElement.EnumerateArray()).GetProperty("activeConnectionCount").GetInt32());

        // With connectors.publish (the real Admin persona) the replace goes through.
        using var admins = await tenant.ClientAsync(_factory, "Admin");
        using var ok = await admins.PutAsJsonAsync(Collection + "/" + assetId, new { username = "new-user-5b", password = "new-password-5b" });
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        var granted = (await LoginAuditAsync(tenant.TenantId)).Single(r => r.EventType == "credentials.login.replaced" && r.Outcome == "Granted");
        using (var attributes = JsonDocument.Parse(granted.Attributes))
        {
            Assert.Equal(1, attributes.RootElement.GetProperty("activeConnectionCount").GetInt32());
        }

        AssertNoSecretAnywhere(granted.AllText, deniedRow.AllText);

        // The connection detail shows when and by whom (a display name, never an e-mail address).
        using var detail = await admins.GetAsync("/api/v1/connections/" + connection);
        var revision = (await JsonOf(detail)).GetProperty("revisions").EnumerateArray().Single();
        Assert.NotEqual(JsonValueKind.Null, revision.GetProperty("loginReplacedAt").ValueKind);
        var name = revision.GetProperty("loginReplacedByName").GetString();
        Assert.Equal(await TextAsync("SELECT DisplayName FROM tenancy.Users WHERE UserId = @U;", ("@U", admin)), name);
        Assert.DoesNotContain("@", name, StringComparison.Ordinal);

        // A pair used by Drafts only keeps connectors.manage.
        var draftAsset = Guid.NewGuid();
        await PersonaTenant.ScalarAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, LoginWrittenBy, LoginWrittenAt) VALUES (@T, N'Browser', N'drafts-only', @U, @U, SYSUTCDATETIME()); SELECT 1;", ("@T", tenant.TenantId), ("@U", admin));
        await PersonaTenant.ScalarAsync("INSERT INTO assets.Assets (AssetId, TenantId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, N'Drafts only', 5, N'Browser', N'drafts-only'); SELECT 1;", ("@A", draftAsset), ("@T", tenant.TenantId));
        await ConnectionUsingAsync(tenant, "drafts-only", "Draft");
        using var draftOk = await limited.PutAsJsonAsync(Collection + "/" + draftAsset, new { username = "u2", password = "p2" });
        Assert.Equal(HttpStatusCode.NoContent, draftOk.StatusCode);
    }

    /// <summary>SE-L01: an ARCHIVED connection with an Active revision still counts, so the publish rule cannot be dodged by archiving.</summary>
    [Fact]
    public async Task Replace_CountsArchivedActiveConnections_ForThePublishRule()
    {
        var (assetId, tenant) = await AddedAsync();
        var connection = await ConnectionUsingAsync(tenant, "acme-portal", "Active");
        await PersonaTenant.ScalarAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C; SELECT 1;", ("@U", tenant.Users["Admin"]), ("@C", connection));
        using var noPublish = HostWithoutPublishFor(tenant.Users["Admin"]);
        using var client = await tenant.ClientAsync(noPublish, "Admin");

        using var denied = await client.PutAsJsonAsync(Collection + "/" + assetId, new { username = "u", password = "p" });

        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("PUBLISH_REQUIRED", (await JsonOf(denied)).GetProperty("code").GetString());
    }

    /// <summary>SE-L02: a pair that is on the platform list AND registered by the tenant is the same 404 as any miss, and the vault (the credentials file) is untouched.</summary>
    [Fact]
    public async Task Replace_OfAPairOnBothLists_Is404_AndTheVaultIsUntouched()
    {
        var (_, _) = await AddedAsync();
        var tenant = await PersonaTenant.CreateAsync();
        var scope = "both" + Guid.NewGuid().ToString("N")[..10];
        var asset = Guid.NewGuid();
        await PersonaTenant.ScalarAsync("INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'Browser', @S); SELECT 1;", ("@S", scope));
        await PersonaTenant.ScalarAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, LoginWrittenBy, LoginWrittenAt) VALUES (@T, N'Browser', @S, @U, @U, SYSUTCDATETIME()); SELECT 1;", ("@T", tenant.TenantId), ("@S", scope), ("@U", tenant.Users["Admin"]));
        await PersonaTenant.ScalarAsync("INSERT INTO assets.Assets (AssetId, TenantId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, N'Both lists', 5, N'Browser', @S); SELECT 1;", ("@A", asset), ("@T", tenant.TenantId), ("@S", scope));
        using var client = await tenant.ClientAsync(_factory, "Admin");
        var before = await File.ReadAllTextAsync(FilePath);

        using var response = await client.PutAsJsonAsync(Collection + "/" + asset, new { username = Username, password = Password });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(before, await File.ReadAllTextAsync(FilePath));
        AssertDoesNotLeak(await response.Content.ReadAsStringAsync());
    }

    /// <summary>SE-L04: after a write, the Platform API host's own platform secret provider AND its secret store answer "not found" for the written credentials/... name: the host is write-only toward customer logins.</summary>
    [Fact]
    public async Task AfterAWrite_ThePlatformApiHostCannotReadTheLoginBack()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, "Admin");
        using var response = await client.PostAsJsonAsync(Collection, Add());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains(tenant.TenantId.ToString("D"), await File.ReadAllTextAsync(FilePath), StringComparison.Ordinal); // the write happened
        var name = CredentialSecretNaming.StaticName(tenant.TenantId, "Browser", "acme-portal");

        var provider = _factory.Services.GetRequiredService<IPlatformSecretProvider>();
        await Assert.ThrowsAsync<SecretNotFoundException>(() => provider.GetAsync(name));
        if (_factory.Services.GetService<ISecretStore>() is { } store)
        {
            await Assert.ThrowsAsync<SecretNotFoundException>(() => store.GetAsync(name, CancellationToken.None));
        }
    }

    /// <summary>SE-L05: refused attempts are budgeted per user (30 per 10 minutes): the first 30 invalid adds are 400 with a Denied row each; the 31st is 429 LOGIN_RATE_LIMITED and writes NO audit row (so at most 30 Denied rows exist).</summary>
    [Fact]
    public async Task RefusedAttempts_BeyondTheBudget_Are429_WithAtMostTheBudgetsDeniedRows()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var client = await tenant.ClientAsync(_factory, "Admin");
        for (var i = 0; i < 30; i++)
        {
            using var invalid = await client.PostAsJsonAsync(Collection, Add(password: string.Empty));
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }

        using var over = await client.PostAsJsonAsync(Collection, Add(password: string.Empty));

        Assert.Equal(HttpStatusCode.TooManyRequests, over.StatusCode);
        Assert.Equal("LOGIN_RATE_LIMITED", (await JsonOf(over)).GetProperty("code").GetString());
        var rows = await LoginAuditAsync(tenant.TenantId);
        Assert.Equal(30, rows.Count(r => r.Outcome == "Denied"));
        Assert.DoesNotContain(rows, r => r.ReasonCode == "LOGIN_RATE_LIMITED");
        Assert.Equal(30, rows.Count);

        // Even a valid request from the same user is refused until the window drains.
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsJsonAsync(Collection, Add())).StatusCode);
    }


    // ------------------------------------------------------------------ fail closed and no store

    /// <summary>When the REQUIRED audit write fails the answer is 503 and nothing is stored: no file row, no scope row, no asset.</summary>
    [Fact]
    public async Task WhenTheRequiredAuditWriteFails_Is503_AndNothingIsStored()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var failing = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IAuditStore>(sp => new SelectivelyFailingAuditStore(
                ActivatorUtilities.CreateInstance<SqlAuditStore>(sp), new[] { "credentials.login.stored", "credentials.login.replaced" })))));
        using var client = await tenant.ClientAsync(failing, "Admin");

        using var add = await client.PostAsJsonAsync(Collection, Add());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, add.StatusCode);
        AssertDoesNotLeak(await add.Content.ReadAsStringAsync());
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.False(File.Exists(FilePath) && (await File.ReadAllTextAsync(FilePath)).Contains(tenant.TenantId.ToString(), StringComparison.Ordinal));

        // A replace is held to the same rule: the stored login stays as it was.
        var (assetId, replaceTenant) = await AddedAsync();
        var before = await File.ReadAllTextAsync(FilePath);
        using var replaceClient = await replaceTenant.ClientAsync(failing, "Admin");
        using var replace = await replaceClient.PutAsJsonAsync(Collection + "/" + assetId, new { username = "u2", password = "p2" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, replace.StatusCode);
        Assert.Equal(before, await File.ReadAllTextAsync(FilePath));
        AssertNoSecretAnywhere();
    }

    /// <summary>With no login store (the default) capabilities say canAdd false with LOGIN_STORE_NOT_CONFIGURED, POST and PUT answer 501 with the plain message and nothing is written.</summary>
    [Fact]
    public async Task WithNoLoginStore_Is501_AndWritesNothing()
    {
        var tenant = await PersonaTenant.CreateAsync();
        using var none = _fixture.WithWebHostBuilder(builder => builder.UseSetting("CredentialLogins:Store", "None"));
        using var client = await tenant.ClientAsync(none, "Admin");

        using var capabilities = await client.GetAsync(Collection + "/capabilities");
        var caps = await JsonOf(capabilities);
        Assert.False(caps.GetProperty("canAdd").GetBoolean());
        Assert.Equal("LOGIN_STORE_NOT_CONFIGURED", caps.GetProperty("reason").GetString());

        using var add = await client.PostAsJsonAsync(Collection, Add());
        Assert.Equal(HttpStatusCode.NotImplemented, add.StatusCode);
        var problem = await JsonOf(add);
        Assert.Equal("LOGIN_STORE_NOT_CONFIGURED", problem.GetProperty("code").GetString());
        Assert.Equal("This platform's vault does not take logins from the Console yet. Ask your platform team to store the login for acme-portal.", problem.GetProperty("title").GetString());
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.Equal(0, await PersonaTenant.ScalarAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T;", ("@T", tenant.TenantId)));

        // A saved login of this tenant (arranged by SQL) cannot be replaced either.
        var assetId = Guid.NewGuid();
        await PersonaTenant.ScalarAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES (@T, N'Browser', N'saved-one', @U); SELECT 1;", ("@T", tenant.TenantId), ("@U", tenant.Users["Admin"]));
        await PersonaTenant.ScalarAsync("INSERT INTO assets.Assets (AssetId, TenantId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, N'Saved one', 5, N'Browser', N'saved-one'); SELECT 1;", ("@A", assetId), ("@T", tenant.TenantId));
        using var replace = await client.PutAsJsonAsync(Collection + "/" + assetId, new { username = Username, password = Password });
        Assert.Equal(HttpStatusCode.NotImplemented, replace.StatusCode);
        AssertDoesNotLeak(await replace.Content.ReadAsStringAsync());
    }

    // ------------------------------------------------------------------ audit pipeline and host composition

    /// <summary>The routes bind no body parameter and the event types declare no username, password, connection name or login name attribute, so the audited pipeline cannot harvest them.</summary>
    [Fact]
    public void AuditPipeline_CannotHarvestTheBody()
    {
        var catalog = _factory.Services.GetRequiredService<AuditEventTypeCatalog>();
        foreach (var type in new[] { "credentials.login.stored", "credentials.login.replaced" })
        {
            var definition = catalog.All.SingleOrDefault(d => d.EventType == type);
            Assert.NotNull(definition);
            Assert.Equal(new[] { "activeConnectionCount", "assetId", "projectId", "scopeName", "targetType" }, definition!.Attributes.Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        }

        var controller = typeof(AgentPlatform.WebApiGateway.Api.Controllers.CredentialLoginsController);
        foreach (var action in new[] { "Add", "Replace" })
        {
            var method = controller.GetMethod(action)!;
            Assert.DoesNotContain(method.GetParameters(), p => p.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.FromBodyAttribute), false).Length > 0);
            Assert.All(method.GetParameters(), p => Assert.True(p.ParameterType == typeof(Guid) || p.ParameterType == typeof(CancellationToken)));
        }
    }

    /// <summary>Host composition: None registers the "not configured" vault; the Development store stops the host outside Development, without a file, and for an unknown value.</summary>
    [Fact]
    public void HostComposition_SelectsTheStore_AndStopsOnAMisconfiguration()
    {
        IConfiguration Config(string? store, string? file = null) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CredentialLogins:Store"] = store,
            [CredentialLoginHost.DevelopmentFileKey] = file,
        }).Build();

        var none = new ServiceCollection().AddCredentialLoginsHost(Config(null), new FakeEnvironment("Production"));
        Assert.Contains(none, d => d.ServiceType == typeof(ICredentialLoginVault) && d.ImplementationType == typeof(NotConfiguredCredentialLoginVault));
        Assert.Contains(new ServiceCollection().AddCredentialLoginsHost(Config("None"), new FakeEnvironment("Production")), d => d.ImplementationType == typeof(NotConfiguredCredentialLoginVault));
        Assert.Contains(new ServiceCollection().AddCredentialLoginsHost(Config("Development", FilePath), new FakeEnvironment("Development")), d => d.ImplementationType == typeof(CredentialSecretWriterVault));

        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddCredentialLoginsHost(Config("Development", FilePath), new FakeEnvironment("Production")));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddCredentialLoginsHost(Config("Development"), new FakeEnvironment("Development")));
        // The Broker's key does NOT start the writer (SE-L04): only CredentialLogins:Development:File does.
        var brokerKeyOnly = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["CredentialLogins:Store"] = "Development", ["Secrets:Development:CredentialsFile"] = FilePath }).Build();
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddCredentialLoginsHost(brokerKeyOnly, new FakeEnvironment("Development")));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddCredentialLoginsHost(Config("HashiCorp"), new FakeEnvironment("Development")));
    }

    private sealed class FakeEnvironment : IHostEnvironment
    {
        public FakeEnvironment(string name) => EnvironmentName = name;

        public string EnvironmentName { get; set; }

        public string ApplicationName { get; set; } = "test";

        public string ContentRootPath { get; set; } = ".";

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
