// File: PlatformAuthHardeningTests.cs
// Hardening of the Platform API's ONE authentication setup (build-platform-api-consolidation), against the real
// registration code (AddPlatformAuthentication) on a tiny test host:
//   - a malformed three-segment bearer token is a 401, never a 500, because choosing the scheme must not throw;
//   - startup refuses equal issuers, audiences or keys between the user and service families;
//   - startup refuses ANY private or symmetric key material in the service configuration (the host must only be able to
//     validate service tokens, never mint them), a missing or invalid public key, and a key file holding a private key;
//   - an endpoint that declares nothing is refused (deny-by-default fallback policy), while an explicitly anonymous one is open.

namespace AgentPlatform.WebApiGateway.Tests.Integration;

using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Authentication;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.PlatformApi.Security.Principals;

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;

using Xunit;

/// <summary>Tests of the Platform API authentication hardening and startup guards.</summary>
public sealed class PlatformAuthHardeningTests
{
    private const string UserKey = "dGVzdC11c2VyLWtleS1ub3QtYS1zZWNyZXQtMDAwMDAwMQ==";
    private static readonly RSA ServiceRsa = RSA.Create(2048);
    private static readonly string ServicePublicPem = ServiceRsa.ExportSubjectPublicKeyInfoPem();

    private static Dictionary<string, string?> Settings(
        string userIssuer = "iss-user",
        string serviceIssuer = "iss-service",
        string userAudience = "aud-user",
        string serviceAudience = "aud-service",
        string userKey = UserKey,
        string? publicPem = null) => new()
        {
            ["Jwt:Issuer"] = userIssuer,
            ["Jwt:Audience"] = userAudience,
            ["Jwt:SigningKeyBase64"] = userKey,
            ["ServiceAuth:Issuer"] = serviceIssuer,
            ["ServiceAuth:Audience"] = serviceAudience,
            ["ServiceAuth:PublicKeyPem"] = publicPem ?? ServicePublicPem,
        };

    private static IConfiguration Config(Dictionary<string, string?> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings).Build();

