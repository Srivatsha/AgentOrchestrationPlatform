// File: BrokerStartupGuardTests.cs
// The Credential Broker's start-up guards and its key source, over the real host (WebApplicationFactory<Program>):
//   * the host REFUSES to start with private or symmetric key material under ServiceAuth, with the Platform API's audience, with a blank issuer, with
//     no key and no secret store to get one from;
//   * with the Runner's PUBLIC key held only in the Broker's secret store (the vault seam: service-auth/runner-public-key under the Broker's own
//     prefix) and none in configuration, a valid service token is accepted (authenticated, authorized and answered 404 for an unknown lease), a token
//     signed by a different key is a 401, and a store without that secret leaves every token refused (401): fail closed, not open.

namespace AgentPlatform.CredentialBroker.Tests.Integration;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;

using AgentPlatform.CredentialBroker.Tests.TestSupport;

using Microsoft.AspNetCore.Mvc.Testing;

using Xunit;

/// <summary>Start-up guard and key-source tests of the Broker host.</summary>
public sealed class BrokerStartupGuardTests
{
    private static string StartFailure(Action<Microsoft.AspNetCore.Hosting.IWebHostBuilder> configure)
    {
        using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(configure);
        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());
        return ex.ToString();
    }

    /// <summary>A setting named like private or symmetric key material under ServiceAuth stops the host.</summary>
    [Theory]
    [InlineData("PrivateKeyPem")]
    [InlineData("SigningKeyBase64")]
    [InlineData("ClientSecret")]
    public void PrivateOrSymmetricMaterial_StopsTheHost(string setting)
    {
        var failure = StartFailure(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting($"ServiceAuth:{setting}", "something");
        });

        Assert.Contains("private or symmetric key material", failure, StringComparison.Ordinal);
    }

    /// <summary>A PEM holding a private key, in the public key setting, stops the host.</summary>
    [Fact]
    public void APrivateKeyPem_InThePublicKeySetting_StopsTheHost()
    {
        using var rsa = RSA.Create(2048);
        var failure = StartFailure(builder =>
        {
            builder.UseSetting("ConnectionStrings:CredentialBrokerDatabase", TestDatabase.ConnectionString());
            builder.UseSetting("ServiceAuth:PublicKeyPem", rsa.ExportPkcs8PrivateKeyPem());
        });

        Assert.Contains("private key material", failure, StringComparison.Ordinal);
    }

    /// <summary>The Platform API's audience (or a blank one) is refused: a token for one service must never be valid at the other.</summary>
    [Theory]
    [InlineData("agentplatform-platform-api-internal", "own audience")]
    [InlineData(" ", "Audience must both be configured")]
    public void TheWrongOrBlankAudience_StopsTheHost(string audience, string expected)
    {
        var failure = StartFailure(builder =>
        {
            ServiceTokens.Configure(builder);
            builder.UseSetting("ServiceAuth:Audience", audience);
        });

        Assert.Contains(expected, failure, StringComparison.Ordinal);
    }

    /// <summary>No configured key and no secret store to read one from: the host does not start (it never runs unauthenticated or with an empty trust set by accident).</summary>
    [Fact]
    public void NoKeyAndNoStore_StopsTheHost()
    {
        var failure = StartFailure(builder => builder.UseSetting("ConnectionStrings:CredentialBrokerDatabase", TestDatabase.ConnectionString()));

        Assert.Contains("not configured", failure, StringComparison.Ordinal);
    }

    private static WebApplicationFactory<Program> HostWithKeyInTheVault(string? publicPemInVault)
    {
        return new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:CredentialBrokerDatabase", TestDatabase.ConnectionString());
            builder.UseSetting("Secrets:Provider", "Development");
            builder.UseSetting("CredentialBrokerPolicy:ReaperInterval", "00:00:00");
            if (publicPemInVault is not null)
            {
                builder.UseSetting("Secrets:Development:service-auth/runner-public-key", publicPemInVault);
            }
        });
    }

    private static async Task<HttpStatusCode> RevokeUnknownLeaseAsync(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/credentials/revoke") { Content = JsonContent.Create(new { leaseId = Guid.NewGuid() }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (await client.SendAsync(request)).StatusCode;
    }

    /// <summary>The public key is read from the secret store: a token from the key's owner is accepted, a token from any other key is a 401.</summary>
    [Fact]
    public async Task ThePublicKey_CanComeFromTheVaultSeam_Alone()
    {
        using var factory = HostWithKeyInTheVault(ServiceTokens.PublicPem);
        using var client = factory.CreateClient();

        // Authenticated and authorized (agent-runner holds svc.credentials.revoke), so the unknown lease is a 404, not a 401 or 403.
        Assert.Equal(HttpStatusCode.NotFound, await RevokeUnknownLeaseAsync(client, ServiceTokens.Mint(new TokenSpec(Guid.NewGuid()))));
        Assert.Equal(HttpStatusCode.Unauthorized, await RevokeUnknownLeaseAsync(client, ServiceTokens.Mint(new TokenSpec(Guid.NewGuid()) { ForeignKey = true })));
    }

    /// <summary>A secret store that does not hold the key leaves the trust set empty: every token is a 401 (fail closed).</summary>
    [Fact]
    public async Task AStoreWithoutTheKey_TrustsNoToken()
    {
        using var factory = HostWithKeyInTheVault(null);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, await RevokeUnknownLeaseAsync(client, ServiceTokens.Mint(new TokenSpec(Guid.NewGuid()))));
    }

    /// <summary>A private key placed in the vault slot is refused (it can not be loaded as a public set) and trusts nothing.</summary>
    [Fact]
    public async Task APrivateKey_InTheVaultSlot_IsRefused_AndTrustsNothing()
    {
        using var rsa = RSA.Create(2048);
        using var factory = HostWithKeyInTheVault(rsa.ExportPkcs8PrivateKeyPem());
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, await RevokeUnknownLeaseAsync(client, ServiceTokens.Mint(new TokenSpec(Guid.NewGuid()))));
    }
}
