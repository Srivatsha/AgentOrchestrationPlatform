// File: ProviderTests.cs
// Tests of the REAL PlatformSecretProvider over a fake store and a manual clock: caching, refresh on the interval, rotation events, serving the
// last good value while the vault fails, the maximum staleness, fail-fast warm-up, key ring parsing; plus the value objects (SecretName,
// SecretValue, SecretKeyRing) and the options validation.

using System.Text.Json;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentPlatform.Secrets.Tests;

/// <summary>Tests of the cached provider.</summary>
public sealed class PlatformSecretProviderTests
{
    private static (PlatformSecretProvider Provider, FakeSecretStore Store, ManualTime Time, CaptureLoggerProvider Log) Create(SecretsOptions? options = null)
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var log = new CaptureLoggerProvider();
        var provider = new PlatformSecretProvider(store, options ?? new SecretsOptions(), time, log.For<PlatformSecretProvider>());
        return (provider, store, time, log);
    }

    /// <summary>SE-L04: the PLATFORM provider never serves a customer credential name (credentials/...), whatever the store holds: "not found", and the store is not even asked. Other names are unaffected.</summary>
    [Fact]
    public async Task Get_RefusesCustomerCredentialNames_WithoutAskingTheStore()
    {
        var (provider, store, _, _) = Create();
        var tenant = Guid.NewGuid();
        var name = CredentialSecretNaming.StaticName(tenant, "browser", "portal-login");
        store.Put(name.Value, "{\"username\":\"u\",\"password\":\"p\"}");

        await Assert.ThrowsAsync<SecretNotFoundException>(() => provider.GetAsync(name));
        await Assert.ThrowsAsync<SecretNotFoundException>(() => provider.GetVersionAsync(name, "1"));
        Assert.Equal(0, store.Reads);

        store.Put("credentialsx/one", "v");
        Assert.Equal("v", (await provider.GetAsync(new SecretName("credentialsx/one"))).Reveal());
    }

    /// <summary>SE-R3-08: WarmUp (and so Refresh) also refuse a customer credential name: "not found", and the store is never asked.</summary>
    [Fact]
    public async Task WarmUp_RefusesCustomerCredentialNames_WithoutAskingTheStore()
    {
        var (provider, store, _, _) = Create();
        var name = CredentialSecretNaming.StaticName(Guid.NewGuid(), "browser", "portal-login");
        store.Put(name.Value, "{\"username\":\"u\",\"password\":\"p\"}");

        await Assert.ThrowsAsync<SecretNotFoundException>(() => provider.WarmUpAsync(new[] { name }));
        await provider.RefreshAsync();

        Assert.Equal(0, store.Reads);
    }

    /// <summary>A value is read once and served from the cache until the refresh interval passes.</summary>
    [Fact]
    public async Task Get_IsCached_UntilTheRefreshInterval()
    {
        var (provider, store, time, _) = Create();
        store.Put("a/one", "v1");
        var name = new SecretName("a/one");
        Assert.Equal("v1", (await provider.GetAsync(name)).Reveal());
        Assert.Equal("v1", (await provider.GetAsync(name)).Reveal());
        Assert.Equal(1, store.Reads);

        time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        await provider.GetAsync(name);
        Assert.Equal(2, store.Reads);
    }

    /// <summary>A new version seen on refresh raises Rotated with the logical name, and the new value is served.</summary>
    [Fact]
    public async Task Refresh_RaisesRotated_WhenTheVersionChanges()
    {
        var (provider, store, time, _) = Create();
        store.Put("a/one", "v1");
        var name = new SecretName("a/one");
        await provider.GetAsync(name);
        var seen = new List<SecretRotatedEventArgs>();
        provider.Rotated += seen.Add;

        await provider.RefreshAsync();
        Assert.Empty(seen); // nothing changed

        store.Put("a/one", "v2");
        await provider.RefreshAsync();
        Assert.Single(seen);
        Assert.Equal(name, seen[0].Name);
        Assert.Equal("2", seen[0].Version);
        Assert.Equal("v2", (await provider.GetAsync(name)).Reveal());
    }

    /// <summary>A throwing Rotated handler does not stop the refresh or other handlers.</summary>
    [Fact]
    public async Task RotatedHandlerFailure_IsIsolated()
    {
        var (provider, store, _, _) = Create();
        store.Put("a/one", "v1");
        await provider.GetAsync(new SecretName("a/one"));
        var second = 0;
        provider.Rotated += _ => throw new InvalidOperationException("boom");
        provider.Rotated += _ => second++;
        store.Put("a/one", "v2");
        await provider.RefreshAsync();
        Assert.Equal(1, second);
    }

    /// <summary>While the vault fails the last good value is served, then the call fails past the maximum staleness.</summary>
    [Fact]
    public async Task VaultFailure_ServesTheLastGoodValue_ThenFailsPastMaxStaleness()
    {
        var (provider, store, time, log) = Create(new SecretsOptions { RefreshInterval = TimeSpan.FromMinutes(1), MaxStaleness = TimeSpan.FromMinutes(10) });
        store.Put("a/one", "good-value");
        var name = new SecretName("a/one");
        await provider.GetAsync(name);

        store.Failure = new SecretProviderUnavailableException();
        time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal("good-value", (await provider.GetAsync(name)).Reveal());
        Assert.Contains("serving the last good value", log.AllText);

        time.Advance(TimeSpan.FromMinutes(9)); // 11 minutes since the last good read
        await Assert.ThrowsAsync<SecretStaleException>(() => provider.GetAsync(name));

        store.Failure = null;
        time.Advance(TimeSpan.FromSeconds(11)); // the failure backoff has passed
        Assert.Equal("good-value", (await provider.GetAsync(name)).Reveal()); // recovers on the next read
    }

    /// <summary>After a failure the vault is not hit again for the backoff period.</summary>
    [Fact]
    public async Task AfterAFailure_TheVaultIsNotHammered()
    {
        var (provider, store, time, _) = Create(new SecretsOptions { RefreshInterval = TimeSpan.FromSeconds(30), MaxStaleness = TimeSpan.FromHours(1) });
        store.Put("a/one", "v");
        var name = new SecretName("a/one");
        await provider.GetAsync(name);
        store.Failure = new SecretProviderUnavailableException();
        time.Advance(TimeSpan.FromSeconds(40));
        await provider.GetAsync(name);
        var reads = store.Reads;
        for (var i = 0; i < 5; i++)
        {
            await provider.GetAsync(name);
        }

        Assert.Equal(reads, store.Reads);
    }

    /// <summary>With nothing cached, a failure is rethrown (typed), and a warm-up of a missing secret fails fast.</summary>
    [Fact]
    public async Task NothingCached_FailureIsThrown_AndWarmUpFailsFast()
    {
        var (provider, store, _, _) = Create();
        await Assert.ThrowsAsync<SecretNotFoundException>(() => provider.GetAsync(new SecretName("a/missing")));
        store.Put("a/there", "x");
        await Assert.ThrowsAsync<SecretNotFoundException>(() => provider.WarmUpAsync(new[] { new SecretName("a/there"), new SecretName("a/missing") }));
    }

    /// <summary>A specific version is read straight through the store.</summary>
    [Fact]
    public async Task GetVersion_ReadsThroughTheStore()
    {
        var (provider, store, _, _) = Create();
        store.Put("a/one", "first");
        store.Put("a/one", "second");
        Assert.Equal("first", (await provider.GetVersionAsync(new SecretName("a/one"), "1")).Reveal());
    }

    /// <summary>A key ring is parsed once per version and re-parsed on rotation.</summary>
    [Fact]
    public async Task GetKeyRing_ParsesAndTracksVersions()
    {
        var (provider, store, _, _) = Create();
        var k1 = TestData.NewKey();
        store.Put("ring/x", TestData.RingOf("k1", 0, new Dictionary<string, string?> { ["k1"] = k1 }));
        var name = new SecretName("ring/x");
        var first = await provider.GetKeyRingAsync(name);
        Assert.Same(first, await provider.GetKeyRingAsync(name));
        Assert.Equal("k1", first.ActiveId);

        // k2 is added first, then activated with a higher generation (VS-08); k1 keeps its material.
        var k2 = TestData.NewKey();
        store.Put("ring/x", TestData.RingOf("k1", 1, new Dictionary<string, string?> { ["k1"] = k1, ["k2"] = k2 }));
        await provider.RefreshAsync();
        store.Put("ring/x", TestData.RingOf("k2", 2, new Dictionary<string, string?> { ["k1"] = k1, ["k2"] = k2 }));
        await provider.RefreshAsync();
        var second = await provider.GetKeyRingAsync(name);
        Assert.Equal("k2", second.ActiveId);
        Assert.Equal(new[] { "k1", "k2" }, second.KeyIds.OrderBy(i => i).ToArray());
    }

    /// <summary>An invalid stored ring is a configuration failure whose message holds none of the text.</summary>
    [Fact]
    public async Task GetKeyRing_RejectsAnInvalidRing_WithoutEchoingIt()
    {
        var (provider, store, _, _) = Create();
        store.Put("ring/bad", "{\"active\":\"missing\",\"keys\":{\"k1\":\"" + TestData.NewKey() + "\"}}");
        var ex = await Assert.ThrowsAsync<SecretConfigurationException>(() => provider.GetKeyRingAsync(new SecretName("ring/bad")));
        Assert.DoesNotContain("missing", ex.Message);
    }

    /// <summary>The intervals are validated at construction.</summary>
    [Fact]
    public void Options_AreValidated()
    {
        Assert.Throws<SecretConfigurationException>(() => new SecretsOptions { RefreshInterval = TimeSpan.FromSeconds(5) }.Validate());
        Assert.Throws<SecretConfigurationException>(() => new SecretsOptions { RefreshInterval = TimeSpan.FromMinutes(5), MaxStaleness = TimeSpan.FromMinutes(1) }.Validate());
        new SecretsOptions { RefreshInterval = TimeSpan.FromSeconds(10) }.Validate();
        Assert.Throws<SecretConfigurationException>(() => new PlatformSecretProvider(
            new FakeSecretStore(new ManualTime()), new SecretsOptions { RequestTimeout = TimeSpan.Zero }, TimeProvider.System, NullLogger<PlatformSecretProvider>.Instance));
    }
}

