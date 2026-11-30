// File: CredentialLoginsHttpTests.cs
// [DB] build-project-connections revision 3 (owner, 2026-11-26: logins come only from the vault; the platform never takes a username or password) over HTTP against the REAL Platform API host (real JWT
// validation, database personas, the real login service, the real SQL scope registry, asset reader and vault-check queue, the real Assets service and the shared audit component writing audit.AuditEvents):
//   * routes: no token 401; a persona without connectors.manage 403; a service principal refused; capabilities say canAdd from permissions alone (no store); GET lists saved logins by connection type
//     (never a value, only the caller's tenant).
//   * create: POST { connectionId | connectionType + connectionName, loginName, kind, projectId? } creates ONLY the scope row (marked created, SE-R07) and the Credential asset with its kind, derives the target
//     type and the scope from the connection (a client-sent scope or target type is refused), answers 201 with the LOGICAL vault entry name (own tenant id; the DynamicRole form by setting) and the secret
//     field names of the kind, writes NOTHING to any vault file and queues a vault check; the three entry points (the wizard, a connection by id, a project login) work; the kind rule is applied (a
//     website or SQL login never takes a Microsoft 365 app, a Graph mailbox takes only one); collisions take -2; REST is refused; a taken asset name is 409; bad fields are 400 naming the field; an
//     oversize or malformed body is a fixed 400; the rate limit is 429 LOGIN_RATE_LIMITED.
//   * values: ANY value member (username, password, secret, apiKey, token, clientSecret, value, ...) is 400 LOGIN_VALUES_NOT_ACCEPTED with the plain message, audited Denied, and the value is in no
//     response, audit column or log line; any other unknown member is 400 LOGIN_INVALID.
//   * replace: PUT is retired for everyone (410 LOGIN_REPLACE_RETIRED); nothing is read from its body and nothing is written.
//   * vault check: POST 202 { checkId } queues one Pending row per pair (a second request returns the same id), GET returns notChecked, Pending or the Broker's answer; the visibility rules are the usage
//     route's (the same 404 for a missing asset, another tenant's and an unreachable project's, then 403); 429 VAULT_CHECK_RATE_LIMITED; the request is audited Granted (required) or Denied.
//   * audit: credentials.login.created Granted rows (required, first) carry the target type, scope name and kind; a refusal is Denied with its fixed code; when the required audit write fails the answer is
//     503 and nothing is created or queued.
//   * host composition: CredentialLogins:Store is obsolete and ignored; CredentialLogins:VaultEntryForm is Static, DynamicRole or the host stops; no vault writer exists in the Platform API.
// Queue step 16: every test holds the fixed Test Settings tenant (and Test Isolation as the second tenant where a test needs one) through HeldTenants, lazily on the first call of HeldAsync and released in
// DisposeAsync: the subject is whole-tenant state (the credential scopes, assets and vault checks of the tenant, the per-user rate limits, the "-2" collision suffix), and the audit rows are read from
// the time the hold was taken (audit rows are append-only and outlive the hold). Connection and definition rows the tests insert carry "tst-" names.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.PlatformApi;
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
public sealed class CredentialLoginsHttpTests : IClassFixture<PrincipalKindHttpTests.PlatformFactory>, IDisposable, IAsyncLifetime
{
    private HeldTenants? _held;

    /// <summary>Takes (once per test) the hold on Test Settings, and Test Isolation as the other tenant when asked; released in <see cref="DisposeAsync"/>.</summary>
    /// <param name="withOther">True to hold Test Isolation too (it must be asked for by the first call of the test).</param>
    /// <returns>The held tenants.</returns>
    /// <exception cref="InvalidOperationException">The test asked for the other tenant after it took the hold without it.</exception>
    private async Task<HeldTenants> HeldAsync(bool withOther = false)
    {
        _held ??= await HeldTenants.AcquireAsync(withOther);
        if (withOther && _held.Other is null)
        {
            throw new InvalidOperationException("The test took the hold without the other tenant first; ask for it in the first call.");
        }

        return _held;
    }

    /// <summary>Nothing to arrange before a test: the hold is taken by the first call of <see cref="HeldAsync"/>.</summary>
    /// <returns>A completed task.</returns>
    public Task InitializeAsync() => Task.CompletedTask;

    /// <summary>Releases the hold the test took (the tenants are purged and reset), so a failing test still lets go of the locks.</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    public async Task DisposeAsync()
    {
        if (_held is not null)
        {
            await _held.DisposeAsync();
        }
    }

    private const string Collection = "/api/v1/credential-logins";
    private const string Username = "svc-account-9c1e";
    private const string Password = "Pa55!word-with-unique-marker-7d2f";
    private const string Manifest = "{\"operations\":[{\"key\":\"op_a\",\"displayName\":\"Read invoices\",\"http\":{\"method\":\"GET\",\"path\":\"/a\"}}]}";

    private readonly PrincipalKindHttpTests.PlatformFactory _fixture;
    private readonly CapturingLoggerProvider _logs = new();
    private readonly WebApplicationFactory<Program> _factory;

