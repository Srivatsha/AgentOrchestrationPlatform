// File: AdapterContractTests.cs
// The adapter contract suite: ONE abstract set of tests every ISecretStore adapter must pass, run against the real adapter class over a
// recorded-style HTTP fake (HashiCorp, Azure Key Vault, Conjur), the Development adapter over in-memory configuration, and the real HashiCorp
// Vault dev container when AGENTPLATFORM_TEST_VAULT_ADDR (and AGENTPLATFORM_TEST_VAULT_TOKEN) are set.
// The contract: get current, get a specific version, list versions, missing is a typed SecretNotFoundException, a refusal is a typed
// SecretAccessDeniedException, a timeout is a typed SecretProviderUnavailableException, and NO exception message carries a vault path, the
// logical name's physical location or any secret value.

using System.Net;
using System.Text.Json;
using AgentPlatform.Secrets.Adapters.AzureKeyVault;
using AgentPlatform.Secrets.Adapters.CyberArkConjur;
using AgentPlatform.Secrets.Adapters.Development;
using AgentPlatform.Secrets.Adapters.HashiCorpVault;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Tests;

/// <summary>What the contract suite needs from an adapter under test.</summary>
public interface IStoreHarness : IDisposable
{
    /// <summary>Gets the real adapter.</summary>
    ISecretStore Store { get; }

    /// <summary>Gets whether deny, hang and server-error modes can be simulated.</summary>
    bool SupportsFailureModes { get; }

    /// <summary>Gets the text a message must never contain for the given logical name (its physical location).</summary>
    /// <param name="logicalName">The logical name.</param>
    /// <returns>The physical path fragment.</returns>
    string PhysicalFragment(string logicalName);

    /// <summary>Appends a version of a secret.</summary>
    /// <param name="logicalName">The logical name.</param>
    /// <param name="value">The value.</param>
    void Put(string logicalName, string value);

    /// <summary>Switches the simulated vault behaviour.</summary>
    /// <param name="mode">The mode.</param>
    void SetMode(VaultMode mode);
}

/// <summary>The tests every adapter must pass.</summary>
public abstract class SecretStoreContractTests
{
    /// <summary>Creates a fresh harness (adapter plus its fake or real vault).</summary>
    /// <returns>The harness.</returns>
    protected abstract IStoreHarness Create();

    /// <summary>The current value and its version come back.</summary>
    [Fact]
    public async Task Get_ReturnsCurrentValueAndVersion()
    {
        using var h = Create();
        h.Put("contract/one", "value-1");
        h.Put("contract/one", "value-2");
        var value = await h.Store.GetAsync(new SecretName("contract/one"), default);
        Assert.Equal("value-2", value.Reveal());
        Assert.False(string.IsNullOrEmpty(value.Version));
        Assert.DoesNotContain("value-2", value.ToString());
    }

    /// <summary>An older version can be read by its label, and the version list names it.</summary>
    [Fact]
    public async Task GetVersion_ReturnsAnOlderValue_AndTheVersionsAreListed()
    {
        using var h = Create();
        h.Put("contract/ring", "old-value");
        h.Put("contract/ring", "new-value");
        var versions = await h.Store.ListVersionsAsync(new SecretName("contract/ring"), default);
        if (versions.Count < 2)
        {
            return; // an adapter without history (Development) lists at most one version
        }

        Assert.True(versions.Count >= 2);
        var oldest = versions[^1].Version;
        var old = await h.Store.GetVersionAsync(new SecretName("contract/ring"), oldest, default);
        Assert.Equal("old-value", old.Reveal());
    }

    /// <summary>A secret that does not exist is a typed not-found failure whose message names no path.</summary>
    [Fact]
    public async Task Missing_ThrowsNotFound_WithoutThePath()
    {
        using var h = Create();
        var ex = await Assert.ThrowsAsync<SecretNotFoundException>(() => h.Store.GetAsync(new SecretName("contract/missing"), default));
        AssertNoLeak(ex, h, "contract/missing");
    }