/// <summary>Tests of the value objects.</summary>
public sealed class ValueObjectTests
{
    /// <summary>Valid names pass; traversal, separators and odd characters are refused.</summary>
    [Theory]
    [InlineData("artifacts/kek-ring", true)]
    [InlineData("service-auth/runner-private-key", true)]
    [InlineData("db/platform-connection", true)]
    [InlineData("a", true)]
    [InlineData("../etc/passwd", false)]
    [InlineData("a/../b", false)]
    [InlineData("/leading", false)]
    [InlineData("trailing/", false)]
    [InlineData("double//slash", false)]
    [InlineData("back\\slash", false)]
    [InlineData("percent%2e%2e", false)]
    [InlineData("Upper/case", false)]
    [InlineData("dot.ted", false)]
    [InlineData("a/b/c/d/e", false)]
    [InlineData("-lead", false)]
    [InlineData("", false)]
    public void SecretName_AllowPattern(string text, bool valid)
    {
        Assert.Equal(valid, SecretName.TryCreate(text, out _));
        if (!valid)
        {
            var ex = Assert.Throws<ArgumentException>(() => new SecretName(text));
            Assert.DoesNotContain(text.Length > 3 ? text : "no-text", ex.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>A value shows only a redacted marker in ToString and in a debugger or JSON dump.</summary>
    [Fact]
    public void SecretValue_IsRedacted_AndNotSerialisable()
    {
        var value = new SecretValue("super-secret-material", "7", DateTimeOffset.UtcNow);
        Assert.DoesNotContain("super-secret", value.ToString());
        Assert.DoesNotContain("super-secret", $"{value}");
        Assert.DoesNotContain("super-secret", JsonSerializer.Serialize(value));
        Assert.Equal("super-secret-material", value.Reveal());
        var bytes = value.RevealBytes();
        bytes[0] = 0;
        Assert.Equal("super-secret-material", value.Reveal()); // the copy is independent
    }

    /// <summary>The key ring parser accepts the wire format and rejects every malformed variant.</summary>
    [Fact]
    public void KeyRing_ParsesTheWireFormat_AndRejectsBadInput()
    {
        var good = TestData.RingJson("a", "a", "b");
        var ring = SecretKeyRing.Parse(good, "1");
        Assert.Equal("a", ring.ActiveId);
        Assert.Equal(32, ring.GetKey("b")!.Length);
        Assert.Null(ring.GetKey("zzz"));
        Assert.Equal("[redacted key ring, 2 keys]", ring.ToString());

        var bad = new[]
        {
            "not json",
            "[]",
            "{\"active\":\"a\"}",
            "{\"active\":\"a\",\"keys\":{}}",
            "{\"active\":\"a\",\"keys\":{\"a\":\"AAAA\"}}",
            "{\"active\":\"a\",\"keys\":{\"a\":\"" + Convert.ToBase64String(new byte[32]) + "\"}}",
            "{\"active\":\"a\",\"keys\":{\"a\":\"" + Convert.ToBase64String(new byte[16]) + "\"}}",
            "{\"active\":\"b\",\"keys\":{\"a\":\"" + TestData.NewKey() + "\"}}",
            "{\"active\":\"a b\",\"keys\":{\"a b\":\"" + TestData.NewKey() + "\"}}",
        };
        foreach (var text in bad)
        {
            Assert.Throws<SecretConfigurationException>(() => SecretKeyRing.Parse(text, "1"));
        }
    }

    /// <summary>The database secret name helper builds the catalog name and refuses unsafe components.</summary>
    [Fact]
    public void SecretNames_DatabaseConnection()
    {
        Assert.Equal("db/platform-connection", SecretNames.DatabaseConnection("platform").Value);
        Assert.Throws<ArgumentException>(() => SecretNames.DatabaseConnection("../x"));
    }
}
