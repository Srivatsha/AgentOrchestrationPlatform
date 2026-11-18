// File: SecretHealthHttpTests.cs
// HTTP tests (real Platform API host, real JWT validation, real database personas, a loopback Vault behind the secrets seam) of the Admin-only
// secret-health route GET /api/v1/admin/secret-health (build-vault-secrets, VS-08 / VS-15). Proven here: no token is 401; every persona except Admin
// (and a persona-less member) is 403; a service principal (a valid Runner service token) is refused on this person route; Admin gets 200 with
// { items: [ { name, state, reason } ] } where the fixed enum strings are the only values; and the body holds no secret value, key id, version label
// or vault path. The loopback vault serves one-key rings, so the route also shows the RotationNeeded / SingleKeyOnly status end to end.

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AgentPlatform.Tests.Shared;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>The Admin-only secret-health route over HTTP; see this file's header.</summary>
public sealed class SecretHealthHttpTests : IClassFixture<AuthAndHealthIntegrationTests.GatewayFactory>, IAsyncLifetime
{
    private const string Route = "/api/v1/admin/secret-health";
    private static readonly string[] Admins = { "Admin" };
    private static readonly string[] NotAdmins = { "Project Owner", "Author", "Approver", "Viewer", PersonaTenant.None };
    private static readonly string[] States = { "Ok", "RotationNeeded", "RefusedRefresh" };
    private static readonly string[] Reasons = { "None", "KeyTooOld", "SingleKeyOnly", "InvalidRing", "GenerationRegressed", "UnannouncedActivation", "DroppedKeyInUse", "KeyMaterialChanged", "UnlistedActivation", "ActiveKeyRetired", "RetiredKeyReturned", "GenerationOutOfRange" };

    private readonly WebApplicationFactory<Program> _factory;
    private PersonaTenant _tenant = null!;

    static SecretHealthHttpTests()
    {
        // A Vault behind the seam (process-wide, set once, like the other host tests that need one): the host then holds secrets whose health can be listed.
        LoopbackVault.Use();
    }

    /// <summary>Creates the class over the real host.</summary>
    /// <param name="factory">The real Platform API host.</param>
    public SecretHealthHttpTests(AuthAndHealthIntegrationTests.GatewayFactory factory) => _factory = factory;

    /// <summary>Seeds a tenant with one user per persona.</summary>
    public async Task InitializeAsync() => _tenant = await PersonaTenant.CreateAsync();

    /// <summary>Nothing to clean up (a throwaway tenant).</summary>
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>The route: method, path, admitted personas, refused personas (feeds the route-enumeration guard).</summary>
    public static IEnumerable<object[]> Routes()
    {
        yield return new object[] { "GET", Route, Admins, NotAdmins };
    }

    /// <summary>No bearer token is 401.</summary>
    [Fact]
    public async Task NoToken_Is401()
    {
        using var client = await _tenant.ClientAsync(_factory, null);
        using var response = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Every non-Admin persona, and a persona-less member, is 403 and sees nothing.</summary>
    [Fact]
    public async Task NonAdminPersonas_Are403()
    {
        foreach (var persona in NotAdmins)
        {
            using var client = await _tenant.ClientAsync(_factory, persona);
            using var response = await client.GetAsync(Route);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.DoesNotContain("items", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        }
    }

    /// <summary>Admin gets 200 and the documented shape; states and reasons are the fixed enum strings; nothing secret is in the body.</summary>
    [Fact]
    public async Task Admin_Gets200_WithNamesAndFixedStringsOnly()
    {
        using var client = await _tenant.ClientAsync(_factory, "Admin");
        using var response = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        var items = JsonDocument.Parse(text).RootElement.GetProperty("items");
        Assert.True(items.GetArrayLength() > 0);
        foreach (var item in items.EnumerateArray())
        {
            Assert.Equal(new[] { "name", "reason", "state" }, item.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
            Assert.Contains(item.GetProperty("state").GetString(), States);
            Assert.Contains(item.GetProperty("reason").GetString(), Reasons);
        }

        // The loopback Vault serves one-key rings: primary and secondary are both expected, so the route says rotation is needed.
        var llm = items.EnumerateArray().Single(i => i.GetProperty("name").GetString() == "llm/provider-kek-ring");
        Assert.Equal("RotationNeeded", llm.GetProperty("state").GetString());
        Assert.Equal("SingleKeyOnly", llm.GetProperty("reason").GetString());

        Assert.DoesNotContain(LoopbackVault.PlaceholderUserTokenKey, text, StringComparison.Ordinal);
        Assert.DoesNotContain("loopback-llm", text, StringComparison.Ordinal);      // a key id
        Assert.DoesNotContain("secret/data", text, StringComparison.Ordinal);       // a vault path
        Assert.DoesNotContain("agentplatform/", text, StringComparison.Ordinal);    // the path prefix
        Assert.DoesNotContain("version", text, StringComparison.OrdinalIgnoreCase); // a version label field
    }

    /// <summary>A service principal (a validly signed Runner service token) is refused on this person route.</summary>
    [Fact]
    public async Task ServicePrincipal_IsRefused()
    {
        using var factory = new PrincipalKindHttpTests.PlatformFactory();
        var claims = new[]
        {
            new System.Security.Claims.Claim("sub", "agent-runner"), new System.Security.Claims.Claim("client_id", "agent-runner"),
            new System.Security.Claims.Claim("tenant_id", _tenant.TenantId.ToString()), new System.Security.Claims.Claim("token_use", "service"),
        };
        var now = DateTime.UtcNow;
        var token = new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            "agentplatform-agent-runner", "agentplatform-platform-api-internal", claims, now, now.AddMinutes(2),
            new SigningCredentials(new RsaSecurityKey(PrincipalKindHttpTests.PlatformFactory.RunnerKey), SecurityAlgorithms.RsaSha256)));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.GetAsync(Route);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }
}
