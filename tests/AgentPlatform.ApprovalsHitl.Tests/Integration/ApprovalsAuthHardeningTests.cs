// File: ApprovalsAuthHardeningTests.cs
// Security hardening of the Approvals API's authentication (N3, N4, N5), against the real registration code:
//   N3: a malformed three-segment bearer token is a 401, never a 500, because choosing the scheme must not throw.
//   N4: the startup separation check refuses equal issuers as well as equal keys and audiences.
//   N5: the API has a fallback policy that requires an authenticated user, so an endpoint added later without
//       an explicit policy is not anonymous by accident.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using AgentPlatform.ApprovalsHitl.Api.Auth;

using Xunit;

/// <summary>Tests of the Approvals API authentication hardening.</summary>
public sealed class ApprovalsAuthHardeningTests
{
    private const string KeyA = "dGVzdC11c2VyLWtleS1ub3QtYS1zZWNyZXQtMDAwMDAwMQ==";
    private const string KeyB = "dGVzdC1zZXJ2aWNlLWtleS1ub3QtYS1zZWNyZXQtMDAwMDAw";

    private static IConfiguration Config(string userIssuer, string serviceIssuer, string userAudience = "aud-user", string serviceAudience = "aud-service", string userKey = KeyA, string serviceKey = KeyB) =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = userIssuer,
            ["Jwt:Audience"] = userAudience,
            ["Jwt:SigningKeyBase64"] = userKey,
            ["ServiceAuth:Issuer"] = serviceIssuer,
            ["ServiceAuth:Audience"] = serviceAudience,
            ["ServiceAuth:SigningKeyBase64"] = serviceKey,
        }).Build();

    private static async Task<WebApplication> StartHostAsync(IConfiguration configuration)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer();
        builder.Services.AddApprovalsAuthentication(configuration);
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/protected", () => "ok").RequireAuthorization(ApprovalsAuthPolicies.Caller);
        // Deliberately NO authorization metadata: only the fallback policy stands between this and anonymous access.
        app.MapGet("/unannotated", () => "open");
        app.MapGet("/explicitly-open", () => "open").AllowAnonymous();
        await app.StartAsync();
        return app;
    }

    // ------------------------------------------------------------------ N3

    /// <summary>A token that LOOKS like a JWT (three base64url segments) but is not one is refused with 401, not a 500.</summary>
    [Fact]
    public async Task MalformedThreeSegmentToken_Is401_Not500()
    {
        const string malformed = "eyJhbGciOiJIUzI1NiJ9.bm90LWpzb24.c2ln"; // payload decodes to "not-json"
        var handler = new JwtSecurityTokenHandler();
        Assert.True(handler.CanReadToken(malformed), "The fixture must pass CanReadToken, or it does not reach the scheme selector's ReadJwtToken.");
        Assert.ThrowsAny<Exception>(() => handler.ReadJwtToken(malformed));

        await using var app = await StartHostAsync(Config("iss-user", "iss-service"));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", malformed);

        using var response = await client.GetAsync("/protected");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>Other junk in the Authorization header is a 401 too.</summary>
    [Theory]
    [InlineData("not-a-token")]
    [InlineData("a.b")]
    [InlineData("a.b.c")]
    [InlineData("....")]
    public async Task OtherJunkTokens_Are401(string junk)
    {
        await using var app = await StartHostAsync(Config("iss-user", "iss-service"));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer " + junk);

        using var response = await client.GetAsync("/protected");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ------------------------------------------------------------------ N4

    /// <summary>Equal issuers are refused at startup, even with different keys and audiences.</summary>
    [Fact]
    public void EqualIssuers_AreRefusedAtStartup()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddApprovalsAuthentication(Config("same-issuer", "same-issuer")));

        Assert.Contains("issuers", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>Equal keys and equal audiences are still refused; distinct issuers, keys and audiences start.</summary>
    [Fact]
    public void SeparationChecks_StillRefuseEqualKeysAndAudiences_AndAcceptASeparatedConfiguration()
    {
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddApprovalsAuthentication(Config("a", "b", serviceKey: KeyA)));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddApprovalsAuthentication(Config("a", "b", serviceAudience: "aud-user")));

        var services = new ServiceCollection();
        Assert.Same(services, services.AddApprovalsAuthentication(Config("a", "b")));
    }

    // ------------------------------------------------------------------ N5

    /// <summary>The registered fallback policy demands an authenticated user.</summary>
    [Fact]
    public async Task FallbackPolicy_RequiresAnAuthenticatedUser()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddApprovalsAuthentication(Config("a", "b"));
        await using var provider = services.BuildServiceProvider();

        var fallback = await provider.GetRequiredService<IAuthorizationPolicyProvider>().GetFallbackPolicyAsync();

        Assert.NotNull(fallback);
        Assert.Contains(fallback!.Requirements, r => r is DenyAnonymousAuthorizationRequirement);
    }

    /// <summary>An endpoint with no authorization metadata is 401 without a token; an explicit AllowAnonymous endpoint stays open.</summary>
    [Fact]
    public async Task UnannotatedEndpoint_IsNotAnonymous_ButAnExplicitlyOpenOneIs()
    {
        await using var app = await StartHostAsync(Config("a", "b"));
        using var client = app.GetTestClient();

        using var unannotated = await client.GetAsync("/unannotated");
        using var open = await client.GetAsync("/explicitly-open");

        Assert.Equal(HttpStatusCode.Unauthorized, unannotated.StatusCode);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
    }
}
