// File: KeyRotationTests.cs
// Tests of VS-08 (a refreshed key set that drops a key still needed or activates a key without a higher generation is REFUSED: the last good set is
// kept, a value-free warning is logged, the secret-health status says RefusedRefresh), the secret-health states (VS-08/VS-15), and VS-15 (two keys,
// primary and secondary, with the three-step rotation procedure run in order in process on a manual clock for the artifact KEK ring, the user-token
// key and the Runner's signing key pair: a token or ciphertext from either listed key is accepted at every step, a removed key is refused).

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using AgentPlatform.Artifacts.Application;
using AgentPlatform.Artifacts.Application.Crypto;
using AgentPlatform.Artifacts.Infrastructure;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;
using AgentPlatform.LlmGateway.Infrastructure.Security;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.PlatformApi;
using AgentPlatform.PlatformApi.Security.Authentication;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace AgentPlatform.Secrets.Tests;

/// <summary>The VS-08 refusal rules, status flag and last-good behaviour of the provider.</summary>
public sealed class RefreshRefusalTests
{
    private const string Ring = "ring/x";

    private static (PlatformSecretProvider Provider, FakeSecretStore Store, ManualTime Time, CaptureLoggerProvider Log) Create(SecretsOptions? options = null)
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var log = new CaptureLoggerProvider();
        return (new PlatformSecretProvider(store, options ?? new SecretsOptions(), time, log.For<PlatformSecretProvider>()), store, time, log);
    }

    private static Dictionary<string, string?> Keys(params (string Id, string Key)[] keys) => keys.ToDictionary(k => k.Id, k => (string?)k.Key);

    private static async Task<SecretKeyRing> RefreshAndReadAsync(PlatformSecretProvider provider, ManualTime time)
    {
        time.Advance(TimeSpan.FromMinutes(6));
        await provider.RefreshAsync();
        return await provider.GetKeyRingAsync(new SecretName(Ring));
    }

    /// <summary>Every refused change keeps the last good ring, reports RefusedRefresh with its fixed reason, and leaves no id or key in the log.</summary>
    [Theory]
    [InlineData("DroppedUnannounced", "DroppedKeyInUse")]
    [InlineData("DroppedWithoutHigherGeneration", "DroppedKeyInUse")]
    [InlineData("DroppedPreviousActive", "DroppedKeyInUse")]
    [InlineData("ActivatedWithoutGeneration", "UnannouncedActivation")]
    [InlineData("NewIdActivatedWithoutGeneration", "UnannouncedActivation")]
    [InlineData("GenerationLower", "GenerationRegressed")]
    [InlineData("MaterialChanged", "KeyMaterialChanged")]
    [InlineData("Invalid", "InvalidRing")]
    [InlineData("NewKeyAddedAndActivated", "UnlistedActivation")]
    [InlineData("GenerationJump", "GenerationOutOfRange")]
    public async Task ARefusedChange_KeepsTheLastGoodRing_AndRaisesTheStatusFlag(string scenario, string expectedReason)
    {
        var (provider, store, time, log) = Create();
        var a = TestData.NewKey();
        var b = TestData.NewKey();
        var c = TestData.NewKey();
        store.Put(Ring, TestData.RingOf("secretid-a", 2, Keys(("secretid-a", a), ("secretid-b", b))));
        var name = new SecretName(Ring);
        var good = await provider.GetKeyRingAsync(name);
        var next = scenario switch
        {
            "DroppedUnannounced" => TestData.RingOf("secretid-a", 3, Keys(("secretid-a", a), ("secretid-c", c))),
            "DroppedWithoutHigherGeneration" => TestData.RingOf("secretid-a", 2, Keys(("secretid-a", a), ("secretid-c", c)), new[] { "secretid-b" }),
            "DroppedPreviousActive" => TestData.RingOf("secretid-b", 3, Keys(("secretid-b", b), ("secretid-c", c)), new[] { "secretid-a" }),
            "ActivatedWithoutGeneration" => TestData.RingOf("secretid-b", 2, Keys(("secretid-a", a), ("secretid-b", b))),
            "NewIdActivatedWithoutGeneration" => TestData.RingOf("secretid-c", 2, Keys(("secretid-a", a), ("secretid-b", b), ("secretid-c", c))),
            "GenerationLower" => TestData.RingOf("secretid-a", 1, Keys(("secretid-a", a), ("secretid-b", b))),
            "MaterialChanged" => TestData.RingOf("secretid-a", 3, Keys(("secretid-a", c), ("secretid-b", b))),
            "NewKeyAddedAndActivated" => TestData.RingOf("secretid-c", 3, Keys(("secretid-a", a), ("secretid-b", b), ("secretid-c", c))),
            "GenerationJump" => TestData.RingOf("secretid-a", 5000, Keys(("secretid-a", a), ("secretid-b", b))),
            _ => "{not a ring secretid-zzz}",
        };
        store.Put(Ring, next);

        var kept = await RefreshAndReadAsync(provider, time);

        Assert.Same(good, kept);
        Assert.Equal("secretid-a", kept.ActiveId);
        Assert.Equal(2, kept.KeyIds.Count);
        var item = Assert.Single(provider.GetHealth(), i => i.Name == Ring);
        Assert.Equal(SecretHealthState.RefusedRefresh, item.State);
        Assert.Equal(expectedReason, item.Reason);
        Assert.True(log.AllText.Contains("refused", StringComparison.OrdinalIgnoreCase));
        foreach (var secret in new[] { "secretid", a, b, c, Ring })
        {
            Assert.DoesNotContain(secret, log.AllText);
        }
    }

    /// <summary>A change that follows the procedure (a higher generation, the dropped key announced and not the active one) is accepted and clears the flag.</summary>
    [Fact]
    public async Task AnAnnouncedChange_IsAccepted_AndAClearedFlagFollowsAGoodRing()
    {
        var (provider, store, time, _) = Create();
        var a = TestData.NewKey();
        var b = TestData.NewKey();
        store.Put(Ring, TestData.RingOf("a", 0, Keys(("a", a), ("b", b))));
        await provider.GetKeyRingAsync(new SecretName(Ring));

        store.Put(Ring, TestData.RingOf("a", 0, Keys(("a", a)))); // an unannounced drop
        await RefreshAndReadAsync(provider, time);
        Assert.Equal(SecretHealthState.RefusedRefresh, provider.GetHealth().Single(i => i.Name == Ring).State);

        // Rotation step 1: the secondary is regenerated (new id, old one announced, generation up).
        var b2 = TestData.NewKey();
        store.Put(Ring, TestData.RingOf("a", 1, Keys(("a", a), ("b2", b2)), new[] { "b" }));
        var ring = await RefreshAndReadAsync(provider, time);
        Assert.Equal(new[] { "a", "b2" }, ring.KeyIds.OrderBy(i => i).ToArray());
        Assert.Equal(1, ring.Generation);
        Assert.Equal(SecretHealthState.Ok, provider.GetHealth().Single(i => i.Name == Ring).State);
    }

    /// <summary>A first ring, and a ring from a vault that never carried generation metadata, load as before (generation 0).</summary>
    [Fact]
    public async Task AMissingGeneration_IsGenerationZero_AndTheFirstRingIsAlwaysAccepted()
    {
        var (provider, store, _, _) = Create();
        store.Put(Ring, TestData.RingJson("k1", "k1", "k2"));
        var ring = await provider.GetKeyRingAsync(new SecretName(Ring));
        Assert.Equal(0, ring.Generation);
        Assert.Null(ring.RotatedAt);
        Assert.Empty(ring.CreatedAt);
    }

    /// <summary>The health states: one key is RotationNeeded, an old key is RotationNeeded, an unknown age is not flagged, two fresh keys are Ok.</summary>
    [Fact]
    public async Task Health_ReportsSingleKey_OldKey_UnknownAge_AndOk()
    {
        var (provider, store, time, _) = Create(new SecretsOptions { Rotation = new RotationOptions { MaxAgeDays = 90 } });
        var now = time.GetUtcNow();
        store.Put("ring/single", TestData.RingOf("only", 0, Keys(("only", TestData.NewKey()))));
        store.Put("ring/old", TestData.RingOf("a", 0, Keys(("a", TestData.NewKey()), ("b", TestData.NewKey())), createdAt: new Dictionary<string, DateTimeOffset> { ["a"] = now.AddDays(-91), ["b"] = now.AddDays(-1) }));
        store.Put("ring/unknown", TestData.RingOf("a", 0, Keys(("a", TestData.NewKey()), ("b", TestData.NewKey()))));
        store.Put("ring/fresh", TestData.RingOf("a", 0, Keys(("a", TestData.NewKey()), ("b", TestData.NewKey())), createdAt: new Dictionary<string, DateTimeOffset> { ["a"] = now.AddDays(-89), ["b"] = now.AddDays(-1) }));
        store.Put("plain/secret", "value");
        foreach (var n in new[] { "ring/single", "ring/old", "ring/unknown", "ring/fresh" })
        {
            await provider.GetKeyRingAsync(new SecretName(n));
        }

        await provider.GetAsync(new SecretName("plain/secret"));

        var health = provider.GetHealth().ToDictionary(i => i.Name);
        Assert.Equal((SecretHealthState.RotationNeeded, "SingleKeyOnly"), (health["ring/single"].State, health["ring/single"].Reason));
        Assert.Equal((SecretHealthState.RotationNeeded, "KeyTooOld"), (health["ring/old"].State, health["ring/old"].Reason));
        Assert.Equal(SecretHealthState.Ok, health["ring/unknown"].State);
        Assert.Equal(SecretHealthState.Ok, health["ring/fresh"].State);
        Assert.Equal(SecretHealthState.Ok, health["plain/secret"].State);

        // The age moves with the clock: the fresh ring's key passes 90 days.
        time.Advance(TimeSpan.FromDays(2));
        Assert.Equal("KeyTooOld", provider.GetHealth().Single(i => i.Name == "ring/fresh").Reason);
    }

    /// <summary>Secrets:Rotation:MaxAgeDays is configurable and validated.</summary>
    [Fact]
    public void MaxAgeDays_DefaultsToNinety_AndIsValidated()
    {
        Assert.Equal(90, new SecretsOptions().Rotation.MaxAgeDays);
        Assert.Throws<SecretConfigurationException>(() => new SecretsOptions { Rotation = new RotationOptions { MaxAgeDays = 0 } }.Validate());
        var bound = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Secrets:Rotation:MaxAgeDays"] = "30" }).Build();
        var options = new SecretsOptions();
        bound.GetSection("Secrets").Bind(options);
        Assert.Equal(30, options.Rotation.MaxAgeDays);
    }

    /// <summary>The health report holds names and fixed strings only: no value, key id, key material or version label.</summary>
    [Fact]
    public async Task Health_HoldsNoValueIdOrVersion()
    {
        var (provider, store, time, _) = Create();
        var a = TestData.NewKey();
        store.Put(Ring, TestData.RingOf("secretid-a", 0, Keys(("secretid-a", a), ("secretid-b", TestData.NewKey()))));
        await provider.GetKeyRingAsync(new SecretName(Ring));
        store.Put(Ring, TestData.RingOf("secretid-b", 0, Keys(("secretid-a", a), ("secretid-b", TestData.NewKey()))));
        await RefreshAndReadAsync(provider, time);
        var text = System.Text.Json.JsonSerializer.Serialize(provider.GetHealth());
        Assert.DoesNotContain("secretid", text);
        Assert.DoesNotContain(a, text);
        Assert.Contains(Ring, text);
    }

    /// <summary>The artifact ring and the LLM cipher keep their last good keys when the provider refuses a refresh.</summary>
    [Fact]
    public async Task ArtifactAndLlmConsumers_KeepTheLastGoodRing_WhenARefreshIsRefused()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, new CaptureLoggerProvider().For<PlatformSecretProvider>());
        var a = TestData.NewKey();
        var b = TestData.NewKey();
        store.Put("artifacts/kek-ring", TestData.RingOf("a", 1, Keys(("a", a), ("b", b))));
        store.Put("llm/provider-kek-ring", TestData.RingOf("a", 1, Keys(("a", a), ("b", b))));

        var artifactRing = ArtifactKeyRingRefresher.Build(provider);
        await new ArtifactKeyRingRefresher(artifactRing, provider).StartAsync(default);
        var llmFirst = await provider.GetKeyRingAsync(SecretNames.LlmProviderKekRing);
        using var cipher = new AesGcmProviderKeyCipher(llmFirst.ToByteMap(), llmFirst.ActiveId);
        await new ProviderKeyRingRefresher(cipher, provider).StartAsync(default);

        // An unannounced drop of "a" with the active id switched to a brand new key, no generation increase.
        var attacker = TestData.RingOf("c", 1, Keys(("c", TestData.NewKey())));
        store.Put("artifacts/kek-ring", attacker);
        store.Put("llm/provider-kek-ring", attacker);
        time.Advance(TimeSpan.FromMinutes(6));
        await provider.RefreshAsync();

        Assert.Equal("a", artifactRing.ActiveKekId);
        Assert.Equal("a", cipher.KekId);
        Assert.All(provider.GetHealth().Where(i => i.Name is "artifacts/kek-ring" or "llm/provider-kek-ring"), i => Assert.Equal(SecretHealthState.RefusedRefresh, i.State));
    }
}