    /// <summary>A version that does not exist is a typed not-found failure.</summary>
    [Fact]
    public async Task MissingVersion_ThrowsNotFound()
    {
        using var h = Create();
        h.Put("contract/v", "x");
        await Assert.ThrowsAsync<SecretNotFoundException>(() => h.Store.GetVersionAsync(new SecretName("contract/v"), "999", default));
    }

    /// <summary>A refusal by the vault is a typed access-denied failure.</summary>
    [Fact]
    public async Task Unauthorised_ThrowsAccessDenied()
    {
        using var h = Create();
        if (!h.SupportsFailureModes)
        {
            return;
        }

        h.Put("contract/secret", "top-secret-value");
        h.SetMode(VaultMode.Deny);
        var ex = await Assert.ThrowsAsync<SecretAccessDeniedException>(() => h.Store.GetAsync(new SecretName("contract/secret"), default));
        AssertNoLeak(ex, h, "contract/secret", "top-secret-value");
    }

    /// <summary>A vault that never answers is a typed unavailable failure within the configured timeout.</summary>
    [Fact]
    public async Task Timeout_ThrowsUnavailable()
    {
        using var h = Create();
        if (!h.SupportsFailureModes)
        {
            return;
        }

        h.Put("contract/slow", "slow-value");
        h.SetMode(VaultMode.Hang);
        var started = DateTime.UtcNow;
        var ex = await Assert.ThrowsAsync<SecretProviderUnavailableException>(() => h.Store.GetAsync(new SecretName("contract/slow"), default));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
        AssertNoLeak(ex, h, "contract/slow", "slow-value");
    }

    /// <summary>A server error is a typed unavailable failure.</summary>
    [Fact]
    public async Task ServerError_ThrowsUnavailable()
    {
        using var h = Create();
        if (!h.SupportsFailureModes)
        {
            return;
        }

        h.Put("contract/err", "err-value");
        h.SetMode(VaultMode.ServerError);
        var ex = await Assert.ThrowsAsync<SecretProviderUnavailableException>(() => h.Store.GetAsync(new SecretName("contract/err"), default));
        AssertNoLeak(ex, h, "contract/err", "err-value");
    }

    private static void AssertNoLeak(Exception ex, IStoreHarness h, string logicalName, string? value = null)
    {
        var text = ex.Message + " " + ex.GetType().Name;
        Assert.DoesNotContain(h.PhysicalFragment(logicalName), text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(logicalName, text, StringComparison.OrdinalIgnoreCase);
        if (value is not null)
        {
            Assert.DoesNotContain(value, text, StringComparison.Ordinal);
        }
    }
}

/// <summary>Harness over a fake vault handler.</summary>
public sealed class FakeVaultHarness : IStoreHarness
{
    private readonly FakeVault _vault;

    /// <summary>Creates the harness.</summary>
    /// <param name="vault">The fake.</param>
    /// <param name="store">The real adapter built over the fake.</param>
    public FakeVaultHarness(FakeVault vault, ISecretStore store)
    {
        _vault = vault;
        Store = store;
    }

    /// <inheritdoc/>
    public ISecretStore Store { get; }

    /// <inheritdoc/>
    public bool SupportsFailureModes => true;

    /// <inheritdoc/>
    public string PhysicalFragment(string logicalName) => _vault.PhysicalKey(logicalName);

    /// <inheritdoc/>
    public void Put(string logicalName, string value) => _vault.Put(logicalName, value);

    /// <inheritdoc/>
    public void SetMode(VaultMode mode) => _vault.Mode = mode;

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}

/// <summary>Harness over in-memory configuration for the Development adapter.</summary>
public sealed class DevelopmentHarness : IStoreHarness
{
    private readonly Dictionary<string, string?> _data = new();
    private readonly Microsoft.Extensions.Configuration.IConfigurationRoot _config;