    private static async Task<WebApplication> StartHostAsync(IConfiguration configuration)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        builder.WebHost.UseTestServer();
        builder.Services.AddPlatformAuthentication(configuration);
        builder.Services.AddCallerPrincipals();
        builder.Services.AddSingleton<IAuthorizationPolicyProvider, CallerPolicyProvider>();
        var app = builder.Build();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapGet("/protected", () => "ok").RequireCaller(PrincipalKind.User);
        // Deliberately NO authorization metadata: only the fallback policy stands between this and anonymous access.
        app.MapGet("/unannotated", () => "open");
        app.MapGet("/explicitly-open", () => "open").AllowAnonymous();
        await app.StartAsync();
        return app;
    }

    private static string UserToken() =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            "iss-user", "aud-user",
            new[] { new Claim("sub", Guid.NewGuid().ToString()), new Claim("tenant_id", Guid.NewGuid().ToString()) },
            expires: DateTime.UtcNow.AddMinutes(5),
            signingCredentials: new SigningCredentials(new SymmetricSecurityKey(Convert.FromBase64String(UserKey)), SecurityAlgorithms.HmacSha256)));

    // ------------------------------------------------------------------ malformed tokens

    /// <summary>A token that LOOKS like a JWT (three base64url segments) but is not one is refused with 401, not a 500.</summary>
    [Fact]
    public async Task MalformedThreeSegmentToken_Is401_Not500()
    {
        const string malformed = "eyJhbGciOiJIUzI1NiJ9.bm90LWpzb24.c2ln"; // payload decodes to "not-json"
        var handler = new JwtSecurityTokenHandler();
        Assert.True(handler.CanReadToken(malformed), "The fixture must pass CanReadToken, or it does not reach the scheme selector's ReadJwtToken.");
        Assert.ThrowsAny<Exception>(() => handler.ReadJwtToken(malformed));

        await using var app = await StartHostAsync(Config(Settings()));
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
        await using var app = await StartHostAsync(Config(Settings()));
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer " + junk);

        using var response = await client.GetAsync("/protected");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    // ------------------------------------------------------------------ separation checks

    /// <summary>Equal issuers are refused at startup, even with different keys and audiences.</summary>
    [Fact]
    public void EqualIssuers_AreRefusedAtStartup()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddPlatformAuthentication(Config(Settings(userIssuer: "same", serviceIssuer: "same"))));

        Assert.Contains("issuers", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>Equal audiences and a shared key are refused; a separated configuration starts.</summary>
    [Fact]
    public void SeparationChecks_RefuseEqualAudiencesAndSharedKey_AndAcceptASeparatedConfiguration()
    {
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPlatformAuthentication(Config(Settings(serviceAudience: "aud-user"))));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPlatformAuthentication(Config(Settings(userKey: ServicePublicPem))));

        var services = new ServiceCollection();
        Assert.Same(services, services.AddPlatformAuthentication(Config(Settings())));
    }

    // ------------------------------------------------------------------ the service key: public only

    /// <summary>Any private or symmetric key material in the service configuration refuses startup.</summary>
    [Theory]
    [InlineData("ServiceAuth:PrivateKeyPem")]
    [InlineData("ServiceAuth:PrivateKeyPath")]
    [InlineData("ServiceAuth:SigningKeyBase64")]
    [InlineData("ServiceAuth:ClientSecret")]
    public void PrivateOrSymmetricServiceKeyMaterial_RefusesStartup(string key)
    {
        var settings = Settings();
        settings[key] = "anything-non-empty";

        var ex = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPlatformAuthentication(Config(settings)));

        Assert.Contains("ServiceAuth", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>A private key placed in the PUBLIC key setting is refused, inline and through a key file.</summary>
    [Fact]
    public void APrivateKeyInThePublicKeySetting_OrKeyFile_RefusesStartup()
    {
        var privatePem = ServiceRsa.ExportPkcs8PrivateKeyPem();
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPlatformAuthentication(Config(Settings(publicPem: privatePem))));

        var file = Path.Combine(Path.GetTempPath(), $"svc-private-{Guid.NewGuid():N}.pem");
        File.WriteAllText(file, privatePem);
        try
        {
            var settings = Settings();
            settings["ServiceAuth:PublicKeyPem"] = string.Empty;
            settings["ServiceAuth:PublicKeyPath"] = file;
            Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPlatformAuthentication(Config(settings)));
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>A missing or unusable public key refuses startup; a public key file works.</summary>
    [Fact]
    public void MissingOrInvalidPublicKey_RefusesStartup_AndAPublicKeyFileWorks()
    {
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPlatformAuthentication(Config(Settings(publicPem: " "))));
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPlatformAuthentication(Config(Settings(publicPem: "-----BEGIN PUBLIC KEY-----\nnot-a-key\n-----END PUBLIC KEY-----"))));

        var file = Path.Combine(Path.GetTempPath(), $"svc-public-{Guid.NewGuid():N}.pem");
        File.WriteAllText(file, ServicePublicPem);
        try
        {
            var settings = Settings();
            settings["ServiceAuth:PublicKeyPem"] = string.Empty;
            settings["ServiceAuth:PublicKeyPath"] = file;
            var services = new ServiceCollection();
            Assert.Same(services, services.AddPlatformAuthentication(Config(settings)));
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>A short RSA key (under 2048 bits) is refused.</summary>
    [Fact]
    public void ShortRsaPublicKey_RefusesStartup()
    {
        using var small = RSA.Create(1024);
        Assert.Throws<InvalidOperationException>(() =>
            new ServiceCollection().AddPlatformAuthentication(Config(Settings(publicPem: small.ExportSubjectPublicKeyInfoPem()))));
    }

    /// <summary>A missing user signing key refuses startup.</summary>
    [Fact]
    public void MissingUserSigningKey_RefusesStartup() =>
        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddPlatformAuthentication(Config(Settings(userKey: string.Empty))));

    // ------------------------------------------------------------------ deny-by-default

    /// <summary>The registered fallback policy refuses everyone (an undeclared endpoint is not anonymous, and not open to users either).</summary>
    [Fact]
    public async Task FallbackPolicy_IsDenyByDefault()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPlatformAuthentication(Config(Settings()));
        await using var provider = services.BuildServiceProvider();

        var fallback = await provider.GetRequiredService<IAuthorizationPolicyProvider>().GetFallbackPolicyAsync();

        Assert.NotNull(fallback);
        Assert.Contains(fallback!.Requirements, r => r is Microsoft.AspNetCore.Authorization.Infrastructure.AssertionRequirement);
    }

    /// <summary>An endpoint with no declaration is 401 without a token and 403 even WITH a valid user token; an explicit AllowAnonymous endpoint stays open.</summary>
    [Fact]
    public async Task UnannotatedEndpoint_IsNotOpen_ButAnExplicitlyOpenOneIs()
    {
        await using var app = await StartHostAsync(Config(Settings()));
        using var client = app.GetTestClient();

        using var unannotated = await client.GetAsync("/unannotated");
        using var open = await client.GetAsync("/explicitly-open");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", UserToken());
        using var unannotatedWithToken = await client.GetAsync("/unannotated");

        Assert.Equal(HttpStatusCode.Unauthorized, unannotated.StatusCode);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, unannotatedWithToken.StatusCode);
    }

    /// <summary>The caller policy names round-trip, a service policy cannot be authenticated-only, and the retired "|fallback" suffix is no longer a valid policy.</summary>
    [Fact]
    public void CallerPolicyNames_RoundTrip_AndRejectInvalidServiceForms()
    {
        Assert.True(CallerPolicy.TryParse(CallerPolicy.User("runs.view"), out var kind, out var code));
        Assert.Equal((PrincipalKind.User, "runs.view"), (kind, code));

        Assert.True(CallerPolicy.TryParse(CallerPolicy.UserAuthenticated, out kind, out code));
        Assert.Equal((PrincipalKind.User, (string?)null), (kind, code));

        Assert.True(CallerPolicy.TryParse(CallerPolicy.Service("svc.approval-tasks.create"), out kind, out code));
        Assert.Equal((PrincipalKind.Service, "svc.approval-tasks.create"), (kind, code));

        Assert.False(CallerPolicy.TryParse("service:*authenticated", out _, out _));
        Assert.False(CallerPolicy.TryParse("service:runs.view", out _, out _));
        // The interim trigger-caller fallback is gone: a user policy with the old suffix parses as a permission named "runs.start|fallback", which no persona can hold.
        Assert.True(CallerPolicy.TryParse("user:runs.start|fallback", out _, out var legacyCode));
        Assert.Equal("runs.start|fallback", legacyCode);
        Assert.False(CallerPolicy.TryParse("something-else", out _, out _));
        Assert.Throws<ArgumentException>(() => CallerPolicy.Build(PrincipalKind.Service, null));
    }
}