/// <summary>The VS-15 rotation procedure, step by step, in process on the manual clock.</summary>
public sealed class RotationProcedureTests
{
    private static Dictionary<string, string?> Keys(params (string Id, string Key)[] keys) => keys.ToDictionary(k => k.Id, k => (string?)k.Key);

    private static void Tick(ManualTime time) => time.Advance(TimeSpan.FromMinutes(6));

    private static bool Valid(TokenValidationParameters parameters, string token)
    {
        try
        {
            new JwtSecurityTokenHandler { MapInboundClaims = false }.ValidateToken(token, parameters, out _);
            return true;
        }
        catch (SecurityTokenException)
        {
            return false;
        }
    }

    private static string Hs256(byte[] key, string issuer, string audience) =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(issuer, audience, new[] { new Claim("sub", "u") }, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256)));

    private static string Rs256(string privatePem, string issuer, string audience)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(privatePem);
        var key = new RsaSecurityKey(rsa.ExportParameters(true));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(issuer, audience, new[] { new Claim("sub", "svc") }, DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5),
            new SigningCredentials(key, SecurityAlgorithms.RsaSha256) { CryptoProviderFactory = new CryptoProviderFactory { CacheSignatureProviders = false } }));
    }

    /// <summary>Artifact KEK ring: each procedure step in order; ciphertext of either listed key decrypts at every step; a removed key does not.</summary>
    [Fact]
    public async Task ArtifactKekRing_ProcedureStepsInOrder()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, NullLogger<PlatformSecretProvider>.Instance);
        string P = TestData.NewKey(), S = TestData.NewKey();
        store.Put("artifacts/kek-ring", TestData.RingOf("primary", 0, Keys(("primary", P), ("secondary", S))));
        var ring = ArtifactKeyRingRefresher.Build(provider);
        await new ArtifactKeyRingRefresher(ring, provider).StartAsync(default);
        var aad = EnvelopeCrypto.Aad(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid());
        var plain = Encoding.UTF8.GetBytes("artifact bytes");

        EncryptedArtifact By(string id, string key) => EnvelopeCrypto.Encrypt(KeyRing.Create(Keys((id, key)), id), aad, plain);

        bool Reads(EncryptedArtifact c)
        {
            try
            {
                return EnvelopeCrypto.Decrypt(ring, aad, c.Crypto, c.Ciphertext).SequenceEqual(plain);
            }
            catch (Exception)
            {
                return false;
            }
        }

        var byPrimary = By("primary", P);
        var bySecondary = By("secondary", S);
        Assert.True(Reads(byPrimary) && Reads(bySecondary));

        // Step 1: regenerate the secondary (new id; the old one is announced as retired; generation up). The active key is untouched.
        string S2 = TestData.NewKey();
        store.Put("artifacts/kek-ring", TestData.RingOf("primary", 1, Keys(("primary", P), ("secondary2", S2)), new[] { "secondary" }));
        Tick(time);
        await provider.RefreshAsync();
        var bySecondary2 = By("secondary2", S2);
        Assert.Equal("primary", ring.ActiveKekId);
        Assert.True(Reads(byPrimary) && Reads(bySecondary2));
        Assert.False(Reads(bySecondary)); // the removed key is refused

        // Step 2: switch encryption to the new secondary (active id changes, generation up). Both keys still decrypt.
        store.Put("artifacts/kek-ring", TestData.RingOf("secondary2", 2, Keys(("primary", P), ("secondary2", S2))));
        Tick(time);
        await provider.RefreshAsync();
        Assert.Equal("secondary2", ring.ActiveKekId);
        Assert.Equal("secondary2", EnvelopeCrypto.Encrypt(ring, aad, plain).Crypto.KekId);
        Assert.True(Reads(byPrimary) && Reads(bySecondary2));

        // Step 3: after the change window regenerate the old primary.
        string P2 = TestData.NewKey();
        store.Put("artifacts/kek-ring", TestData.RingOf("secondary2", 3, Keys(("primary2", P2), ("secondary2", S2)), new[] { "primary" }));
        Tick(time);
        await provider.RefreshAsync();
        var byPrimary2 = By("primary2", P2);
        Assert.True(Reads(byPrimary2) && Reads(bySecondary2));
        Assert.False(Reads(byPrimary)); // the old primary is gone
        Assert.All(provider.GetHealth(), i => Assert.Equal(SecretHealthState.Ok, i.State));
    }

    /// <summary>The user-token key: the real validation parameters accept a token from either listed key at every step and refuse a removed key.</summary>
    [Fact]
    public async Task UserTokenKey_ProcedureStepsInOrder_WithTheRealValidationParameters()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, NullLogger<PlatformSecretProvider>.Instance);
        string P = TestData.NewKey(), S = TestData.NewKey();
        var initial = TestData.RingOf("primary", 0, Keys(("primary", P), ("secondary", S)));
        store.Put("auth/user-token-signing-key", initial);
        var (parameters, userKeys, serviceKeys) = BuildAuthentication(initial, ServicePair("r1", "r2", out _, out _));
        var refresher = new PlatformKeySetRefresher(provider, userKeys, serviceKeys, NullLogger<PlatformKeySetRefresher>.Instance);
        await refresher.StartAsync(default);
        TokenValidationParameters user = parameters.User;

        bool Accepts(string key) => Valid(user, Hs256(Convert.FromBase64String(key), "u-iss", "u-aud"));

        Assert.True(Accepts(P) && Accepts(S));
        Assert.Equal("primary", userKeys.ActiveKey.KeyId);

        string S2 = TestData.NewKey();
        store.Put("auth/user-token-signing-key", TestData.RingOf("primary", 1, Keys(("primary", P), ("secondary2", S2)), new[] { "secondary" }));
        Tick(time);
        await provider.RefreshAsync();
        Assert.True(Accepts(P) && Accepts(S2));
        Assert.False(Accepts(S));

        store.Put("auth/user-token-signing-key", TestData.RingOf("secondary2", 2, Keys(("primary", P), ("secondary2", S2))));
        Tick(time);
        await provider.RefreshAsync();
        Assert.Equal("secondary2", userKeys.ActiveKey.KeyId);
        Assert.True(Accepts(P) && Accepts(S2));

        string P2 = TestData.NewKey();
        store.Put("auth/user-token-signing-key", TestData.RingOf("secondary2", 3, Keys(("primary2", P2), ("secondary2", S2)), new[] { "primary" }));
        Tick(time);
        await provider.RefreshAsync();
        Assert.True(Accepts(P2) && Accepts(S2));
        Assert.False(Accepts(P));
        Assert.False(Accepts(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)))); // a key that was never listed
        Assert.All(provider.GetHealth().Where(i => i.Name == "auth/user-token-signing-key"), i => Assert.Equal(SecretHealthState.Ok, i.State));

        // A refused refresh (an unannounced drop) leaves the keys in place.
        store.Put("auth/user-token-signing-key", TestData.RingOf("secondary2", 3, Keys(("secondary2", S2))));
        Tick(time);
        await provider.RefreshAsync();
        Assert.True(Accepts(P2) && Accepts(S2));
        Assert.Equal(SecretHealthState.RefusedRefresh, provider.GetHealth().Single(i => i.Name == "auth/user-token-signing-key").State);
    }

    /// <summary>The Runner signing pair: the real Runner issuer signs with the active key and the Platform API accepts both public keys at every step.</summary>
    [Fact]
    public async Task RunnerSigningKeys_ProcedureStepsInOrder_WithTheRealIssuerAndValidationParameters()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, NullLogger<PlatformSecretProvider>.Instance);
        var options = new ServiceAuthOptions();
        var pairs = new Dictionary<string, (string Private, string Public)>
        {
            ["r1"] = TestData.NewRsaPair(),
            ["r2"] = TestData.NewRsaPair(),
        };

        void Publish(string active, int generation, string[] ids, string[]? retired)
        {
            // The public set is published before the private set, so the Platform API can already verify what the Runner will sign with.
            store.Put("service-auth/runner-public-key", SecretPemKeySet.ToJson(ids.ToDictionary(i => i, i => (string?)pairs[i].Public), active, generation, retired));
            store.Put("service-auth/runner-private-key", SecretPemKeySet.ToJson(ids.ToDictionary(i => i, i => (string?)pairs[i].Private), active, generation, retired));
        }

        Publish("r1", 0, new[] { "r1", "r2" }, null);
        var publicText = SecretPemKeySet.ToJson(new[] { "r1", "r2" }.ToDictionary(i => i, i => (string?)pairs[i].Public), "r1");
        var (parameters, userKeys, serviceKeys) = BuildAuthentication(TestData.NewKey(), publicText);
        await new PlatformKeySetRefresher(provider, userKeys, serviceKeys, NullLogger<PlatformKeySetRefresher>.Instance).StartAsync(default);
        var issuer = new ServiceTokenIssuer(Options.Create(options), time, provider);
        var service = parameters.Service;

        bool Accepts(string id) => Valid(service, Rs256(pairs[id].Private, options.Issuer, options.Audience));
        string KidOfIssued() => new JwtSecurityTokenHandler().ReadJwtToken(issuer.Mint(Guid.NewGuid())).Header.Kid;
        bool IssuerTokenValid() => Valid(service, issuer.Mint(Guid.NewGuid()));

        Assert.True(Accepts("r1") && Accepts("r2") && IssuerTokenValid());
        Assert.Equal("r1", KidOfIssued());

        // Step 1: regenerate the secondary.
        pairs["r3"] = TestData.NewRsaPair();
        Publish("r1", 1, new[] { "r1", "r3" }, new[] { "r2" });
        Tick(time);
        await provider.RefreshAsync();
        Assert.True(Accepts("r1") && Accepts("r3") && IssuerTokenValid());
        Assert.False(Accepts("r2"));

        // Step 2: switch signing to the new secondary.
        Publish("r3", 2, new[] { "r1", "r3" }, null);
        Tick(time);
        await provider.RefreshAsync();
        Assert.Equal("r3", KidOfIssued());
        Assert.True(Accepts("r1") && Accepts("r3") && IssuerTokenValid());

        // Step 3: after the change window regenerate the old primary.
        pairs["r4"] = TestData.NewRsaPair();
        Publish("r3", 3, new[] { "r4", "r3" }, new[] { "r1" });
        Tick(time);
        await provider.RefreshAsync();
        Assert.True(Accepts("r4") && Accepts("r3") && IssuerTokenValid());
        Assert.False(Accepts("r1"));
        Assert.All(provider.GetHealth(), i => Assert.Equal(SecretHealthState.Ok, i.State));

        // An unannounced drop of a public key is refused: the last good set keeps verifying and the status says so.
        store.Put("service-auth/runner-public-key", SecretPemKeySet.ToJson(new Dictionary<string, string?> { ["r3"] = pairs["r3"].Public }, "r3", 3));
        Tick(time);
        await provider.RefreshAsync();
        Assert.True(Accepts("r4") && Accepts("r3"));
        Assert.Equal(SecretHealthState.RefusedRefresh, provider.GetHealth().Single(i => i.Name == "service-auth/runner-public-key").State);

        // A service token from a key that was never listed is refused.
        var stranger = TestData.NewRsaPair();
        Assert.False(Valid(service, Rs256(stranger.Private, options.Issuer, options.Audience)));
    }

    /// <summary>A plain single value (the pre-ring form of every key secret) still loads, as the one-key "legacy" set, and is flagged SingleKeyOnly.</summary>
    [Fact]
    public async Task LegacySingleValues_StillLoad_AndAreFlagged()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, NullLogger<PlatformSecretProvider>.Instance);
        var pair = TestData.NewRsaPair();
        store.Put("auth/user-token-signing-key", TestData.NewKey());
        store.Put("service-auth/runner-public-key", pair.Public);
        var user = await provider.GetSigningKeyRingAsync(SecretNames.UserTokenSigningKey);
        var service = await provider.GetPemKeySetAsync(SecretNames.RunnerPublicKey);
        Assert.Single(user.KeyIds);
        Assert.Single(service.KeyIds);
        Assert.All(provider.GetHealth(), i => Assert.Equal("SingleKeyOnly", i.Reason));
    }

    private static string ServicePair(string a, string b, out string privateA, out string privateB)
    {
        var pa = TestData.NewRsaPair();
        var pb = TestData.NewRsaPair();
        privateA = pa.Private;
        privateB = pb.Private;
        return SecretPemKeySet.ToJson(new Dictionary<string, string?> { [a] = pa.Public, [b] = pb.Public }, a);
    }

    private static (AuthParameters Parameters, UserSigningKeys User, ServiceVerificationKeys Service) BuildAuthentication(string userKeyValue, string servicePublicValue)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = "u-iss",
            ["Jwt:Audience"] = "u-aud",
            ["Jwt:SigningKeyBase64"] = userKeyValue,
            ["ServiceAuth:Issuer"] = new ServiceAuthOptions().Issuer,
            ["ServiceAuth:Audience"] = new ServiceAuthOptions().Audience,
            ["ServiceAuth:PublicKeyPem"] = servicePublicValue,
        }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddPlatformAuthentication(config);
        var sp = services.BuildServiceProvider();
        var monitor = sp.GetRequiredService<IOptionsMonitor<JwtBearerOptions>>();
        TokenValidationParameters Real(string scheme)
        {
            var p = monitor.Get(scheme).TokenValidationParameters.Clone();
            p.ValidateLifetime = false; // the manual clock is not the wall clock; signature, issuer, audience and algorithm stay real
            return p;
        }

        return (new AuthParameters(Real(PlatformAuthSchemes.User), Real(PlatformAuthSchemes.Service)), sp.GetRequiredService<UserSigningKeys>(), sp.GetRequiredService<ServiceVerificationKeys>());
    }

    private sealed record AuthParameters(TokenValidationParameters User, TokenValidationParameters Service);
}

