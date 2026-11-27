// File: BrokerAndConsumerTests.cs
// Tests of the REAL consumers that read through the seam: the Credential Broker's StoreBackedSecretBackend (static and dynamic lease paths)
// and its registration rule (in-memory only in Development), the Runner's ServiceTokenIssuer reading its private key from the provider with
// version-based rotation, the Runner key bootstrap stepping aside when the seam is active, and the Vault token file handler of the LLM
// per-tenant provider-key path.

using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Infrastructure.DependencyInjection;
using AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;
using AgentPlatform.Secrets.Adapters.HashiCorpVault;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace AgentPlatform.Secrets.Tests;

/// <summary>The Broker backend over the shared adapters.</summary>
public sealed class StoreBackedSecretBackendTests
{
    private static readonly CredentialScope Scope = new("Salesforce", "Read-Only");
    private static readonly TenantId Tenant = new(Guid.Parse("aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa"));

    /// <summary>The tenant-bound vault role of the test scope (build-connector-credentials): t + tenant (32 hex) + _ + target + _ + scope.</summary>
    private static readonly string Role = StoreBackedSecretBackend.RoleName(Tenant, "Salesforce", "Read-Only");

    /// <summary>A static store: issuing proves the secret exists and expires after the requested TTL; revoking is a no-op on the vault.</summary>
    [Fact]
    public async Task StaticStore_IssuesALeaseForTheRequestedTtl()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        store.Put("credentials/aaaaaaaa-1111-4111-8111-aaaaaaaaaaaa/salesforce/read-only", "never-in-the-lease");
        var backend = new StoreBackedSecretBackend(store, time);

