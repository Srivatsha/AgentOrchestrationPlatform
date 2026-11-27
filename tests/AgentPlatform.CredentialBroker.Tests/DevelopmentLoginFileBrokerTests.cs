// File: DevelopmentLoginFileBrokerTests.cs
// build-browser-connection-wizard A5, the Broker side: the Broker's StoreBackedSecretBackend over the REAL DevelopmentSecretStore reads a login that the Platform API's write-only
// DevelopmentCredentialFileStore wrote AFTER the Broker's store was built (no restart), under the name both sides derive from the one shared function in Secrets.Domain.

namespace AgentPlatform.CredentialBroker.Tests;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;
using AgentPlatform.Secrets.Adapters.Development;
using AgentPlatform.Secrets.Domain;

using Microsoft.Extensions.Configuration;

using Xunit;

/// <summary>The Broker serves a login a user added in the Console without being restarted.</summary>
public sealed class DevelopmentLoginFileBrokerTests : IDisposable
{
    private static readonly TenantId Tenant = new(Guid.Parse("bbbbbbbb-2222-4222-8222-bbbbbbbbbbbb"));
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "broker-login-" + Guid.NewGuid().ToString("N"));

    /// <summary>Creates the temporary folder.</summary>
    public DevelopmentLoginFileBrokerTests()
    {
        Directory.CreateDirectory(_folder);
    }

    /// <summary>Deletes the temporary folder.</summary>
    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>The Broker's static name is exactly the shared function's name (one rule on both sides).</summary>
    [Fact]
    public void BrokerStaticName_IsTheSharedFunctionsName()
    {
        Assert.Equal(
            CredentialSecretNaming.StaticName(Tenant.Value, "Browser", "Portal-Login").Value,
            StoreBackedSecretBackend.StaticSecretName(Tenant, "Browser", "Portal-Login").Value);
        Assert.Throws<ArgumentException>(() => StoreBackedSecretBackend.StaticSecretName(Tenant, "Browser", "a_b"));
    }

    /// <summary>A login written after the Broker's store exists is issued on the next request; a replacement is issued too; the Broker fails closed before the write.</summary>
    [Fact]
    public async Task Broker_IssuesALoginWrittenAfterItStarted_WithoutRestart()
    {
        var file = Path.Combine(_folder, "dev-logins.json");
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [DevelopmentCredentialFileStore.CredentialsFileKey] = file }).Build();
        var backend = new StoreBackedSecretBackend(new DevelopmentSecretStore(config, isDevelopment: true, TimeProvider.System), TimeProvider.System);
        var scope = new CredentialScope("Browser", "portal-login");
        await Assert.ThrowsAsync<AgentPlatform.CredentialBroker.Domain.Exceptions.LoginNotInVaultException>(() => backend.IssueAsync(Tenant, scope, TimeSpan.FromMinutes(5)));

        var writer = new DevelopmentCredentialFileStore(file, isDevelopment: true);
        await writer.StoreAsync(Tenant.Value, "Browser", "portal-login",
            new SecretFields(new Dictionary<string, string> { ["username"] = "alice", ["password"] = "one" }), CancellationToken.None);
        var first = await backend.IssueAsync(Tenant, scope, TimeSpan.FromMinutes(5));
        await writer.StoreAsync(Tenant.Value, "Browser", "portal-login",
            new SecretFields(new Dictionary<string, string> { ["username"] = "alice", ["password"] = "two" }), CancellationToken.None);
        var second = await backend.IssueAsync(Tenant, scope, TimeSpan.FromMinutes(5));

        Assert.Equal("alice", first.Secret!.Reveal()["username"]);
        Assert.Equal("one", first.Secret!.Reveal()["password"]);
        Assert.Equal("two", second.Secret!.Reveal()["password"]);
        await Assert.ThrowsAsync<AgentPlatform.CredentialBroker.Domain.Exceptions.LoginNotInVaultException>(() => backend.IssueAsync(new TenantId(Guid.NewGuid()), scope, TimeSpan.FromMinutes(5)));
    }
}