/// <summary>Cycle 3 hardening of the VS-08 change policy: unlisted activation, retired-key rules and the generation bound.</summary>
public sealed class KeySetChangePolicyHardeningTests
{
    private static readonly Dictionary<string, string> Material = new();

    private static SecretKeyRing Ring(string active, int generation, string[] ids, string[]? retired = null, string version = "v")
    {
        foreach (var id in ids)
        {
            if (!Material.ContainsKey(id))
            {
                Material[id] = TestData.NewKey();
            }
        }

        var json = TestData.RingOf(active, generation, ids.ToDictionary(i => i, i => (string?)Material[i]), retired);
        return SecretKeyRing.Parse(json, version);
    }

    /// <summary>Scenario 1: a new key added and activated in one write (gen1 {a*,b} to gen2 {a,b,x*}) is refused.</summary>
    [Fact]
    public void AddingAndActivatingANewKeyInOneWrite_IsRefused_AsUnlistedActivation()
    {
        var previous = Ring("a", 1, new[] { "a", "b" });
        var next = Ring("x", 2, new[] { "a", "b", "x" });
        Assert.Equal(KeySetRefusal.UnlistedActivation, KeySetChangePolicy.Evaluate(previous, next));
    }

    /// <summary>Scenario 2: a retired id re-added under a new name and activated at once (gen2 {a,c*} retired [b] to gen3 {a,b2,c} active b2) is refused.</summary>
    [Fact]
    public void ActivatingABrandNewIdAfterARetirement_IsRefused_AsUnlistedActivation()
    {
        var previous = Ring("c", 2, new[] { "a", "c" }, new[] { "b" });
        var next = Ring("b2", 3, new[] { "a", "b2", "c" }, new[] { "b" });
        Assert.Equal(KeySetRefusal.UnlistedActivation, KeySetChangePolicy.Evaluate(previous, next));
    }