        var lease = await backend.IssueAsync(Tenant, Scope, TimeSpan.FromMinutes(10));
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromMinutes(10), lease.ExpiresAt);
        Assert.Equal("static:1", lease.BackendLeaseId);
        Assert.DoesNotContain("never-in-the-lease", lease.BackendLeaseId);
        Assert.True(lease.IsActive(time.GetUtcNow()));
        await backend.RevokeAsync(lease);
    }

    /// <summary>A missing credential fails closed with the typed failure; no lease is fabricated.</summary>
    [Fact]
    public async Task StaticStore_FailsClosed_WhenTheCredentialIsMissing_OrTheVaultIsDown()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var backend = new StoreBackedSecretBackend(store, time);
        // R3-B5: the vault's own "not found" is the typed LoginNotInVaultException (the Broker turns it into the LoginNotInVault denial); its inner exception is the store's not-found.
        var missing = await Assert.ThrowsAsync<AgentPlatform.CredentialBroker.Domain.Exceptions.LoginNotInVaultException>(() => backend.IssueAsync(Tenant, Scope, TimeSpan.FromMinutes(1)));
        Assert.IsType<SecretNotFoundException>(missing.InnerException);
        store.Failure = new SecretProviderUnavailableException();
        await Assert.ThrowsAsync<SecretProviderUnavailableException>(() => backend.IssueAsync(Tenant, Scope, TimeSpan.FromMinutes(1)));
        await Assert.ThrowsAsync<ArgumentException>(() => backend.IssueAsync(Tenant, new CredentialScope("bad name", "x"), TimeSpan.FromMinutes(1)));
    }

    /// <summary>A lease-capable store (HashiCorp): the granted lifetime is clamped to the request, never extended; revoke goes to Vault.</summary>
    [Theory]
    [InlineData(3600, 900, 900)]
    [InlineData(60, 900, 60)]
    public async Task LeaseCapableStore_ClampsTheLifetime_AndRevokesInTheVault(int grantedSeconds, int requestedSeconds, int expectedSeconds)
    {
        var fake = new FakeHashiCorp { GrantedLeaseSeconds = grantedSeconds };
        var time = new ManualTime();
        var store = new HashiCorpVaultSecretStore(new HttpClient(fake), new HashiCorpVaultOptions { Address = "http://127.0.0.1:8200", AuthMethod = "Token", Token = "static-token" }, true, time, TimeSpan.FromSeconds(5));
        var backend = new StoreBackedSecretBackend(store, time);

        var lease = await backend.IssueAsync(Tenant, Scope, TimeSpan.FromSeconds(requestedSeconds));
        Assert.Equal(time.GetUtcNow() + TimeSpan.FromSeconds(expectedSeconds), lease.ExpiresAt);
        Assert.StartsWith($"database/creds/{Role}/", lease.BackendLeaseId);

        await backend.RevokeAsync(lease);
        Assert.Equal(new[] { lease.BackendLeaseId }, fake.RevokedLeases.ToArray());
    }

    /// <summary>VS-01: a lease whose backend id is foreign or malformed is refused and no revoke call reaches Vault; a genuine id uses the path form.</summary>
    [Theory]
    [InlineData("database/creds/other-role/abc123")]
    [InlineData("auth/token/accessor/abc123")]
    [InlineData("database/creds/ROLE/abc123/extra")]
    [InlineData("database/creds/ROLE/")]
    [InlineData("database/creds/ROLE/abc-123")]
    [InlineData("database/creds/ROLE/../../sys/seal")]
    [InlineData("other/creds/ROLE/abc123")]
    [InlineData("database/creds/ROLE/abc123?x=1")]
    [InlineData("database/creds/tbbbbbbbb222242228222bbbbbbbbbbbb_salesforce_read-only/abc123")]
    public async Task Revoke_RefusesAForeignOrMalformedLeaseId_WithNoVaultCall(string foreignId)
    {
        var fake = new FakeHashiCorp();
        var time = new ManualTime();
        var store = new HashiCorpVaultSecretStore(new HttpClient(fake), new HashiCorpVaultOptions { Address = "http://127.0.0.1:8200", AuthMethod = "Token", Token = "static-token" }, true, time, TimeSpan.FromSeconds(5));
        var backend = new StoreBackedSecretBackend(store, time);
        var forged = new AgentPlatform.CredentialBroker.Domain.Entities.CredentialLease(Guid.NewGuid(), Scope, foreignId.Replace("ROLE", Role), time.GetUtcNow(), time.GetUtcNow().AddMinutes(1));
        forged.AssociateTenant(Tenant);

        await Assert.ThrowsAsync<SecretAccessDeniedException>(() => backend.RevokeAsync(forged));
        Assert.Empty(fake.Requests);
        Assert.Empty(fake.RevokedLeases);

        var genuine = new AgentPlatform.CredentialBroker.Domain.Entities.CredentialLease(Guid.NewGuid(), Scope, $"database/creds/{Role}/abc123", time.GetUtcNow(), time.GetUtcNow().AddMinutes(1));
        genuine.AssociateTenant(Tenant);
        await backend.RevokeAsync(genuine);
        Assert.Contains($"PUT /v1/sys/leases/revoke/database/creds/{Role}/abc123", fake.Requests);
        Assert.Equal(new[] { $"database/creds/{Role}/abc123" }, fake.RevokedLeases.ToArray());
    }

    /// <summary>
    /// build-connector-credentials, over the REAL HashiCorp adapter: the same scope name in two tenants leases through two different tenant-bound roles (the
    /// tenant is in the role path), each lease carries its credential from the vault's data object, and tenant B can not revoke tenant A's lease.
    /// </summary>
    [Fact]
    public async Task LeaseCapableStore_TwoTenants_SameScope_UseTwoRoles_AndCannotRevokeEachOthersLease()
    {
        var fake = new FakeHashiCorp { GrantedLeaseSeconds = 600 };
        var time = new ManualTime();
        var store = new HashiCorpVaultSecretStore(new HttpClient(fake), new HashiCorpVaultOptions { Address = "http://127.0.0.1:8200", AuthMethod = "Token", Token = "static-token" }, true, time, TimeSpan.FromSeconds(5));
        var backend = new StoreBackedSecretBackend(store, time);
        var tenantB = new TenantId(Guid.Parse("bbbbbbbb-2222-4222-8222-bbbbbbbbbbbb"));

        var a = await backend.IssueAsync(Tenant, Scope, TimeSpan.FromMinutes(5));
        var b = await backend.IssueAsync(tenantB, Scope, TimeSpan.FromMinutes(5));

        Assert.StartsWith($"database/creds/{Role}/", a.BackendLeaseId);
        Assert.StartsWith($"database/creds/{StoreBackedSecretBackend.RoleName(tenantB, "Salesforce", "Read-Only")}/", b.BackendLeaseId);
        Assert.NotEqual(a.BackendLeaseId.Split('/')[2], b.BackendLeaseId.Split('/')[2]);
        Assert.Equal("u", a.Secret!.Reveal()["username"]);
        Assert.Equal("pw-never-read", b.Secret!.Reveal()["password"]); // the vault's generated credential is delivered, not read back from anywhere else

        var forged = new AgentPlatform.CredentialBroker.Domain.Entities.CredentialLease(Guid.NewGuid(), Scope, a.BackendLeaseId, a.IssuedAt, a.ExpiresAt);
        forged.AssociateTenant(tenantB);
        await Assert.ThrowsAsync<SecretAccessDeniedException>(() => backend.RevokeAsync(forged));
        Assert.Empty(fake.RevokedLeases);
        await backend.RevokeAsync(a);
        Assert.Equal(new[] { a.BackendLeaseId }, fake.RevokedLeases.ToArray());
    }

    /// <summary>The Broker store is separate from the platform provider: its own prefix, and a refusal is a typed failure.</summary>
    [Fact]
    public async Task VaultRefusal_PropagatesAsAccessDenied()
    {
        var fake = new FakeHashiCorp { Mode = VaultMode.Deny };
        var store = new HashiCorpVaultSecretStore(new HttpClient(fake), new HashiCorpVaultOptions { Address = "http://127.0.0.1:8200", AuthMethod = "Token", Token = "static-token" }, true, TimeProvider.System, TimeSpan.FromSeconds(5));
        var backend = new StoreBackedSecretBackend(store, TimeProvider.System);
        await Assert.ThrowsAsync<SecretAccessDeniedException>(() => backend.IssueAsync(Tenant, Scope, TimeSpan.FromMinutes(1)));
    }

    /// <summary>The in-memory backend is allowed only in Development; a registered secret store wins; production without one refuses.</summary>
    [Fact]
    public void Registration_InMemoryOnlyInDevelopment()
    {
        var config = TestData.Config();

        var dev = new ServiceCollection().AddCredentialBroker(config, new FakeEnvironment("Development"));
        Assert.Equal(typeof(InMemorySecretBackend), dev.Last(d => d.ServiceType == typeof(ISecretBackend)).ImplementationType);

        Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddCredentialBroker(config, new FakeEnvironment("Production")));

        var withStore = new ServiceCollection();
        withStore.AddSingleton<ISecretStore>(new FakeSecretStore(new ManualTime()));
        withStore.AddCredentialBroker(config, new FakeEnvironment("Production"));
        using var sp = withStore.BuildServiceProvider();
        Assert.IsType<StoreBackedSecretBackend>(sp.GetRequiredService<ISecretBackend>());
    }
}

