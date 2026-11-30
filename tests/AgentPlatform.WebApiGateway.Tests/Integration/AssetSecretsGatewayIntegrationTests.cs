// File: AssetSecretsGatewayIntegrationTests.cs
// build-asset-secrets: secret Text assets through the real Gateway host (real JWT validation, real
// personas, the real AssetsController, the real writer, store and management reader over the real
// database). Proves, over HTTP:
//   * the wire contract: request "isSecret"; response items carry "isSecret", "valueWithheld" and a null
//     "valuePreview" for a secret asset, on the tenant list and on the per-project list;
//   * the secret value never appears anywhere in a list response body, for any read path;
//   * isSecret is Text-only (400 with the existing validation shape), a secret needs a value on create;
//   * an edit may replace the value, or omit it and keep the stored one;
//   * turning the flag off needs a value in the same request (400 otherwise, nothing changes);
//   * a Viewer can read (withheld) but not write; another tenant sees nothing; a foreign project id gets
//     the same 404 as a missing one.

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Secret Text assets over the real Gateway.</summary>
public sealed class AssetSecretsGatewayIntegrationTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string SecretValue = "gw-secret-VALUE-77aa";

    private readonly AuthAndHealthIntegrationTests.GatewayFactory _factory;
    private TestSupport.IsolationLock _lock = null!;

    /// <summary>
    /// Locks the fixed Test Settings tenant: the tests create tenant-wide assets by fixed names (create-only, so a second creation of "TenantToken" would be
    /// refused), which needs a tenant that is this test's alone.
    /// </summary>
    /// <remarks>Steps: 1. Take the Settings lock (the purge removes assets a crashed holder left).</remarks>
    public async Task InitializeAsync() => _lock = await TestSupport.IsolationLock.AcquireAsync(FixedTestData.TestSettings);

    /// <summary>Removes the assets the test created and releases the Settings lock (its reset removes the projects).</summary>
    /// <returns>A task that completes when the lock is released.</returns>
    public async Task DisposeAsync() => await _lock.DisposeAsync();

    /// <summary>Creates the class over the shared real host.</summary>
    /// <param name="factory">The real Gateway host.</param>
    public AssetSecretsGatewayIntegrationTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    private async Task<HttpClient> ClientAsync(Guid userId, Guid tenantId)
    {
        var client = _factory.CreateClient();
        var response = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(userId, tenantId));
        response.EnsureSuccessStatusCode();
        var token = (await response.Content.ReadFromJsonAsync<DevTokenHttpResponse>())!.AccessToken;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<Guid> SeedProjectAsync(Guid tenantId, Guid userId)
    {
        var projectId = Guid.NewGuid();
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@P, @T, @N, 1, @U);";
        command.Parameters.AddWithValue("@P", projectId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", $"secret-project-{projectId:N}");
        command.Parameters.AddWithValue("@U", userId);
        await command.ExecuteNonQueryAsync();
        return projectId;
    }

    private static async Task<(string? Text, bool IsSecret)?> StoredAsync(Guid tenantId, Guid? projectId, string name)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TextValue, IsSecret FROM assets.Assets WHERE TenantId = @T AND Name = @N AND ((ProjectId IS NULL AND @P IS NULL) OR ProjectId = @P);";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", name);
        command.Parameters.AddWithValue("@P", (object?)projectId ?? DBNull.Value);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return null;
        }

        return (reader.IsDBNull(0) ? null : reader.GetString(0), reader.GetBoolean(1));
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, string name, Guid? projectId, string type, string? text = null, bool? isSecret = null, bool? createOnly = null, long? integer = null) =>
        client.PutAsJsonAsync("/api/v1/assets", new { name, projectId, assetTypeName = type, textValue = text, integerValue = integer, isSecret, createOnly });

    private static async Task<(string Body, JsonElement Item)> ListItemAsync(HttpClient client, string name, Guid? projectId)
    {
        var url = projectId.HasValue ? $"/api/v1/assets?projectId={projectId}" : "/api/v1/assets";
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        using var document = JsonDocument.Parse(body);
        var item = document.RootElement.GetProperty("items").EnumerateArray().First(e => e.GetProperty("name").GetString() == name).Clone();
        return (body, item);
    }

    /// <summary>Create a secret, then read it on every list path: flagged and withheld, value nowhere in the body.</summary>
    [Fact]
    public async Task SecretAsset_IsWithheld_OnEveryReadPath_AndContractFieldsArePresent()
    {
        var (tenantId, userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);
        var projectId = await SeedProjectAsync(tenantId, userId);
        using var client = await ClientAsync(userId, tenantId);

        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(client, "Token", projectId, "Text", SecretValue, isSecret: true, createOnly: true)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(client, "TenantToken", null, "Text", SecretValue + "-t", isSecret: true, createOnly: true)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(client, "Greeting", projectId, "Text", "hello", createOnly: true)).StatusCode);

        foreach (var scope in new Guid?[] { null, projectId })
        {
            var (body, token) = await ListItemAsync(client, "Token", scope);
            Assert.True(token.GetProperty("isSecret").GetBoolean());
            Assert.True(token.GetProperty("valueWithheld").GetBoolean());
            Assert.Equal(JsonValueKind.Null, token.GetProperty("valuePreview").ValueKind);
            Assert.Equal("Text", token.GetProperty("assetTypeName").GetString());
            Assert.DoesNotContain(SecretValue, body);

            var (_, greeting) = await ListItemAsync(client, "Greeting", scope);
            Assert.False(greeting.GetProperty("isSecret").GetBoolean());
            Assert.False(greeting.GetProperty("valueWithheld").GetBoolean());
            Assert.Equal("hello", greeting.GetProperty("valuePreview").GetString());
        }

        var (_, tenantToken) = await ListItemAsync(client, "TenantToken", null);
        Assert.True(tenantToken.GetProperty("valueWithheld").GetBoolean());
        Assert.Equal((SecretValue, true), await StoredAsync(tenantId, projectId, "Token"));
    }

    /// <summary>A Viewer reads the list (value withheld) but cannot write.</summary>
    [Fact]
    public async Task Viewer_SeesWithheld_AndCannotWrite()
    {
        var (tenantId, adminId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);
        var viewerId = FixedTestData.Users.SettingsViewer;
        using var admin = await ClientAsync(adminId, tenantId);
        using var viewer = await ClientAsync(viewerId, tenantId);
        await PutAsync(admin, "Token", null, "Text", SecretValue, isSecret: true, createOnly: true);

        var (body, item) = await ListItemAsync(viewer, "Token", null);
        Assert.True(item.GetProperty("valueWithheld").GetBoolean());
        Assert.DoesNotContain(SecretValue, body);

        Assert.Equal(HttpStatusCode.Forbidden, (await PutAsync(viewer, "Token", null, "Text", "x", isSecret: false)).StatusCode);
        Assert.Equal((SecretValue, true), await StoredAsync(tenantId, null, "Token"));
    }

    /// <summary>isSecret on any type but Text is a 400 in the existing validation shape, and nothing is stored.</summary>
    [Theory]
    [InlineData("Integer")]
    [InlineData("Bool")]
    [InlineData("Json")]
    [InlineData("Credential")]
    public async Task IsSecret_OnANonTextType_Is400(string type)
    {
        var (tenantId, userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);
        using var client = await ClientAsync(userId, tenantId);

        var response = await client.PutAsJsonAsync("/api/v1/assets", new
        {
            name = "Bad", projectId = (Guid?)null, assetTypeName = type, integerValue = 1L, boolValue = true, jsonValue = "{}",
            credentialTargetType = "HttpApi", credentialScopeName = "scope", isSecret = true,
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(400, problem.RootElement.GetProperty("status").GetInt32());
        Assert.Contains("Text", problem.RootElement.GetProperty("title").GetString());
        Assert.Null(await StoredAsync(tenantId, null, "Bad"));
    }

    /// <summary>A secret needs a value to be created; an edit may replace it or omit it to keep the stored one.</summary>
    [Fact]
    public async Task Edit_ReplacesOrKeepsTheValue_AndCreateNeedsOne()
    {
        var (tenantId, userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);
        using var client = await ClientAsync(userId, tenantId);

        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(client, "Token", null, "Text", null, isSecret: true, createOnly: true)).StatusCode);
        Assert.Null(await StoredAsync(tenantId, null, "Token"));

        await PutAsync(client, "Token", null, "Text", SecretValue, isSecret: true, createOnly: true);
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(client, "Token", null, "Text", null, isSecret: true)).StatusCode);
        Assert.Equal((SecretValue, true), await StoredAsync(tenantId, null, "Token"));

        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(client, "Token", null, "Text", "rotated-value", isSecret: true)).StatusCode);
        Assert.Equal(("rotated-value", true), await StoredAsync(tenantId, null, "Token"));
    }

    /// <summary>A secret value under 8 characters is a 400 with the fixed message on create, replace and turn-on, and nothing changes.</summary>
    [Fact]
    public async Task ShortSecretValue_Is400_WithTheFixedMessage()
    {
        var (tenantId, userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);
        using var client = await ClientAsync(userId, tenantId);

        var create = await PutAsync(client, "Token", null, "Text", "1234567", isSecret: true, createOnly: true);
        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
        Assert.Contains("A secret value must be at least 8 characters.", await create.Content.ReadAsStringAsync());
        Assert.Null(await StoredAsync(tenantId, null, "Token"));

        await PutAsync(client, "Token", null, "Text", SecretValue, isSecret: true, createOnly: true);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(client, "Token", null, "Text", "short", isSecret: true)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(client, "Token", null, "Text", "short", isSecret: null)).StatusCode);
        Assert.Equal((SecretValue, true), await StoredAsync(tenantId, null, "Token"));

        await PutAsync(client, "Plain", null, "Text", "tiny", isSecret: false, createOnly: true);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(client, "Plain", null, "Text", null, isSecret: true)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutAsync(client, "Plain", null, "Text", "tiny2", isSecret: true)).StatusCode);
        Assert.Equal(("tiny", false), await StoredAsync(tenantId, null, "Plain"));
    }

    /// <summary>A request with no isSecret keeps the stored flag; only an explicit false turns it off.</summary>
    [Fact]
    public async Task MissingIsSecret_KeepsTheStoredFlag()
    {
        var (tenantId, userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);
        using var client = await ClientAsync(userId, tenantId);
        await PutAsync(client, "Token", null, "Text", SecretValue, isSecret: true, createOnly: true);

        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(client, "Token", null, "Text", "replaced-value-1")).StatusCode);
        Assert.Equal(("replaced-value-1", true), await StoredAsync(tenantId, null, "Token"));
        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(client, "Token", null, "Text", null)).StatusCode);
        Assert.Equal(("replaced-value-1", true), await StoredAsync(tenantId, null, "Token"));

        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(client, "Fresh", null, "Text", "some value", createOnly: true)).StatusCode);
        Assert.Equal(("some value", false), await StoredAsync(tenantId, null, "Fresh"));

        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(client, "Token", null, "Text", "now public", isSecret: false)).StatusCode);
        Assert.Equal(("now public", false), await StoredAsync(tenantId, null, "Token"));
    }

    /// <summary>Turning the flag off without a value is a 400 and keeps the secret; with a value it becomes a normal asset; turning on keeps the value.</summary>
    [Fact]
    public async Task FlagOff_NeedsANewValue_AndFlagOn_KeepsTheValue()
    {
        var (tenantId, userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);
        using var client = await ClientAsync(userId, tenantId);
        await PutAsync(client, "Token", null, "Text", SecretValue, isSecret: true, createOnly: true);

        // Only an explicit false is refused; a missing flag keeps the secret (see MissingIsSecret_KeepsTheStoredFlag).
        var refused = await PutAsync(client, "Token", null, "Text", null, isSecret: false);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal((SecretValue, true), await StoredAsync(tenantId, null, "Token"));

        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(client, "Token", null, "Text", "now-plain", isSecret: false)).StatusCode);
        Assert.Equal(("now-plain", false), await StoredAsync(tenantId, null, "Token"));
        var (_, plain) = await ListItemAsync(client, "Token", null);
        Assert.Equal("now-plain", plain.GetProperty("valuePreview").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await PutAsync(client, "Token", null, "Text", null, isSecret: true)).StatusCode);
        Assert.Equal(("now-plain", true), await StoredAsync(tenantId, null, "Token"));
        var (_, hidden) = await ListItemAsync(client, "Token", null);
        Assert.True(hidden.GetProperty("valueWithheld").GetBoolean());
    }

    /// <summary>Another tenant never sees the asset, and a foreign project id gets the same 404 as a missing one.</summary>
    [Fact]
    public async Task ForeignTenant_SeesNothing_AndForeignProjectIs404LikeMissing()
    {
        var (tenantId, userId) = (FixedTestData.TestSettings, FixedTestData.Users.SettingsAdmin);
        var (otherTenantId, otherUserId) = await TestSupport.CreateOtherTenantAsync();
        var projectId = await SeedProjectAsync(tenantId, userId);
        using var client = await ClientAsync(userId, tenantId);
        using var other = await ClientAsync(otherUserId, otherTenantId);
        await PutAsync(client, "Token", projectId, "Text", SecretValue, isSecret: true, createOnly: true);

        var listing = await other.GetAsync("/api/v1/assets");
        var body = await listing.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Token", body);
        Assert.DoesNotContain(SecretValue, body);

        var foreign = await PutAsync(other, "Token", projectId, "Text", "x", isSecret: true);
        var missing = await PutAsync(other, "Token", Guid.NewGuid(), "Text", "x", isSecret: true);
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal((SecretValue, true), await StoredAsync(tenantId, projectId, "Token"));
    }
}