    /// <summary>An active id that sits in its own retired list (new or previous) is refused.</summary>
    [Fact]
    public void AnActiveIdInARetiredList_IsRefused()
    {
        var previous = Ring("a", 2, new[] { "a", "b" });
        Assert.Equal(KeySetRefusal.ActiveKeyRetired, KeySetChangePolicy.Evaluate(previous, Ring("a", 3, new[] { "a", "b" }, new[] { "a" })));

        var previousRetired = Ring("a", 2, new[] { "a", "b" }, new[] { "b" });
        Assert.Equal(KeySetRefusal.ActiveKeyRetired, KeySetChangePolicy.Evaluate(previousRetired, Ring("b", 3, new[] { "a", "b" })));
    }

    /// <summary>A retired id that is no longer held and reappears in the key list is refused.</summary>
    [Fact]
    public void ARetiredIdThatComesBack_IsRefused()
    {
        var previous = Ring("a", 2, new[] { "a", "c" }, new[] { "b" });
        var next = Ring("a", 3, new[] { "a", "b", "c" }, new[] { "b" });
        Assert.Equal(KeySetRefusal.RetiredKeyReturned, KeySetChangePolicy.Evaluate(previous, next));
        Assert.Equal(KeySetRefusal.RetiredKeyReturned, KeySetChangePolicy.Evaluate(previous, Ring("a", 3, new[] { "a", "b", "c" })));
    }