/// <summary>The Runner's service token key through the seam.</summary>
public sealed class ServiceTokenSeamTests
{
    private static (string PrivatePem, string PublicPem) NewPair()
    {
        using var rsa = RSA.Create(2048);
        return (rsa.ExportPkcs8PrivateKeyPem(), rsa.ExportSubjectPublicKeyInfoPem());
    }

    private static bool SignedBy(string token, string publicPem)
    {
        // Verified by hand (RS256 = RSASSA-PKCS1-v1_5 with SHA-256) so a signature-provider cache in the JWT library can never colour the result.
        using var rsa = RSA.Create();
        rsa.ImportFromPem(publicPem);
        var parts = token.Split('.');
        Assert.Equal(3, parts.Length);
        return rsa.VerifyData(System.Text.Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Base64UrlEncoder.DecodeBytes(parts[2]), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    /// <summary>The issuer signs with the key from the provider (nothing in configuration) and follows a rotated key without a restart.</summary>
    [Fact]
    public async Task Issuer_ReadsThePrivateKeyFromTheProvider_AndFollowsRotation()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var (priv1, pub1) = NewPair();
        var (priv2, pub2) = NewPair();
        store.Put("service-auth/runner-private-key", SecretPemKeySet.ToJson(new Dictionary<string, string?> { ["r1"] = priv1 }, "r1"));
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, new CaptureLoggerProvider().For<PlatformSecretProvider>());
        var issuer = new ServiceTokenIssuer(Options.Create(new ServiceAuthOptions()), time, provider);
        var tenant = Guid.NewGuid();

        var t1 = issuer.Mint(tenant);
        Assert.True(SignedBy(t1, pub1));
        Assert.False(SignedBy(t1, pub2));

        // The second key is added first, then made active with a higher generation (VS-15 step 2); the first stays listed.
        store.Put("service-auth/runner-private-key", SecretPemKeySet.ToJson(new Dictionary<string, string?> { ["r1"] = priv1, ["r2"] = priv2 }, "r1", generation: 1));
        time.Advance(TimeSpan.FromMinutes(6));
        await provider.GetAsync(SecretNames.RunnerPrivateKey);
        store.Put("service-auth/runner-private-key", SecretPemKeySet.ToJson(new Dictionary<string, string?> { ["r1"] = priv1, ["r2"] = priv2 }, "r2", generation: 2));
        time.Advance(TimeSpan.FromMinutes(6));
        await provider.GetAsync(SecretNames.RunnerPrivateKey); // the refresh observes the new version
        var t2 = issuer.Mint(tenant);
        Assert.True(SignedBy(t2, pub2));
    }

