// File: StoreBackedVaultUnusableGrantTests.cs
// The Broker's StoreBackedSecretBackend over the REAL HashiCorp adapter and a fake Vault HTTP handler that answers a dynamic-lease request with a "data"
// member the platform cannot deliver (a nested value, an empty object, no data object). The adapter returns the grant with null fields and the lease id
// intact, and the backend must then revoke that lease at the vault and refuse the request: a lease Vault has already created is never orphaned.

namespace AgentPlatform.CredentialBroker.Tests;

using System.Net;
using System.Text;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;
using AgentPlatform.Secrets.Adapters.HashiCorpVault;
using AgentPlatform.Secrets.Domain;

using Xunit;

/// <summary>An undeliverable Vault lease response is revoked by the Broker backend, not orphaned.</summary>
public sealed class StoreBackedVaultUnusableGrantTests
{
    private static readonly TenantId Tenant = new(Guid.Parse("aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa"));
    private static readonly CredentialScope Scope = new("Salesforce", "Read-Only");

    /// <summary>A Vault fake that grants a lease with a chosen data member and records the revokes it receives.</summary>
    private sealed class FakeVaultHttp : HttpMessageHandler
    {
        private readonly string _dataMember;

        /// <summary>Creates the fake.</summary>
        /// <param name="dataMember">The text inserted after lease_duration: ",\"data\":..." or empty.</param>
        public FakeVaultHttp(string dataMember) => _dataMember = dataMember;

        /// <summary>Gets the lease ids revoked (the path after /v1/sys/leases/revoke/).</summary>
        public List<string> Revoked { get; } = new();

        /// <inheritdoc/>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.StartsWith("/v1/database/creds/", StringComparison.Ordinal) && request.Method == HttpMethod.Post)
            {
                var json = $"{{\"lease_id\":\"database/creds/{path["/v1/database/creds/".Length..]}/abc123\",\"lease_duration\":600{_dataMember}}}";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
            }

            if (path.StartsWith("/v1/sys/leases/revoke/", StringComparison.Ordinal) && request.Method == HttpMethod.Put)
            {
                Revoked.Add(path["/v1/sys/leases/revoke/".Length..]);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    /// <summary>
    /// A grant whose data is nested, empty or missing is revoked at the vault by its own lease id and the request fails with a provider error; nothing is
    /// returned to the caller.
    /// </summary>
    /// <param name="dataMember">The data member text after lease_duration.</param>
    [Theory]
    [InlineData(",\"data\":{\"username\":\"u\",\"nested\":{\"a\":\"b\"}}")]
    [InlineData(",\"data\":{}")]
    [InlineData("")]
    public async Task UndeliverableGrant_IsRevokedAtTheVault_NotOrphaned(string dataMember)
    {
        var vault = new FakeVaultHttp(dataMember);
        var store = new HashiCorpVaultSecretStore(
            new HttpClient(vault), new HashiCorpVaultOptions { Address = "http://127.0.0.1:8200", AuthMethod = "Token", Token = "dev-token" }, true, TimeProvider.System, TimeSpan.FromSeconds(5));
        var backend = new StoreBackedSecretBackend(store, TimeProvider.System, store);

        await Assert.ThrowsAsync<SecretProviderUnavailableException>(() => backend.IssueAsync(Tenant, Scope, TimeSpan.FromMinutes(5)));

        var revoked = Assert.Single(vault.Revoked);
        Assert.StartsWith("database/creds/" + StoreBackedSecretBackend.RoleName(Tenant, "Salesforce", "Read-Only") + "/", revoked, StringComparison.Ordinal);
    }
}