    /// <summary>The documented three-step procedure still passes the policy end to end.</summary>
    [Fact]
    public void TheThreeStepProcedure_PassesEveryStep()
    {
        var start = Ring("p", 0, new[] { "p", "s" });
        var step1 = Ring("p", 1, new[] { "p", "s2" }, new[] { "s" });
        var step2 = Ring("s2", 2, new[] { "p", "s2" });
        var step3 = Ring("s2", 3, new[] { "p2", "s2" }, new[] { "p" });
        Assert.Equal(KeySetRefusal.None, KeySetChangePolicy.Evaluate(start, step1));
        Assert.Equal(KeySetRefusal.None, KeySetChangePolicy.Evaluate(step1, step2));
        Assert.Equal(KeySetRefusal.None, KeySetChangePolicy.Evaluate(step2, step3));
    }

    /// <summary>The generation bound: +1000 is allowed, +1001 and values at the top of the integer range are refused.</summary>
    [Fact]
    public void AGenerationJumpAboveTheBound_IsRefused()
    {
        var previous = Ring("a", 5, new[] { "a", "b" });
        Assert.Equal(KeySetRefusal.None, KeySetChangePolicy.Evaluate(previous, Ring("a", 5 + KeySetChangePolicy.MaxGenerationStep, new[] { "a", "b" })));
        Assert.Equal(KeySetRefusal.GenerationOutOfRange, KeySetChangePolicy.Evaluate(previous, Ring("a", 5 + KeySetChangePolicy.MaxGenerationStep + 1, new[] { "a", "b" })));
        Assert.Equal(KeySetRefusal.GenerationOutOfRange, KeySetChangePolicy.Evaluate(previous, Ring("a", int.MaxValue, new[] { "a", "b" })));
        var nearTop = Ring("a", int.MaxValue - 1500, new[] { "a", "b" });
        Assert.Equal(KeySetRefusal.GenerationOutOfRange, KeySetChangePolicy.Evaluate(nearTop, Ring("a", int.MaxValue - 900, new[] { "a", "b" })));
    }
}

