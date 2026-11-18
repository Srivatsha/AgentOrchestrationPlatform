// File: SecretsSeamHostTests.cs
// build-vault-secrets, tests of the REAL Platform API host: in Development with no Secrets:Provider the seam is inactive and the host serves
// as before; the host has NO route to the Credential Broker (its Assets service is composed with the refusing client, no HttpClient or base
// address); and outside Development the host refuses to start without a vault provider, with a message that names the setting and never a value.

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Infrastructure.ExternalServices;
using AgentPlatform.Secrets.Application;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>Host-level tests of the secrets seam on the Platform API.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class SecretsSeamHostTests
{
    /// <summary>Development with no provider: the seam is inactive, and the Broker client is the refusing one (no network path to the Broker).</summary>
    [Fact]
    public async Task Development_HostServes_WithNoProvider_AndNoBrokerRoute()
    {
        using var factory = new PlatformHostFactory(backgroundServices: false);
        using var client = factory.CreateClient();
        Assert.True((await client.GetAsync("/health")).IsSuccessStatusCode);

        Assert.Null(factory.Services.GetService<IPlatformSecretProvider>());
        using var scope = factory.Services.CreateScope();
        Assert.IsType<UnreachableCredentialBrokerClient>(scope.ServiceProvider.GetRequiredService<ICredentialBrokerClient>());
    }

    /// <summary>Outside Development with no provider (or with a secret in configuration) the host refuses to start; the message names the key, not the value.</summary>
    [Fact]
    public void Production_HostRefusesToStart_WithoutAVaultProvider()
    {
        // An environment variable, because Program reads configuration while building (factory configuration callbacks apply later).
        Environment.SetEnvironmentVariable("Artifacts__S3__SecretAccessKey", "value-that-must-not-be-printed");
        string text;
        try
        {
            using var factory = new PlatformHostFactory(backgroundServices: false);
            using var production = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Production"));
            text = Assert.ThrowsAny<Exception>(() => production.Services).ToString();
        }
        finally
        {
            Environment.SetEnvironmentVariable("Artifacts__S3__SecretAccessKey", null);
        }

        Assert.Contains("Refusing to start", text);
        Assert.Contains("Secrets:Provider", text);
        Assert.Contains("Artifacts:S3:SecretAccessKey", text);
        Assert.DoesNotContain("value-that-must-not-be-printed", text);
    }
}