    /// <summary>
    /// build-connector-credentials: the Broker token is the same family as the Platform API token (same key, issuer, client id, tenant, token_use, kid) with the
    /// Broker's own audience, and a lifetime within the Broker's cap; the Platform API token keeps its own audience.
    /// </summary>
    [Fact]
    public void Issuer_MintsABrokerAudienceToken_AndAPlatformApiToken_ThatDiffersOnlyInAudience()
    {
        var (priv, pub) = NewPair();
        var issuer = new ServiceTokenIssuer(Options.Create(new ServiceAuthOptions { PrivateKeyPem = priv, Lifetime = TimeSpan.FromMinutes(10) }), TimeProvider.System);
        var tenant = Guid.NewGuid();

        var broker = new JwtSecurityTokenHandler().ReadJwtToken(issuer.MintForBroker(tenant));
        var platform = new JwtSecurityTokenHandler().ReadJwtToken(issuer.Mint(tenant));

        Assert.Equal(new[] { "agentplatform-credential-broker" }, broker.Audiences.ToArray());
        Assert.Equal(new[] { "agentplatform-platform-api-internal" }, platform.Audiences.ToArray());
        Assert.NotEqual(broker.Audiences.Single(), platform.Audiences.Single());
        Assert.Equal(platform.Issuer, broker.Issuer);
        Assert.Equal("agent-runner", broker.Claims.Single(c => c.Type == "client_id").Value);
        Assert.Equal("agent-runner", broker.Claims.Single(c => c.Type == "sub").Value);
        Assert.Equal(tenant.ToString(), broker.Claims.Single(c => c.Type == "tenant_id").Value);
        Assert.Equal("service", broker.Claims.Single(c => c.Type == "token_use").Value);
        Assert.True(broker.ValidTo - broker.ValidFrom <= TimeSpan.FromMinutes(5), "capped at five minutes whatever is configured");
        Assert.True(SignedBy(issuer.MintForBroker(tenant), pub));
        Assert.Throws<ArgumentException>(() => issuer.MintForBroker(Guid.Empty));
    }

    /// <summary>Without a provider the issuer still reads the configured PEM exactly as before.</summary>
    [Fact]
    public void Issuer_WithoutAProvider_UsesTheConfiguredKey()
    {
        var (priv, pub) = NewPair();
        var issuer = new ServiceTokenIssuer(Options.Create(new ServiceAuthOptions { PrivateKeyPem = priv }), TimeProvider.System);
        Assert.True(SignedBy(issuer.Mint(Guid.NewGuid()), pub));
    }

    /// <summary>A provider key that is not an RSA private key is refused with a value-free message.</summary>
    [Fact]
    public void Issuer_RefusesAnInvalidProviderKey()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        store.Put("service-auth/runner-private-key", "not a pem at all");
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, new CaptureLoggerProvider().For<PlatformSecretProvider>());
        var ex = Assert.Throws<InvalidOperationException>(() => new ServiceTokenIssuer(Options.Create(new ServiceAuthOptions()), time, provider).Mint(Guid.NewGuid()));
        Assert.DoesNotContain("not a pem", ex.Message);
    }

    /// <summary>The key bootstrap generates nothing and does not demand a configured key when the seam is active (not even in production).</summary>
    [Fact]
    public void KeyBootstrap_StepsAside_WhenTheSeamIsActive()
    {
        var active = new ConfigurationManager();
        active["Secrets:Provider"] = "HashiCorp";
        Assert.Null(ServiceKeyBootstrap.EnsureConfigured(active, isDevelopment: false));

        var legacy = new ConfigurationManager();
        Assert.Throws<InvalidOperationException>(() => ServiceKeyBootstrap.EnsureConfigured(legacy, isDevelopment: false));
    }
}

/// <summary>The Vault token file handler.</summary>
public sealed class VaultTokenFileHandlerTests
{
    private sealed class Capture : HttpMessageHandler
    {
        public string? Token { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Token = request.Headers.TryGetValues("X-Vault-Token", out var v) ? v.Single() : null;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        }
    }

    /// <summary>The token is read from the file on every request, so a renewed token is used at once; an unreadable file fails without naming the path.</summary>
    [Fact]
    public async Task ReadsTheTokenFreshEachRequest()
    {
        var path = Path.Combine(Path.GetTempPath(), "vt-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(path, "token-one\n");
        var capture = new Capture();
        using var invoker = new HttpMessageInvoker(new VaultTokenFileHandler(path) { InnerHandler = capture });
        await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1/x"), default);
        Assert.Equal("token-one", capture.Token);
        await File.WriteAllTextAsync(path, "token-two");
        await invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1/x"), default);
        Assert.Equal("token-two", capture.Token);

        File.Delete(path);
        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => invoker.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1/x"), default));
        Assert.DoesNotContain(path, ex.Message);
    }
}