/// <summary>Cycle 3: the consumer can veto a set, the refusal flag clears, and an out-of-range write does not block a normal rotation.</summary>
public sealed class ProviderHardeningTests
{
    private static Dictionary<string, string?> Keys(params (string Id, string Key)[] keys) => keys.ToDictionary(k => k.Id, k => (string?)k.Key);

    private static async Task TickAsync(PlatformSecretProvider provider, ManualTime time)
    {
        time.Advance(TimeSpan.FromMinutes(6));
        await provider.RefreshAsync();
    }

    /// <summary>A refresh whose new private PEM the real Runner issuer cannot load is refused: signing continues with the last good key and health says so.</summary>
    [Fact]
    public async Task ABadPemRefresh_KeepsMintingWithTheLastGoodKey_AndHealthShowsRefused()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, NullLogger<PlatformSecretProvider>.Instance);
        var r1 = TestData.NewRsaPair();
        var r2 = TestData.NewRsaPair();
        store.Put("service-auth/runner-private-key", SecretPemKeySet.ToJson(new Dictionary<string, string?> { ["r1"] = r1.Private, ["r2"] = r2.Private }, "r1", 0));
        var issuer = new ServiceTokenIssuer(Options.Create(new ServiceAuthOptions()), time, provider);
        string Kid() => new JwtSecurityTokenHandler().ReadJwtToken(issuer.Mint(Guid.NewGuid())).Header.Kid;
        Assert.Equal("r1", Kid());

        // The new active key looks like PEM but is not a key; a public PEM as the active key is no better.
        const string junk = "-----BEGIN PRIVATE KEY-----\nbm90LWEta2V5\n-----END PRIVATE KEY-----";
        store.Put("service-auth/runner-private-key", SecretPemKeySet.ToJson(new Dictionary<string, string?> { ["r1"] = r1.Private, ["r3"] = junk }, "r1", 1, new[] { "r2" }));
        await TickAsync(provider, time);
        Assert.Equal("r1", Kid());
        var health = Assert.Single(provider.GetHealth(), i => i.Name == "service-auth/runner-private-key");
        Assert.Equal((SecretHealthState.RefusedRefresh, "InvalidRing"), (health.State, health.Reason));

        store.Put("service-auth/runner-private-key", SecretPemKeySet.ToJson(new Dictionary<string, string?> { ["r1"] = r1.Private, ["r3"] = r2.Public }, "r1", 2, new[] { "r2" }));
        await TickAsync(provider, time);
        Assert.Equal("r1", Kid());
        Assert.Equal(SecretHealthState.RefusedRefresh, provider.GetHealth().Single(i => i.Name == "service-auth/runner-private-key").State);
    }

    /// <summary>The issuer itself keeps its last good key when a new active PEM fails to import (a provider without a validator).</summary>
    [Fact]
    public async Task TheIssuer_KeepsItsLastGoodKey_WhenANewActivePemFailsToImport()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, NullLogger<PlatformSecretProvider>.Instance);
        var r1 = TestData.NewRsaPair();
        const string junk = "-----BEGIN PRIVATE KEY-----\nbm90LWEta2V5\n-----END PRIVATE KEY-----";
        store.Put("service-auth/runner-private-key", SecretPemKeySet.ToJson(new Dictionary<string, string?> { ["r1"] = r1.Private, ["r2"] = TestData.NewRsaPair().Private }, "r1", 0));
        var issuer = new ServiceTokenIssuer(Options.Create(new ServiceAuthOptions()), time, new ValidatorFreeProvider(provider));
        string Kid() => new JwtSecurityTokenHandler().ReadJwtToken(issuer.Mint(Guid.NewGuid())).Header.Kid;
        Assert.Equal("r1", Kid());

        // Without the consumer veto the provider accepts a well formed set (step 1: the junk key is added, announced steps follow the procedure).
        store.Put("service-auth/runner-private-key", SecretPemKeySet.ToJson(new Dictionary<string, string?> { ["r1"] = r1.Private, ["r3"] = junk }, "r1", 1, new[] { "r2" }));
        await TickAsync(provider, time);
        Assert.Equal("r1", Kid());

        // Step 2 makes the junk key active; the issuer must still not drop its working key.
        store.Put("service-auth/runner-private-key", SecretPemKeySet.ToJson(new Dictionary<string, string?> { ["r1"] = r1.Private, ["r3"] = junk }, "r3", 2));
        await TickAsync(provider, time);
        Assert.Equal(SecretHealthState.Ok, provider.GetHealth().Single(i => i.Name == "service-auth/runner-private-key").State);
        Assert.Equal("r1", Kid());
    }

    /// <summary>The Platform API's public-set check refuses a private PEM, junk and a symmetric-looking key in the public set; the last good public set stays.</summary>
    [Fact]
    public async Task APublicSetHoldingAPrivatePemOrJunk_IsRefused_ByTheConsumersCheck()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, NullLogger<PlatformSecretProvider>.Instance);
        var name = new SecretName("service-auth/runner-public-key");
        provider.RegisterKeySetValidator(name, AgentPlatform.PlatformApi.Security.Authentication.ServiceVerificationKeys.CanLoad);
        var r1 = TestData.NewRsaPair();
        var r2 = TestData.NewRsaPair();
        store.Put(name.Value, SecretPemKeySet.ToJson(new Dictionary<string, string?> { ["r1"] = r1.Public, ["r2"] = r2.Public }, "r1", 0));
        var good = await provider.GetPemKeySetAsync(name);

        foreach (var bad in new[] { r2.Private, "-----BEGIN PUBLIC KEY-----\nbm90LWEta2V5\n-----END PUBLIC KEY-----" })
        {
            store.Put(name.Value, SecretPemKeySet.ToJson(new Dictionary<string, string?> { ["r1"] = r1.Public, ["r3"] = bad }, "r1", 1, new[] { "r2" }));
            await TickAsync(provider, time);
            Assert.Same(good, await provider.GetPemKeySetAsync(name));
            var item = Assert.Single(provider.GetHealth(), i => i.Name == name.Value);
            Assert.Equal((SecretHealthState.RefusedRefresh, "InvalidRing"), (item.State, item.Reason));
        }
    }

    /// <summary>The refusal flag clears when the vault returns to the accepted version.</summary>
    [Fact]
    public async Task RefusedRefresh_Clears_WhenTheVaultReturnsToTheAcceptedVersion()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, NullLogger<PlatformSecretProvider>.Instance);
        var name = new SecretName("ring/x");
        var (a, b) = (TestData.NewKey(), TestData.NewKey());
        store.Put(name.Value, TestData.RingOf("a", 1, Keys(("a", a), ("b", b))));
        var good = await provider.GetKeyRingAsync(name);

        store.Put(name.Value, TestData.RingOf("a", 1, Keys(("a", a)))); // unannounced drop
        await TickAsync(provider, time);
        Assert.Equal(SecretHealthState.RefusedRefresh, provider.GetHealth().Single(i => i.Name == name.Value).State);

        store.DropLatest(name.Value); // the operator removes the bad write
        await TickAsync(provider, time);
        Assert.Equal(SecretHealthState.Ok, provider.GetHealth().Single(i => i.Name == name.Value).State);
        Assert.Same(good, await provider.GetKeyRingAsync(name));
    }

    /// <summary>The refusal flag clears when a valid newer version is accepted.</summary>
    [Fact]
    public async Task RefusedRefresh_Clears_WhenAValidNewerVersionIsAccepted()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, NullLogger<PlatformSecretProvider>.Instance);
        var name = new SecretName("ring/x");
        var (a, b) = (TestData.NewKey(), TestData.NewKey());
        store.Put(name.Value, TestData.RingOf("a", 1, Keys(("a", a), ("b", b))));
        await provider.GetKeyRingAsync(name);

        store.Put(name.Value, "{not a ring}");
        await TickAsync(provider, time);
        Assert.Equal(SecretHealthState.RefusedRefresh, provider.GetHealth().Single(i => i.Name == name.Value).State);

        var b2 = TestData.NewKey();
        store.Put(name.Value, TestData.RingOf("a", 2, Keys(("a", a), ("b2", b2)), new[] { "b" }));
        await TickAsync(provider, time);
        Assert.Equal(SecretHealthState.Ok, provider.GetHealth().Single(i => i.Name == name.Value).State);
        Assert.Equal(2, (await provider.GetKeyRingAsync(name)).Generation);
    }

    /// <summary>A generation jump above the bound is refused (GenerationOutOfRange); a normal rotation afterwards still succeeds.</summary>
    [Fact]
    public async Task AnOutOfRangeGeneration_IsRefused_AndANormalRotationStillSucceeds()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, NullLogger<PlatformSecretProvider>.Instance);
        var name = new SecretName("ring/x");
        var (a, b) = (TestData.NewKey(), TestData.NewKey());
        store.Put(name.Value, TestData.RingOf("a", 1, Keys(("a", a), ("b", b))));
        await provider.GetKeyRingAsync(name);

        store.Put(name.Value, TestData.RingOf("a", int.MaxValue, Keys(("a", a), ("b", b))));
        await TickAsync(provider, time);
        var item = provider.GetHealth().Single(i => i.Name == name.Value);
        Assert.Equal((SecretHealthState.RefusedRefresh, "GenerationOutOfRange"), (item.State, item.Reason));
        Assert.Equal(1, (await provider.GetKeyRingAsync(name)).Generation);

        var b2 = TestData.NewKey();
        store.Put(name.Value, TestData.RingOf("a", 2, Keys(("a", a), ("b2", b2)), new[] { "b" }));
        await TickAsync(provider, time);
        Assert.Equal(SecretHealthState.Ok, provider.GetHealth().Single(i => i.Name == name.Value).State);
        Assert.Equal(2, (await provider.GetKeyRingAsync(name)).Generation);
    }

    /// <summary>Wraps a provider and ignores validator registration, to show the issuer's own fallback.</summary>
    private sealed class ValidatorFreeProvider : IPlatformSecretProvider
    {
        private readonly IPlatformSecretProvider _inner;

        public ValidatorFreeProvider(IPlatformSecretProvider inner) => _inner = inner;

        public event Action<SecretRotatedEventArgs>? Rotated
        {
            add => _inner.Rotated += value;
            remove => _inner.Rotated -= value;
        }

        public Task<SecretValue> GetAsync(SecretName name, CancellationToken ct = default) => _inner.GetAsync(name, ct);

        public Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct = default) => _inner.GetVersionAsync(name, version, ct);

        public Task<SecretKeyRing> GetKeyRingAsync(SecretName name, CancellationToken ct = default) => _inner.GetKeyRingAsync(name, ct);

        public Task<SecretKeyRing> GetSigningKeyRingAsync(SecretName name, CancellationToken ct = default) => _inner.GetSigningKeyRingAsync(name, ct);

        public Task<SecretPemKeySet> GetPemKeySetAsync(SecretName name, CancellationToken ct = default) => _inner.GetPemKeySetAsync(name, ct);

        public void RegisterKeySetValidator(SecretName name, Func<IVersionedKeySet, bool> validator)
        {
        }

        public Task RefreshAsync(CancellationToken ct = default) => _inner.RefreshAsync(ct);

        public Task WarmUpAsync(IEnumerable<SecretName> names, CancellationToken ct = default) => _inner.WarmUpAsync(names, ct);
    }
}