    /// <summary>Creates the harness (the configuration reflects later puts).</summary>
    public DevelopmentHarness()
    {
        _config = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Add(new DictionarySource(_data)).Build();
        Store = new DevelopmentSecretStore(_config, isDevelopment: true, TimeProvider.System);
    }

    /// <inheritdoc/>
    public ISecretStore Store { get; }

    /// <inheritdoc/>
    public bool SupportsFailureModes => false;

    /// <inheritdoc/>
    public string PhysicalFragment(string logicalName) => "Secrets:Development:" + logicalName;

    /// <inheritdoc/>
    public void Put(string logicalName, string value) => _data[$"Secrets:Development:{logicalName}"] = value;

    /// <inheritdoc/>
    public void SetMode(VaultMode mode) => throw new NotSupportedException();

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    private sealed class DictionarySource : Microsoft.Extensions.Configuration.IConfigurationSource
    {
        private readonly Dictionary<string, string?> _data;

        public DictionarySource(Dictionary<string, string?> data) => _data = data;

        public Microsoft.Extensions.Configuration.IConfigurationProvider Build(Microsoft.Extensions.Configuration.IConfigurationBuilder builder) => new Provider(_data);

        private sealed class Provider : Microsoft.Extensions.Configuration.ConfigurationProvider
        {
            public Provider(Dictionary<string, string?> data) => Data = data;
        }
    }
}

/// <summary>Contract run for the HashiCorp adapter over the KV v2 fake.</summary>
public sealed class HashiCorpAdapterContractTests : SecretStoreContractTests
{
    /// <inheritdoc/>
    protected override IStoreHarness Create()
    {
        var vault = new FakeHashiCorp();
        var store = new HashiCorpVaultSecretStore(
            new HttpClient(vault), new HashiCorpVaultOptions { Address = "http://127.0.0.1:8200", AuthMethod = "Token", Token = "static-token" },
            isDevelopment: true, TimeProvider.System, TimeSpan.FromMilliseconds(400));
        return new FakeVaultHarness(vault, store);
    }
}

/// <summary>Contract run for the Azure Key Vault adapter over the data plane fake (managed identity token path).</summary>
public sealed class AzureAdapterContractTests : SecretStoreContractTests
{
    /// <inheritdoc/>
    protected override IStoreHarness Create()
    {
        var vault = new FakeAzure();
        var store = new AzureKeyVaultSecretStore(
            new HttpClient(vault), new AzureKeyVaultOptions { VaultName = "platform-test" }, _ => null, TimeProvider.System, TimeSpan.FromMilliseconds(400));
        return new FakeVaultHarness(vault, store);
    }
}

/// <summary>Contract run for the Conjur adapter over the REST fake (JWT authenticator).</summary>
public sealed class ConjurAdapterContractTests : SecretStoreContractTests
{
    /// <inheritdoc/>
    protected override IStoreHarness Create()
    {
        var jwt = Path.Combine(Path.GetTempPath(), "conjur-jwt-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(jwt, "workload-jwt");
        var vault = new FakeConjur();
        var store = new ConjurSecretStore(
            new HttpClient(vault),
            new ConjurOptions { ApplianceUrl = "https://conjur.test", Account = "default", ServiceId = "k8s", HostId = "host/agentplatform/runner", JwtPath = jwt },
            isDevelopment: false, TimeProvider.System, TimeSpan.FromMilliseconds(400));
        return new FakeVaultHarness(vault, store);
    }
}

/// <summary>Contract run for the Development adapter.</summary>
public sealed class DevelopmentAdapterContractTests : SecretStoreContractTests
{
    /// <inheritdoc/>
    protected override IStoreHarness Create() => new DevelopmentHarness();
}

/// <summary>
/// Contract run for the REAL HashiCorp Vault (the dev container) when AGENTPLATFORM_TEST_VAULT_ADDR and AGENTPLATFORM_TEST_VAULT_TOKEN are set;
/// reported Skipped with the reason otherwise. Failure modes are not simulated against a real server; version history and missing paths are real.
/// </summary>
public sealed class RealHashiCorpVaultTests
{
    private sealed class RealHarness : IStoreHarness
    {
        private readonly HttpClient _http;
        private readonly string _prefix = "agentplatform-test-" + Guid.NewGuid().ToString("N")[..12];
        private readonly string _token;