    /// <summary>Creates the class over its own derived host (with a log capture).</summary>
    /// <param name="fixture">The real Platform API host (with the service key pair).</param>
    public CredentialLoginsHttpTests(PrincipalKindHttpTests.PlatformFactory fixture)
    {
        _fixture = fixture;
        _factory = fixture.WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(_logs)));
    }

    /// <summary>Disposes the derived host.</summary>
    public void Dispose() => _factory.Dispose();

    private static object Wizard(string type = "browser", string connection = "Acme Portal", string login = "Portal login", string kind = "UsernamePassword") =>
        new { connectionType = type, connectionName = connection, loginName = login, kind };

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) => JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

    /// <summary>The login audit rows of a held tenant written since the test took its hold (audit rows outlive the hold, so the time floor keeps earlier tests' rows out).</summary>
    /// <param name="tenant">The held tenant.</param>
    /// <returns>The rows, oldest first.</returns>
    private async Task<List<AuditRow>> LoginAuditAsync(Guid tenant) =>
        await AuditRows.QueryAsync("TenantId = @t AND EventType LIKE N'credentials.login.%' AND OccurredAtUtc >= @since", ("@t", tenant), ("@since", _held!.AuditSince));

    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static Task<long> CountAsync(string sql, params (string Name, object Value)[] parameters) => PersonaTenant.ScalarAsync(sql, parameters);

    private void AssertNoSecretAnywhere(params string[] texts)
    {
        foreach (var text in texts.Concat(_logs.Entries.Select(e => e.Message)))
        {
            Assert.DoesNotContain(Username, text, StringComparison.Ordinal);
            Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        }
    }

    /// <summary>Creates an Active connection of an engine (a Published definition version, an Active revision with the pair); a Graph mailbox when requested.</summary>
    private static async Task<(Guid Id, string Name)> NewConnectionAsync(PersonaTenant t, string engine, string provider, string target, string? protocol = null)
    {
        var d = Guid.NewGuid();
        var v = Guid.NewGuid();
        var c = Guid.NewGuid();
        var r = Guid.NewGuid();
        var name = FixedTestData.UniqueName("conn");
        var admin = t.Users["Admin"];
        var checker = t.Users.TryGetValue("Approver", out var approver) ? approver : t.Users["Author"];
        await ExecAsync(
            @"INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, @K, @E, @P, N'Test definition', N'globe', @A);
              INSERT INTO connectors.ConnectorDefinitionVersions (DefinitionVersionId, DefinitionId, TenantId, VersionNumber, Status, ManifestJson, AuthoredBy) VALUES (@V, @D, @T, 1, N'Draft', @M, @A);
              UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Published', PublishedBy = @B, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H, StatusChangedBy = @B, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;
              INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, @N, @A);
              INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'https://api.example.test/v1', @Ty, @S, @A);",
            ("@D", d), ("@T", t.TenantId), ("@K", "tst" + d.ToString("N")[..12]), ("@E", engine), ("@P", provider), ("@A", admin), ("@V", v), ("@M", Manifest), ("@B", checker),
            ("@H", new string('a', 64)), ("@C", c), ("@N", name), ("@R", r), ("@Ty", target), ("@S", "own" + Guid.NewGuid().ToString("N")[..10]));
        if (protocol is not null)
        {
            await ExecAsync("INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, Port, MailboxAddress) VALUES (@T, @C, @R, @P, 443, N'ap@example.test');", ("@T", t.TenantId), ("@C", c), ("@R", r), ("@P", protocol));
        }

        await ExecAsync(
            "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @B, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R; UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;",
            ("@B", checker), ("@R", r), ("@C", c));
        return (c, name);
    }

    private async Task<(Guid AssetId, PersonaTenant Tenant)> CreatedAsync(string persona = "Admin", bool inOtherTenant = false)
    {
        var tenant = inOtherTenant ? _held!.Other! : (await HeldAsync()).Tenant;
        using var client = await tenant.ClientAsync(_factory, persona);
        using var response = await client.PostAsJsonAsync(Collection, Wizard());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return ((await JsonOf(response)).GetProperty("assetId").GetGuid(), tenant);
    }

    // ------------------------------------------------------------------ who may call

    /// <summary>No token is 401 on every route.</summary>
    [Fact]
    public async Task NoToken_Is401()
    {
        var tenant = (await HeldAsync()).Tenant;
        using var client = await tenant.ClientAsync(_factory, null);
        var asset = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Collection + "/capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Collection + "?connectionType=browser")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(Collection, Wizard())).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync($"{Collection}/{asset}", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"{Collection}/{asset}/usage")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync($"{Collection}/{asset}/vault-check", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"{Collection}/{asset}/vault-check")).StatusCode);
    }

    /// <summary>Every persona except Admin lacks connectors.manage: 403 on capabilities, list and create, and nothing is created.</summary>
    [Theory]
    [InlineData("Author")]
    [InlineData("Approver")]
    [InlineData("Viewer")]
    [InlineData(PersonaTenant.None)]
    public async Task PersonaWithoutConnectorsManage_Is403(string persona)
    {
        var tenant = (await HeldAsync()).Tenant;
        using var client = await tenant.ClientAsync(_factory, persona);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Collection + "/capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Collection + "?connectionType=browser")).StatusCode);
        using var post = await client.PostAsJsonAsync(Collection, Wizard());
        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);

        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.CredentialPresenceChecks WHERE TenantId = @T;", ("@T", tenant.TenantId)));
    }

    /// <summary>A service principal (a validly signed Runner token) is refused on every route: these are user routes.</summary>
    [Fact]
    public async Task ServicePrincipal_IsRefused()
    {
        var tenant = (await HeldAsync()).Tenant;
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
        var asset = Guid.NewGuid();

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Collection + "/capabilities")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Collection, Wizard())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PutAsJsonAsync($"{Collection}/{asset}", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{Collection}/{asset}/vault-check", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{Collection}/{asset}/vault-check")).StatusCode);
    }

    /// <summary>Capabilities say canAdd with no reason from permissions alone (no store is needed), and every response is no-store.</summary>
    [Fact]
    public async Task Capabilities_AreOpen_AndNoStore()
    {
        var tenant = (await HeldAsync()).Tenant;
        using var client = await tenant.ClientAsync(_factory, "Admin");

        using var response = await client.GetAsync(Collection + "/capabilities");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonOf(response);
        Assert.True(body.GetProperty("canAdd").GetBoolean());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("reason").ValueKind);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ create

    /// <summary>The wizard entry point (no connection yet): 201 with the pointer, the logical vault entry and the fields; the scope row is marked created; the asset has its kind; a vault check is queued; no vault file exists; the audit row is created/Granted.</summary>
    [Fact]
    public async Task Create_FromTheWizard_MakesAPointer_AndWritesNothingToAnyVault()
    {
        var tenant = (await HeldAsync()).Tenant;
        using var client = await tenant.ClientAsync(_factory, "Admin");

        using var response = await client.PostAsJsonAsync(Collection, Wizard());

        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        var body = JsonDocument.Parse(text).RootElement;
        Assert.Equal(new[] { "assetId", "fields", "kind", "loginName", "scopeName", "targetType", "vaultEntryName" }, body.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.Equal(("Browser", "acme-portal", "Portal login", "UsernamePassword"), (body.GetProperty("targetType").GetString(), body.GetProperty("scopeName").GetString(), body.GetProperty("loginName").GetString(), body.GetProperty("kind").GetString()));
        Assert.Equal($"credentials/{tenant.TenantId:D}/browser/acme-portal", body.GetProperty("vaultEntryName").GetString());
        Assert.Equal(new[] { "username", "password" }, body.GetProperty("fields").EnumerateArray().Select(f => f.GetString()).ToArray());
        var assetId = body.GetProperty("assetId").GetGuid();

        Assert.Equal(1, await CountAsync(
            "SELECT COUNT(*) FROM assets.Assets WHERE AssetId = @A AND TenantId = @T AND ProjectId IS NULL AND AssetTypeId = 5 AND CredentialTargetType = N'Browser' AND CredentialScopeName = N'acme-portal' AND CredentialKind = N'UsernamePassword';",
            ("@A", assetId), ("@T", tenant.TenantId)));
        Assert.Equal(1, await CountAsync(
            "SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T AND TargetType = N'Browser' AND ScopeName = N'acme-portal' AND CreatedAsLoginAt IS NOT NULL AND LoginWrittenAt IS NULL AND CreatedBy = @U;",
            ("@T", tenant.TenantId), ("@U", tenant.Users["Admin"])));
        Assert.Equal(1, await CountAsync(
            "SELECT COUNT(*) FROM security.CredentialPresenceChecks WHERE TenantId = @T AND TargetType = N'Browser' AND ScopeName = N'acme-portal' AND [Status] = N'Pending' AND RequestedBy = @U;",
            ("@T", tenant.TenantId), ("@U", tenant.Users["Admin"])));

        var audit = await LoginAuditAsync(tenant.TenantId);
        var granted = Assert.Single(audit);
        Assert.Equal(("credentials.login.created", "Granted"), (granted.EventType, granted.Outcome));
        using var attributes = JsonDocument.Parse(granted.Attributes);
        Assert.Equal(("Browser", "acme-portal", "UsernamePassword"), (attributes.RootElement.GetProperty("targetType").GetString(), attributes.RootElement.GetProperty("scopeName").GetString(), attributes.RootElement.GetProperty("kind").GetString()));
        Assert.Equal(tenant.Users["Admin"], granted.UserId);
        Assert.DoesNotContain("credentials/", granted.AllText, StringComparison.Ordinal);
        AssertNoSecretAnywhere(text, granted.AllText);
    }

    /// <summary>The connection-page entry point: the connection comes from connectionId (name and type read server-side, a wrong connectionName sent beside it is ignored); a Graph mailbox takes only a Microsoft 365 app and its fields are tenantId, clientId, clientSecret; a SQL login never takes one.</summary>
    [Fact]
    public async Task Create_ByConnectionId_ReadsTheConnectionServerSide_AndAppliesTheKindRule()
    {
        var tenant = (await HeldAsync(withOther: true)).Tenant;
        var (erp, erpName) = await NewConnectionAsync(tenant, "Relational", "SqlServer", "Relational");
        var (graph, _) = await NewConnectionAsync(tenant, "Mailbox", "mailbox", "Mailbox", protocol: "graph");
        using var client = await tenant.ClientAsync(_factory, "Admin");

        using var sql = await client.PostAsJsonAsync(Collection, new { connectionId = erp, connectionType = "browser", connectionName = "Ignored client name", loginName = "Erp login", kind = "UsernamePassword" });
        var sqlBody = await JsonOf(sql);
        Assert.Equal(HttpStatusCode.Created, sql.StatusCode);
        Assert.Equal(("Relational", erpName.ToLowerInvariant().Replace(' ', '-')), (sqlBody.GetProperty("targetType").GetString(), sqlBody.GetProperty("scopeName").GetString()));

        using var sqlApp = await client.PostAsJsonAsync(Collection, new { connectionId = erp, loginName = "Erp app", kind = "Microsoft365App" });
        Assert.Equal(HttpStatusCode.BadRequest, sqlApp.StatusCode);
        Assert.Equal("LOGIN_KIND_NOT_ACCEPTED", (await JsonOf(sqlApp)).GetProperty("code").GetString());

        using var graphPassword = await client.PostAsJsonAsync(Collection, new { connectionId = graph, loginName = "Graph password", kind = "UsernamePassword" });
        Assert.Equal("LOGIN_KIND_NOT_ACCEPTED", (await JsonOf(graphPassword)).GetProperty("code").GetString());

        using var graphApp = await client.PostAsJsonAsync(Collection, new { connectionId = graph, loginName = "Graph app", kind = "Microsoft365App" });
        var graphBody = await JsonOf(graphApp);
        Assert.Equal(HttpStatusCode.Created, graphApp.StatusCode);
        Assert.Equal(new[] { "tenantId", "clientId", "clientSecret" }, graphBody.GetProperty("fields").EnumerateArray().Select(f => f.GetString()).ToArray());
        Assert.Equal("Microsoft365App", graphBody.GetProperty("kind").GetString());
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM assets.Assets WHERE AssetId = @A AND CredentialKind = N'Microsoft365App';", ("@A", graphBody.GetProperty("assetId").GetGuid())));

        // Another tenant's connection id and an unknown one are the same 404; nothing is created for them.
        var other = _held!.Other!;
        var (foreign, _) = await NewConnectionAsync(other, "Relational", "SqlServer", "Relational");
        using var foreignResponse = await client.PostAsJsonAsync(Collection, new { connectionId = foreign, loginName = "Foreign", kind = "UsernamePassword" });
        using var unknown = await client.PostAsJsonAsync(Collection, new { connectionId = Guid.NewGuid(), loginName = "Unknown", kind = "UsernamePassword" });
        Assert.Equal(HttpStatusCode.NotFound, foreignResponse.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal((await JsonOf(foreignResponse)).GetProperty("title").GetString(), (await JsonOf(unknown)).GetProperty("title").GetString());
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", other.TenantId)));
    }

    /// <summary>ANY value member is 400 LOGIN_VALUES_NOT_ACCEPTED with the plain message, audited Denied; the value is in no response, audit column or log line; nothing is created or queued.</summary>
    [Theory]
    [InlineData("username")]
    [InlineData("password")]
    [InlineData("Password")]
    [InlineData("secret")]
    [InlineData("apiKey")]
    [InlineData("token")]
    [InlineData("clientSecret")]
    [InlineData("value")]
    public async Task AValueInTheBody_IsRefused_AndNeverKept(string member)
    {
        var tenant = (await HeldAsync()).Tenant;
        using var client = await tenant.ClientAsync(_factory, "Admin");
        var body = new Dictionary<string, string> { ["connectionType"] = "browser", ["connectionName"] = "Portal", ["loginName"] = "Portal login", ["kind"] = "UsernamePassword", [member] = Password };

        using var response = await client.PostAsJsonAsync(Collection, body);

        var text = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = JsonDocument.Parse(text).RootElement;
        Assert.Equal("LOGIN_VALUES_NOT_ACCEPTED", problem.GetProperty("code").GetString());
        Assert.Equal("Logins are stored in your vault by your vault team; the platform never takes the values.", problem.GetProperty("title").GetString());
        Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
        if (member != "value")
        {
            Assert.DoesNotContain(member, text, StringComparison.OrdinalIgnoreCase); // the member name is never echoed either ("value" is skipped only because the fixed message says "values")
        }
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.CredentialPresenceChecks WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        var audit = await LoginAuditAsync(tenant.TenantId);
        var denied = Assert.Single(audit);
        Assert.Equal(("Denied", "LOGIN_VALUES_NOT_ACCEPTED"), (denied.Outcome, denied.ReasonCode));
        AssertNoSecretAnywhere(text, denied.AllText);
    }

    /// <summary>A member outside the allow-list (a client trying to choose the scope, the target type or the tenant) is 400 LOGIN_INVALID and nothing is created.</summary>
    [Theory]
    [InlineData("scopeName")]
    [InlineData("targetType")]
    [InlineData("vaultEntryName")]
    [InlineData("scope")]
    public async Task AClientCannotChooseTheScopeOrTheEntryName(string member)
    {
        var tenant = (await HeldAsync()).Tenant;
        using var client = await tenant.ClientAsync(_factory, "Admin");
        var body = new Dictionary<string, string> { ["connectionType"] = "browser", ["connectionName"] = "Portal", ["loginName"] = "Portal login", ["kind"] = "UsernamePassword", [member] = "credentials/other-tenant/browser/evil" };

        using var response = await client.PostAsJsonAsync(Collection, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("LOGIN_INVALID", (await JsonOf(response)).GetProperty("code").GetString());
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
    }

    /// <summary>The entry name is derived from the CALLER's tenant (two tenants with the same connection name get their own tenant id in the name); the DynamicRole setting shows the role name instead; neither holds a mount or prefix.</summary>
    [Fact]
    public async Task TheEntryName_IsTenantBound_AndFollowsTheVaultEntryFormSetting()
    {
        var a = (await HeldAsync(withOther: true)).Tenant;
        var b = _held!.Other!;
        using var clientA = await a.ClientAsync(_factory, "Admin");
        using var clientB = await b.ClientAsync(_factory, "Admin");

        var nameA = (await JsonOf(await clientA.PostAsJsonAsync(Collection, Wizard("sql-server", "Erp DB", "Erp login")))).GetProperty("vaultEntryName").GetString();
        var nameB = (await JsonOf(await clientB.PostAsJsonAsync(Collection, Wizard("sql-server", "Erp DB", "Erp login")))).GetProperty("vaultEntryName").GetString();

        Assert.Equal($"credentials/{a.TenantId:D}/relational/erp-db", nameA);
        Assert.Equal($"credentials/{b.TenantId:D}/relational/erp-db", nameB);

        using var dynamic = _fixture.WithWebHostBuilder(builder => builder.UseSetting("CredentialLogins:VaultEntryForm", "DynamicRole"));
        using var dynamicClient = await a.ClientAsync(dynamic, "Admin");
        var role = (await JsonOf(await dynamicClient.PostAsJsonAsync(Collection, Wizard("sql-server", "Erp DB", "Erp login two")))).GetProperty("vaultEntryName").GetString();
        Assert.Equal($"t{a.TenantId:N}_relational_erp-db-2", role);
    }

    /// <summary>The target type is derived from the connection type; REST is refused with LOGIN_TYPE_NOT_SUPPORTED (and audited Denied); the same connection name takes -2.</summary>
    [Fact]
    public async Task Create_DerivesTargetTypes_RefusesRest_AndSuffixesCollisions()
    {
        var tenant = (await HeldAsync()).Tenant;
        using var client = await tenant.ClientAsync(_factory, "Admin");

        using var sql = await client.PostAsJsonAsync(Collection, Wizard("sql-server", "Erp DB", "Erp login"));
        using var mailbox = await client.PostAsJsonAsync(Collection, Wizard("mailbox", "Invoices Inbox", "Inbox login"));
        using var first = await client.PostAsJsonAsync(Collection, Wizard("browser", "Acme Portal", "Portal login"));
        using var second = await client.PostAsJsonAsync(Collection, Wizard("browser", "Acme Portal", "Portal login two"));
        using var rest = await client.PostAsJsonAsync(Collection, Wizard("rest-api", "Crm", "Crm login"));

        Assert.Equal("Relational", (await JsonOf(sql)).GetProperty("targetType").GetString());
        Assert.Equal("Mailbox", (await JsonOf(mailbox)).GetProperty("targetType").GetString());
        Assert.Equal("acme-portal", (await JsonOf(first)).GetProperty("scopeName").GetString());
        Assert.Equal("acme-portal-2", (await JsonOf(second)).GetProperty("scopeName").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, rest.StatusCode);
        Assert.Equal("LOGIN_TYPE_NOT_SUPPORTED", (await JsonOf(rest)).GetProperty("code").GetString());
        var audit = await LoginAuditAsync(tenant.TenantId);
        Assert.Contains(audit, r => r.Outcome == "Denied" && r.ReasonCode == "LOGIN_TYPE_NOT_SUPPORTED");
        Assert.Equal(4, audit.Count(r => r.Outcome == "Granted"));
    }

    /// <summary>A scope on the platform list cannot be squatted: the next free name is used instead.</summary>
    [Fact]
    public async Task Create_NeverUsesAPlatformListScope()
    {
        var tenant = (await HeldAsync()).Tenant;
        var connection = "Platform Taken " + Guid.NewGuid().ToString("N")[..6];
        var baseScope = connection.ToLowerInvariant().Replace(' ', '-');
        await PersonaTenant.ScalarAsync("INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) VALUES (N'Browser', @S); SELECT 1;", ("@S", baseScope));
        using var client = await tenant.ClientAsync(_factory, "Admin");

        using var response = await client.PostAsJsonAsync(Collection, Wizard("browser", connection, "Squat " + baseScope));

        Assert.Equal(baseScope + "-2", (await JsonOf(response)).GetProperty("scopeName").GetString());
    }

    /// <summary>An asset (of any type) already holding the name is 409 LOGIN_NAME_TAKEN; nothing is stored, and no Granted row is written.</summary>
    [Fact]
    public async Task Create_NameTaken_Is409_AndStoresNothing()
    {
        var tenant = (await HeldAsync()).Tenant;
        await PersonaTenant.ScalarAsync("INSERT INTO assets.Assets (AssetId, TenantId, Name, AssetTypeId, TextValue) VALUES (NEWID(), @T, N'Taken name', 1, N'x'); SELECT 1;", ("@T", tenant.TenantId));
        using var client = await tenant.ClientAsync(_factory, "Admin");

        using var response = await client.PostAsJsonAsync(Collection, Wizard(login: "Taken name"));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("LOGIN_NAME_TAKEN", (await JsonOf(response)).GetProperty("code").GetString());
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.DoesNotContain(await LoginAuditAsync(tenant.TenantId), r => r.Outcome == "Granted");
    }

    /// <summary>Bad fields are 400 LOGIN_INVALID naming the field only; nothing is stored.</summary>
    [Theory]
    [InlineData("connectionName", "   ")]
    [InlineData("loginName", "")]
    [InlineData("kind", "")]
    [InlineData("kind", "Password")]
    public async Task Create_InvalidField_Is400_NamingTheFieldOnly(string field, string value)
    {
        var tenant = (await HeldAsync()).Tenant;
        using var client = await tenant.ClientAsync(_factory, "Admin");
        var body = new Dictionary<string, string> { ["connectionType"] = "browser", ["connectionName"] = "Portal", ["loginName"] = "Portal login", ["kind"] = "UsernamePassword" };
        body[field] = value;

        using var response = await client.PostAsJsonAsync(Collection, body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await JsonOf(response);
        Assert.Equal(("LOGIN_INVALID", field), (problem.GetProperty("code").GetString(), problem.GetProperty("field").GetString()));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
    }

    /// <summary>A malformed body, a non-object body, a non-string member and an oversize body are fixed 400s that echo nothing.</summary>
    [Fact]
    public async Task Create_MalformedOrOversizeBody_IsAFixed400_ThatEchoesNothing()
    {
        var tenant = (await HeldAsync()).Tenant;
        using var client = await tenant.ClientAsync(_factory, "Admin");
        var hostile = new[]
        {
            "{\"loginName\": " + Password + "}",
            "[\"" + Password + "\"]",
            "{\"connectionType\":\"browser\",\"connectionName\":\"x\",\"loginName\":12345,\"kind\":\"UsernamePassword\"}",
            "{\"connectionType\":\"browser\",\"connectionName\":\"" + new string('p', 9000) + "\",\"loginName\":\"y\",\"kind\":\"UsernamePassword\"}",
            string.Empty,
        };

        foreach (var json in hostile)
        {
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(Collection, content);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var text = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
            Assert.Contains("LOGIN_INVALID", text, StringComparison.Ordinal);
        }

        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        AssertNoSecretAnywhere();
    }

    /// <summary>The 10-per-user rate limit answers 429 LOGIN_RATE_LIMITED; the limited request creates nothing and is audited Denied.</summary>
    [Fact]
    public async Task Create_IsRateLimited_PerUser()
    {
        var tenant = (await HeldAsync()).Tenant;
        using var client = await tenant.ClientAsync(_factory, "Admin");
        for (var i = 0; i < 10; i++)
        {
            using var ok = await client.PostAsJsonAsync(Collection, Wizard("browser", "Site " + i, "Login " + i));
            Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        }

        using var limited = await client.PostAsJsonAsync(Collection, Wizard("browser", "Site eleven", "Login eleven"));

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("LOGIN_RATE_LIMITED", (await JsonOf(limited)).GetProperty("code").GetString());
        Assert.Equal(10, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.Contains(await LoginAuditAsync(tenant.TenantId), r => r.Outcome == "Denied" && r.ReasonCode == "LOGIN_RATE_LIMITED");
    }

    // ------------------------------------------------------------------ list

    /// <summary>The list shows the tenant's saved logins of the type with the connection count, never another tenant's logins.</summary>
    [Fact]
    public async Task List_ShowsSavedLoginsByType_ForTheTenantOnly()
    {
        var tenant = (await HeldAsync(withOther: true)).Tenant;
        var other = _held!.Other!;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var otherAdmin = await other.ClientAsync(_factory, "Admin");
        using var added = await admin.PostAsJsonAsync(Collection, Wizard("browser", "Acme Portal", "Portal login"));
        using var mailbox = await admin.PostAsJsonAsync(Collection, Wizard("mailbox", "Inbox", "Inbox login"));
        using var foreign = await otherAdmin.PostAsJsonAsync(Collection, Wizard("browser", "Other Portal", "Other portal login"));
        var assetId = (await JsonOf(added)).GetProperty("assetId").GetGuid();

        using var response = await admin.GetAsync(Collection + "?connectionType=browser");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        var item = Assert.Single(JsonDocument.Parse(text).RootElement.EnumerateArray());
        Assert.Equal(assetId, item.GetProperty("assetId").GetGuid());
        Assert.Equal(("Portal login", "Browser", "acme-portal", 0, 0), (item.GetProperty("name").GetString(), item.GetProperty("targetType").GetString(), item.GetProperty("scopeName").GetString(), item.GetProperty("connectionCount").GetInt32(), item.GetProperty("activeConnectionCount").GetInt32()));
        Assert.DoesNotContain("Other Portal", text, StringComparison.Ordinal);
        using var rest = await admin.GetAsync(Collection + "?connectionType=rest-api");
        Assert.Equal(HttpStatusCode.BadRequest, rest.StatusCode);
    }

    /// <summary>Revision 3 fix: the mailbox list takes mailboxProtocol and filters with the kind rule (a Microsoft 365 mailbox never sees a password login, IMAP never a Microsoft 365 app); each item carries kind, kindLabel and the vault state of its pair from the check table; no value or entry name appears.</summary>
    [Fact]
    public async Task List_FiltersMailboxLoginsByProtocol_AndCarriesKindAndVaultState()
    {
        var tenant = (await HeldAsync()).Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var pw = await admin.PostAsJsonAsync(Collection, Wizard("mailbox", "Imap Box", "Imap password login", "UsernamePassword"));
        using var app = await admin.PostAsJsonAsync(Collection, new { connectionType = "mailbox", connectionName = "Graph Box", loginName = "Graph app login", kind = "Microsoft365App", mailboxProtocol = "graph" });
        Assert.Equal(HttpStatusCode.Created, pw.StatusCode);
        Assert.Equal(HttpStatusCode.Created, app.StatusCode);
        var appId = (await JsonOf(app)).GetProperty("assetId").GetGuid();
        var pwId = (await JsonOf(pw)).GetProperty("assetId").GetGuid();
        await ExecAsync("UPDATE security.CredentialPresenceChecks SET [Status] = N'Done', Result = N'Present', CheckedAt = SYSUTCDATETIME() WHERE TenantId = @T AND ScopeName = N'graph-box';", ("@T", tenant.TenantId));

        using var graph = await admin.GetAsync(Collection + "?connectionType=mailbox&mailboxProtocol=graph");
        using var imap = await admin.GetAsync(Collection + "?connectionType=mailbox&mailboxProtocol=imap");
        using var both = await admin.GetAsync(Collection + "?connectionType=mailbox");
        using var bad = await admin.GetAsync(Collection + "?connectionType=mailbox&mailboxProtocol=pop3");

        var graphText = await graph.Content.ReadAsStringAsync();
        var graphItem = Assert.Single(JsonDocument.Parse(graphText).RootElement.EnumerateArray());
        Assert.Equal(appId, graphItem.GetProperty("assetId").GetGuid());
        Assert.Equal(("Microsoft365App", "Microsoft 365 app"), (graphItem.GetProperty("kind").GetString(), graphItem.GetProperty("kindLabel").GetString()));
        var vault = graphItem.GetProperty("vault");
        Assert.Equal(("Done", "Present"), (vault.GetProperty("status").GetString(), vault.GetProperty("result").GetString()));
        Assert.Equal(new[] { "checkedAt", "result", "status" }, vault.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        Assert.NotEqual(JsonValueKind.Null, vault.GetProperty("checkedAt").ValueKind);
        var imapItem = Assert.Single(JsonDocument.Parse(await imap.Content.ReadAsStringAsync()).RootElement.EnumerateArray());
        Assert.Equal((pwId, "UsernamePassword", "Mailbox login", "Pending"), (imapItem.GetProperty("assetId").GetGuid(), imapItem.GetProperty("kind").GetString(), imapItem.GetProperty("kindLabel").GetString(), imapItem.GetProperty("vault").GetProperty("status").GetString()));
        Assert.Equal(2, JsonDocument.Parse(await both.Content.ReadAsStringAsync()).RootElement.GetArrayLength());
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.DoesNotContain("credentials/", graphText, StringComparison.OrdinalIgnoreCase);
        AssertNoSecretAnywhere(graphText);
    }

    // ------------------------------------------------------------------ replace (retired)

    /// <summary>R3-B2: replacing a login is retired for everyone: 410 LOGIN_REPLACE_RETIRED with the plain message, whatever the body (a hostile or malformed body is never read), nothing is written and each call writes one Denied audit row (LOGIN_REPLACE_RETIRED) with no value.</summary>
    [Fact]
    public async Task Replace_IsRetired_AndTheBodyIsNeverRead()
    {
        var (assetId, tenant) = await CreatedAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        using var viewer = await tenant.ClientAsync(_factory, "Viewer");
        var before = (await LoginAuditAsync(tenant.TenantId)).Count;

        foreach (var client in new[] { admin, viewer })
        {
            using var withValues = await client.PutAsJsonAsync($"{Collection}/{assetId}", new { username = Username, password = Password });
            using var malformed = await client.PutAsync($"{Collection}/{assetId}", new StringContent("{not json " + Password, Encoding.UTF8, "application/json"));
            using var missing = await client.PutAsJsonAsync($"{Collection}/{Guid.NewGuid()}", new { });
            foreach (var response in new[] { withValues, malformed, missing })
            {
                Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
                var text = await response.Content.ReadAsStringAsync();
                Assert.DoesNotContain(Password, text, StringComparison.Ordinal);
                var problem = JsonDocument.Parse(text).RootElement;
                Assert.Equal("LOGIN_REPLACE_RETIRED", problem.GetProperty("code").GetString());
                Assert.Equal("Change the login in your vault; the platform reads it from there at run time.", problem.GetProperty("title").GetString());
            }
        }

        // SE-R3-01: each refused call writes one Denied row (reason LOGIN_REPLACE_RETIRED), never a Granted one, and no value.
        var rows = await LoginAuditAsync(tenant.TenantId);
        Assert.Equal(before + 6, rows.Count);
        var replaced = rows.Where(r => r.EventType == "credentials.login.replaced").ToList();
        Assert.Equal(6, replaced.Count);
        Assert.All(replaced, r =>
        {
            Assert.Equal("Denied", r.Outcome);
            Assert.Equal("LOGIN_REPLACE_RETIRED", r.ReasonCode);
            Assert.DoesNotContain(Password, r.AllText, StringComparison.Ordinal);
            Assert.DoesNotContain(Username, r.AllText, StringComparison.Ordinal);
        });
        AssertNoSecretAnywhere();
    }

    // ------------------------------------------------------------------ vault check

    /// <summary>POST 202 { checkId } queues one Pending row per pair (a second request returns the same id); GET returns notChecked, Pending, then the Broker's answer; the request is audited Granted and nothing about the vault is returned.</summary>
    [Fact]
    public async Task VaultCheck_QueuesOnePendingRow_AndReadsTheBrokersAnswer()
    {
        var tenant = (await HeldAsync()).Tenant;
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        var created = await JsonOf(await admin.PostAsJsonAsync(Collection, Wizard()));
        var asset = created.GetProperty("assetId").GetGuid();
        // Close the check the create queued, as the Broker would, so the route is shown from a clean state.
        await ExecAsync("UPDATE security.CredentialPresenceChecks SET [Status] = N'Done', Result = N'Absent', CheckedAt = SYSUTCDATETIME() WHERE TenantId = @T;", ("@T", tenant.TenantId));
        using var absent = await admin.GetAsync($"{Collection}/{asset}/vault-check");
        var absentBody = await JsonOf(absent);
        Assert.Equal(("Done", "Absent"), (absentBody.GetProperty("status").GetString(), absentBody.GetProperty("result").GetString()));
        Assert.Equal(new[] { "checkId", "checkedAt", "result", "status" }, absentBody.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());

        using var first = await admin.PostAsync($"{Collection}/{asset}/vault-check", null);
        using var second = await admin.PostAsync($"{Collection}/{asset}/vault-check", null);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
        var firstId = (await JsonOf(first)).GetProperty("checkId").GetGuid();
        Assert.Equal(firstId, (await JsonOf(second)).GetProperty("checkId").GetGuid());
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM security.CredentialPresenceChecks WHERE TenantId = @T AND [Status] = N'Pending';", ("@T", tenant.TenantId)));

        using var pending = await admin.GetAsync($"{Collection}/{asset}/vault-check");
        var pendingBody = await JsonOf(pending);
        Assert.Equal(("Pending", firstId), (pendingBody.GetProperty("status").GetString(), pendingBody.GetProperty("checkId").GetGuid()));

        await ExecAsync("UPDATE security.CredentialPresenceChecks SET [Status] = N'Done', Result = N'Present', CheckedAt = SYSUTCDATETIME() WHERE CheckId = @I;", ("@I", firstId));
        var done = await JsonOf(await admin.GetAsync($"{Collection}/{asset}/vault-check"));
        Assert.Equal(("Done", "Present"), (done.GetProperty("status").GetString(), done.GetProperty("result").GetString()));

        var audit = (await LoginAuditAsync(tenant.TenantId)).Where(r => r.EventType == "credentials.login.vault-check-requested").ToList();
        Assert.Equal(2, audit.Count(r => r.Outcome == "Granted"));
        using var attributes = JsonDocument.Parse(audit.First().Attributes);
        Assert.Equal(asset, attributes.RootElement.GetProperty("assetId").GetGuid());
        Assert.All(audit, r => Assert.DoesNotContain("credentials/", r.AllText, StringComparison.Ordinal));
    }

    /// <summary>The vault-check routes use the usage route's visibility rules: the asset is found first (a missing asset, another tenant's and an unreachable project's are the same 404, even for a caller with no persona), then agents.view (and, for a shared asset, a managing permission) is required (403).</summary>
    [Fact]
    public async Task VaultCheck_UsesTheUsageRoutesVisibilityRules()
    {
        await HeldAsync(withOther: true);
        var (shared, tenant) = await CreatedAsync();
        var (foreignAsset, _) = await CreatedAsync(inOtherTenant: true);
        var project = Guid.NewGuid();
        await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, N'Hidden project', 1, @U);", ("@P", project), ("@T", tenant.TenantId), ("@U", tenant.Users["Admin"]));
        var hiddenAsset = Guid.NewGuid();
        await ExecAsync("INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, @P, N'Hidden login', 5, N'Browser', N'hidden-login');", ("@A", hiddenAsset), ("@T", tenant.TenantId), ("@P", project));
        using var nobody = await tenant.ClientAsync(_factory, PersonaTenant.None);
        using var viewer = await tenant.ClientAsync(_factory, "Viewer");
        using var admin = await tenant.ClientAsync(_factory, "Admin");

        foreach (var client in new[] { nobody, viewer, admin })
        {
            foreach (var id in new[] { Guid.NewGuid(), foreignAsset })
            {
                Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"{Collection}/{id}/vault-check", null)).StatusCode);
                Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Collection}/{id}/vault-check")).StatusCode);
            }
        }

        // A project asset of a project the caller is not a member of: the same 404 for a non-Admin; a tenant Admin reaches every project.
        Assert.Equal(HttpStatusCode.NotFound, (await viewer.PostAsync($"{Collection}/{hiddenAsset}/vault-check", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"{Collection}/{hiddenAsset}/vault-check", null)).StatusCode);

        // A shared asset: a caller with no agents.view or no managing permission is 403, after the asset was found.
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.PostAsync($"{Collection}/{shared}/vault-check", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync($"{Collection}/{shared}/vault-check")).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"{Collection}/{shared}/vault-check", null)).StatusCode);
    }

    /// <summary>SE-R3-02: a project-A asset that points at a pair registered for project B is the same 404 on both vault-check routes and shows notChecked in the saved-logins list, even when a Done check exists for that pair; nothing is queued.</summary>
    [Fact]
    public async Task VaultCheck_RefusesAPairRegisteredForAnotherProject()
    {
        var tenant = (await HeldAsync()).Tenant;
        var projectA = Guid.NewGuid();
        var projectB = Guid.NewGuid();
        foreach (var project in new[] { projectA, projectB })
        {
            await ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);", ("@P", project), ("@T", tenant.TenantId), ("@N", "Proj " + project.ToString("N")), ("@U", tenant.Users["Admin"]));
        }

        var scope = "pb" + Guid.NewGuid().ToString("N")[..12];
        var assetA = Guid.NewGuid();
        await ExecAsync("INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName, CredentialKind) VALUES (@A, @T, @P, N'A login', 5, N'Browser', @S, N'UsernamePassword');", ("@A", assetA), ("@T", tenant.TenantId), ("@P", projectA), ("@S", scope));
        await ExecAsync("INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy, ProjectId, CreatedAsLoginAt) VALUES (@T, N'Browser', @S, @U, @P, SYSUTCDATETIME());", ("@T", tenant.TenantId), ("@S", scope), ("@U", tenant.Users["Admin"]), ("@P", projectB));
        await ExecAsync("INSERT INTO security.CredentialPresenceChecks (TenantId, TargetType, ScopeName, RequestedBy, [Status], Result, CheckedAt) VALUES (@T, N'Browser', @S, @U, N'Done', N'Present', SYSUTCDATETIME());", ("@T", tenant.TenantId), ("@S", scope), ("@U", tenant.Users["Admin"]));
        using var admin = await tenant.ClientAsync(_factory, "Admin");

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"{Collection}/{assetA}/vault-check", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{Collection}/{assetA}/vault-check")).StatusCode);
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.CredentialPresenceChecks WHERE TenantId = @T AND [Status] = N'Pending';", ("@T", tenant.TenantId)));

        var list = await JsonOf(await admin.GetAsync(Collection + "?connectionType=browser"));
        var row = list.EnumerateArray().Single(e => e.GetProperty("assetId").GetGuid() == assetA);
        Assert.Equal("notChecked", row.GetProperty("vault").GetProperty("status").GetString());
    }

    /// <summary>10 requests per user per 10 minutes: the 11th is 429 VAULT_CHECK_RATE_LIMITED, audited Denied; nothing new is queued.</summary>
    [Fact]
    public async Task VaultCheck_IsRateLimited_PerUser()
    {
        var (asset, tenant) = await CreatedAsync();
        using var admin = await tenant.ClientAsync(_factory, "Admin");
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(HttpStatusCode.Accepted, (await admin.PostAsync($"{Collection}/{asset}/vault-check", null)).StatusCode);
        }

        using var limited = await admin.PostAsync($"{Collection}/{asset}/vault-check", null);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("VAULT_CHECK_RATE_LIMITED", (await JsonOf(limited)).GetProperty("code").GetString());
        Assert.Contains(await LoginAuditAsync(tenant.TenantId), r => r.EventType == "credentials.login.vault-check-requested" && r.Outcome == "Denied" && r.ReasonCode == "VAULT_CHECK_RATE_LIMITED");
        Assert.Equal(1, await CountAsync("SELECT COUNT(*) FROM security.CredentialPresenceChecks WHERE TenantId = @T AND [Status] = N'Pending';", ("@T", tenant.TenantId)));
    }

    // ------------------------------------------------------------------ fail closed

    /// <summary>When the REQUIRED audit write fails the answer is 503 and nothing is created (no scope row, no asset, no check); a vault check request is held to the same rule.</summary>
    [Fact]
    public async Task WhenTheRequiredAuditWriteFails_Is503_AndNothingIsCreatedOrQueued()
    {
        var tenant = (await HeldAsync()).Tenant;
        using var failing = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IAuditStore>(sp => new SelectivelyFailingAuditStore(
                ActivatorUtilities.CreateInstance<SqlAuditStore>(sp), new[] { "credentials.login.created", "credentials.login.vault-check-requested" })))));
        using var client = await tenant.ClientAsync(failing, "Admin");

        using var create = await client.PostAsJsonAsync(Collection, Wizard());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, create.StatusCode);
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.TenantCredentialScopes WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM assets.Assets WHERE TenantId = @T;", ("@T", tenant.TenantId)));
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.CredentialPresenceChecks WHERE TenantId = @T;", ("@T", tenant.TenantId)));

        var (asset, checkTenant) = await CreatedAsync();
        await ExecAsync("DELETE FROM security.CredentialPresenceChecks WHERE TenantId = @T;", ("@T", checkTenant.TenantId));
        using var checkClient = await checkTenant.ClientAsync(failing, "Admin");
        using var check = await checkClient.PostAsync($"{Collection}/{asset}/vault-check", null);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, check.StatusCode);
        Assert.Equal(0, await CountAsync("SELECT COUNT(*) FROM security.CredentialPresenceChecks WHERE TenantId = @T;", ("@T", checkTenant.TenantId)));
        AssertNoSecretAnywhere();
    }

    // ------------------------------------------------------------------ audit pipeline and host composition

    /// <summary>The create route binds no body parameter and the event types declare no username, password, connection name, login name or entry name attribute, so the audited pipeline cannot harvest them; the retired types stay registered so old rows read.</summary>
    [Fact]
    public void AuditPipeline_CannotHarvestTheBody()
    {
        var catalog = _factory.Services.GetRequiredService<AuditEventTypeCatalog>();
        foreach (var type in new[] { "credentials.login.created", "credentials.login.vault-check-requested", "credentials.login.stored", "credentials.login.replaced" })
        {
            var definition = catalog.All.SingleOrDefault(d => d.EventType == type);
            Assert.NotNull(definition);
            Assert.Equal(new[] { "activeConnectionCount", "assetId", "kind", "projectId", "scopeName", "targetType" }, definition!.Attributes.Select(a => a.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
        }
    }

    /// <summary>The controller's actions bind no body, only ids and a cancellation token.</summary>
    [Fact]
    public void TheControllersActions_BindNoBody()
    {
        var controller = typeof(AgentPlatform.WebApiGateway.Api.Controllers.CredentialLoginsController);
        foreach (var action in new[] { "Create", "Replace", "RequestVaultCheck", "GetVaultCheck", "Usage" })
        {
            var method = controller.GetMethod(action)!;
            Assert.DoesNotContain(method.GetParameters(), p => p.GetCustomAttributes(typeof(Microsoft.AspNetCore.Mvc.FromBodyAttribute), false).Length > 0);
            Assert.All(method.GetParameters(), p => Assert.True(p.ParameterType == typeof(Guid) || p.ParameterType == typeof(CancellationToken)));
        }
    }

    /// <summary>Host composition: CredentialLogins:Store is obsolete and ignored (no value stops the host); CredentialLogins:VaultEntryForm is Static, DynamicRole or the host stops; no login vault writer type exists any more.</summary>
    [Fact]
    public void HostComposition_IgnoresTheObsoleteStore_AndValidatesTheEntryForm()
    {
        IConfiguration Config(string? store, string? form = null) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["CredentialLogins:Store"] = store,
            ["CredentialLogins:VaultEntryForm"] = form,
        }).Build();

        foreach (var store in new[] { null, "None", "Development", "HashiCorp", "anything" })
        {
            var services = new ServiceCollection().AddCredentialLoginsHost(Config(store), new FakeEnvironment("Production"));
            Assert.Contains(services, d => d.ServiceType == typeof(ILoginEntryNamer));
        }

        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddCredentialLoginsHost(Config(null, "secret/path-prefix"), new FakeEnvironment("Development")));
        Assert.Contains(new ServiceCollection().AddCredentialLoginsHost(Config(null, "DynamicRole"), new FakeEnvironment("Production")), d => d.ServiceType == typeof(ILoginEntryNamer));

        Assert.Null(Type.GetType("AgentPlatform.Secrets.Application.ICredentialSecretWriter, AgentPlatform.Secrets.Application"));
        Assert.Null(typeof(CredentialLoginHost).Assembly.GetType("AgentPlatform.PlatformApi.CredentialSecretWriterVault"));
        Assert.Null(typeof(CredentialLoginService).Assembly.GetType("AgentPlatform.CredentialHosts.Application.ICredentialLoginVault"));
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
