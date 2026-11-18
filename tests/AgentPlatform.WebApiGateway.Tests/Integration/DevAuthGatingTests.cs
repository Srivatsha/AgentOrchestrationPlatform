// File: DevAuthGatingTests.cs
// Proves the dev-auth routes (/api/v1/dev-auth/token, /users, /switch-tenant) exist ONLY in Development
// (build-platform-api-consolidation). They are the only anonymous person-facing routes besides the webhook, so outside
// Development they must answer 404 as if they were never mapped, for an anonymous caller AND a caller holding a valid token,
// in both Production and Staging hosts. A Development host proves the same routes are really served there (so the 404s are the
// gate, not a missing route).

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AgentPlatform.WebApiGateway.Api.Contracts;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Integration;

/// <summary>Dev-auth routes answer 404 outside Development; see this file's header.</summary>
public sealed class DevAuthGatingTests : IClassFixture<TenantSwitcherTests.DevFactory>, IClassFixture<TenantSwitcherTests.ProductionFactory>, IClassFixture<DevAuthGatingTests.StagingFactory>
{
    private const string Key = "PNPKtIDIVW23TIK+jLljecZBt5OAZ5I6OrY/OYwk9Ro=";

    private readonly TenantSwitcherTests.DevFactory _dev;
    private readonly TenantSwitcherTests.ProductionFactory _production;
    private readonly StagingFactory _staging;

    /// <summary>The real host in the Staging environment (no Development settings, no opt-in).</summary>
    public sealed class StagingFactory : WebApplicationFactory<Program>
    {
        /// <inheritdoc />
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            AgentPlatform.Tests.Shared.LoopbackVault.Use(("auth/user-token-signing-key", Key)); // a Staging host takes its signing key from the vault
            builder.UseEnvironment("Staging");
            TenantSwitcherTests.DevFactory.Configure(builder, "AgentPlatformGatewayDevAuthGatingStagingTests");
        }
    }

    /// <summary>Creates the class over the three hosts.</summary>
    /// <param name="dev">Development host.</param>
    /// <param name="production">Production host.</param>
    /// <param name="staging">Staging host.</param>
    public DevAuthGatingTests(TenantSwitcherTests.DevFactory dev, TenantSwitcherTests.ProductionFactory production, StagingFactory staging)
    {
        _dev = dev;
        _production = production;
        _staging = staging;
    }

    private static async Task<HttpStatusCode[]> CallAllAsync(WebApplicationFactory<Program> factory, bool withToken)
    {
        var client = factory.CreateClient();
        if (withToken)
        {
            var issuer = new AgentPlatform.WebApiGateway.Api.Auth.DevTokenIssuer(Microsoft.Extensions.Options.Options.Create(
                new AgentPlatform.WebApiGateway.Api.Auth.JwtOptions { SigningKeyBase64 = Key }));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", issuer.IssueToken(Guid.NewGuid(), Guid.NewGuid()).Token);
        }

        var token = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(Guid.NewGuid(), Guid.NewGuid()));
        var users = await client.GetAsync("/api/v1/dev-auth/users");
        var sw = await client.PostAsJsonAsync("/api/v1/dev-auth/switch-tenant", new DevSwitchTenantHttpRequest(Guid.NewGuid()));
        return new[] { token.StatusCode, users.StatusCode, sw.StatusCode };
    }

    /// <summary>Production: all three dev-auth routes answer 404, anonymous or with a valid token.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Production_DevAuthRoutes_Answer404(bool withToken) =>
        Assert.All(await CallAllAsync(_production, withToken), s => Assert.Equal(HttpStatusCode.NotFound, s));

    /// <summary>Staging: all three dev-auth routes answer 404, anonymous or with a valid token.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Staging_DevAuthRoutes_Answer404(bool withToken) =>
        Assert.All(await CallAllAsync(_staging, withToken), s => Assert.Equal(HttpStatusCode.NotFound, s));

    /// <summary>Development really serves them (the token and listing routes are not 404), so the 404s above are the gate.</summary>
    [Fact]
    public async Task Development_DevAuthRoutes_AreServed()
    {
        var client = _dev.CreateClient();
        var users = await client.GetAsync("/api/v1/dev-auth/users");
        var token = await client.PostAsJsonAsync("/api/v1/dev-auth/token", new DevTokenHttpRequest(Guid.NewGuid(), Guid.NewGuid()));

        Assert.Equal(HttpStatusCode.OK, users.StatusCode);
        Assert.NotEqual(HttpStatusCode.NotFound, token.StatusCode);
    }
}