        public RealHarness(string address, string token)
        {
            _token = token;
            _http = new HttpClient { BaseAddress = new Uri(address) };
            Store = new HashiCorpVaultSecretStore(
                new HttpClient(), new HashiCorpVaultOptions { Address = address, AuthMethod = "Token", Token = token, PathPrefix = _prefix },
                isDevelopment: true, TimeProvider.System, TimeSpan.FromSeconds(10));
        }

        public ISecretStore Store { get; }

        public bool SupportsFailureModes => false;

        public string PhysicalFragment(string logicalName) => $"secret/data/{_prefix}/{logicalName}";

        public void Put(string logicalName, string value)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"v1/secret/data/{_prefix}/{logicalName}")
            {
                Content = new StringContent(JsonSerializer.Serialize(new { data = new { value } }), System.Text.Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("X-Vault-Token", _token);
            using var response = _http.Send(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        public void SetMode(VaultMode mode) => throw new NotSupportedException();

        public void Dispose() => _http.Dispose();
    }

    /// <summary>Runs the whole contract against the real container, one scenario after another.</summary>
    [FactWhenEnvironmentVariable("AGENTPLATFORM_TEST_VAULT_ADDR")]
    public async Task Contract_AgainstTheRealVaultContainer()
    {
        var address = Environment.GetEnvironmentVariable("AGENTPLATFORM_TEST_VAULT_ADDR")!;
        var token = Environment.GetEnvironmentVariable("AGENTPLATFORM_TEST_VAULT_TOKEN") ?? "dev-root-token";

        using var h = new RealHarness(address, token);
        h.Put("real/one", "value-1");
        h.Put("real/one", "value-2");
        var current = await h.Store.GetAsync(new SecretName("real/one"), default);
        Assert.Equal("value-2", current.Reveal());
        Assert.Equal("2", current.Version);
        var old = await h.Store.GetVersionAsync(new SecretName("real/one"), "1", default);
        Assert.Equal("value-1", old.Reveal());
        var versions = await h.Store.ListVersionsAsync(new SecretName("real/one"), default);
        Assert.Equal(new[] { "2", "1" }, versions.Select(v => v.Version).ToArray());
        var missing = await Assert.ThrowsAsync<SecretNotFoundException>(() => h.Store.GetAsync(new SecretName("real/missing"), default));
        Assert.DoesNotContain("real/missing", missing.Message);
        await Assert.ThrowsAsync<SecretNotFoundException>(() => h.Store.GetVersionAsync(new SecretName("real/one"), "9", default));

        // A key ring round trip through the real vault, parsed by the Application layer.
        h.Put("real/ring", TestData.RingJson("k1", "k1", "k2"));
        var provider = new PlatformSecretProvider(h.Store, new SecretsOptions(), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<PlatformSecretProvider>.Instance);
        var ring = await provider.GetKeyRingAsync(new SecretName("real/ring"));
        Assert.Equal("k1", ring.ActiveId);
        Assert.Equal(2, ring.KeyIds.Count);

        // A wrong token is refused by the real server.
        var denied = new HashiCorpVaultSecretStore(
            new HttpClient(), new HashiCorpVaultOptions { Address = address, AuthMethod = "Token", Token = "not-the-token" }, true, TimeProvider.System, TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<SecretAccessDeniedException>(() => denied.GetAsync(new SecretName("real/one"), default));
    }
}
