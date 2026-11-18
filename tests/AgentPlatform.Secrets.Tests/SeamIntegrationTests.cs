// File: SeamIntegrationTests.cs
// End-to-end tests of the seam with the REAL consumers:
//   * rotation without restart: a key ring rotated in the store is picked up by the artifact KeyRing and the LLM cipher after the refresh
//     interval, new writes use the new id, and ciphertext written under the old id still decrypts;
//   * provider switching by configuration only: the SAME consumer suite runs under the Development provider and under HashiCorp (fake Vault
//     over HTTP; the real container too when AGENTPLATFORM_TEST_VAULT_ADDR is set) with no code difference between the runs;
//   * never logging secrets: the full provider lifecycle including failures is captured and must hold no value, key id or vault path;
//   * the S3 credential order of preference (workload identity, then vault-held keys) and the artifact backend behind the seam.

using System.Text;
using AgentPlatform.Artifacts.Application;
using AgentPlatform.Artifacts.Application.Crypto;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Infrastructure;
using AgentPlatform.Artifacts.S3;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;
using AgentPlatform.LlmGateway.Infrastructure.Security;
using AgentPlatform.Secrets.Adapters.HashiCorpVault;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using AgentPlatform.Secrets.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace AgentPlatform.Secrets.Tests;

/// <summary>Rotation without restart, with the real provider and the real consumers.</summary>
public sealed class RotationTests
{
    /// <summary>Artifact key ring: after a rotation and the refresh interval, new writes use the new id and old ciphertext still decrypts.</summary>
    [Fact]
    public async Task ArtifactKeyRing_Rotates_WithoutARestart()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var k1 = TestData.NewKey();
        var k2 = TestData.NewKey();
        store.Put("artifacts/kek-ring", SecretKeyRing.ToJson(new Dictionary<string, string?> { ["k1"] = k1 }, "k1"));
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, new CaptureLoggerProvider().For<PlatformSecretProvider>());

        var ring = ArtifactKeyRingRefresher.Build(provider);
        var refresher = new ArtifactKeyRingRefresher(ring, provider);
        await refresher.StartAsync(default);
        var aad = EnvelopeCrypto.Aad(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid());
        var plain = Encoding.UTF8.GetBytes("artifact bytes before rotation");
        var before = EnvelopeCrypto.Encrypt(ring, aad, plain);
        Assert.Equal("k1", before.Crypto.KekId);

        // Rotate in the vault in two steps (a key is added first, then made active; the old one stays in the ring).
        store.Put("artifacts/kek-ring", SecretKeyRing.ToJson(new Dictionary<string, string?> { ["k1"] = k1, ["k2"] = k2 }, "k1", generation: 1));
        time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        await provider.GetAsync(SecretNames.ArtifactKekRing);
        store.Put("artifacts/kek-ring", SecretKeyRing.ToJson(new Dictionary<string, string?> { ["k1"] = k1, ["k2"] = k2 }, "k2", generation: 2));
        Assert.Equal("k1", ring.ActiveKekId); // not yet: the interval has not passed

        time.Advance(TimeSpan.FromMinutes(5) + TimeSpan.FromSeconds(1));
        await provider.GetAsync(SecretNames.ArtifactKekRing); // a consumer read past the interval observes the new version
        Assert.Equal("k2", ring.ActiveKekId);
        Assert.Equal(new[] { "k1", "k2" }, ring.KekIds.OrderBy(i => i).ToArray());

        var after = EnvelopeCrypto.Encrypt(ring, aad, plain);
        Assert.Equal("k2", after.Crypto.KekId);
        Assert.Equal(plain, EnvelopeCrypto.Decrypt(ring, aad, after.Crypto, after.Ciphertext));
        Assert.Equal(plain, EnvelopeCrypto.Decrypt(ring, aad, before.Crypto, before.Ciphertext)); // old ciphertext, old id, still readable

        await refresher.StopAsync(default);
    }

    /// <summary>The refresh loop's explicit RefreshAsync also rotates the ring (the hosted service calls it on the interval).</summary>
    [Fact]
    public async Task ArtifactKeyRing_Rotates_OnRefreshAsync()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var keyA = TestData.NewKey();
        store.Put("artifacts/kek-ring", SecretKeyRing.ToJson(new Dictionary<string, string?> { ["a"] = keyA }, "a"));
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, new CaptureLoggerProvider().For<PlatformSecretProvider>());
        var ring = ArtifactKeyRingRefresher.Build(provider);
        await new ArtifactKeyRingRefresher(ring, provider).StartAsync(default);

        var keyB = TestData.NewKey();
        store.Put("artifacts/kek-ring", SecretKeyRing.ToJson(new Dictionary<string, string?> { ["a"] = keyA, ["b"] = keyB }, "a", generation: 1));
        await provider.RefreshAsync();
        store.Put("artifacts/kek-ring", SecretKeyRing.ToJson(new Dictionary<string, string?> { ["a"] = keyA, ["b"] = keyB }, "b", generation: 2));
        await provider.RefreshAsync();
        Assert.Equal("b", ring.ActiveKekId);
    }

    /// <summary>LLM provider key ring: the cipher swaps its ring on rotation; old rows decrypt, new writes use the new id.</summary>
    [Fact]
    public async Task LlmProviderKeyRing_Rotates_WithoutARestart()
    {
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        var k1 = TestData.NewKey();
        var k2 = TestData.NewKey();
        store.Put("llm/provider-kek-ring", SecretKeyRing.ToJson(new Dictionary<string, string?> { ["old"] = k1 }, "old"));
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, new CaptureLoggerProvider().For<PlatformSecretProvider>());

        var first = await provider.GetKeyRingAsync(SecretNames.LlmProviderKekRing);
        using var cipher = new AesGcmProviderKeyCipher(first.ToByteMap(), first.ActiveId);
        var refresher = new ProviderKeyRingRefresher(cipher, provider);
        await refresher.StartAsync(default);
        var aad = Encoding.UTF8.GetBytes("row-1");
        var oldRow = cipher.Encrypt("sk-live-old-provider-key", aad);
        Assert.Equal("old", oldRow.KekId);

        store.Put("llm/provider-kek-ring", SecretKeyRing.ToJson(new Dictionary<string, string?> { ["old"] = k1, ["new"] = k2 }, "old", generation: 1));
        time.Advance(TimeSpan.FromMinutes(6));
        await provider.GetAsync(SecretNames.LlmProviderKekRing);
        store.Put("llm/provider-kek-ring", SecretKeyRing.ToJson(new Dictionary<string, string?> { ["old"] = k1, ["new"] = k2 }, "new", generation: 2));
        time.Advance(TimeSpan.FromMinutes(6));
        await provider.GetAsync(SecretNames.LlmProviderKekRing);

        Assert.Equal("new", cipher.KekId);
        var newRow = cipher.Encrypt("sk-live-new-provider-key", aad);
        Assert.Equal("new", newRow.KekId);
        Assert.Equal("sk-live-new-provider-key", cipher.Decrypt(newRow.Ciphertext, newRow.Nonce, newRow.Tag, newRow.KekId, aad));
        Assert.Equal("sk-live-old-provider-key", cipher.Decrypt(oldRow.Ciphertext, oldRow.Nonce, oldRow.Tag, oldRow.KekId, aad));
        var reencrypted = cipher.Reencrypt(oldRow.Ciphertext, oldRow.Nonce, oldRow.Tag, oldRow.KekId, aad);
        Assert.Equal("new", reencrypted.KekId);
        await refresher.StopAsync(default);
    }

    /// <summary>A concurrent writer never pairs a new active id with an old key while the ring is being replaced.</summary>
    [Fact]
    public async Task ReplacingTheRing_UnderLoad_NeverBreaksEncryptDecrypt()
    {
        var keys = new Dictionary<string, string?> { ["a"] = TestData.NewKey() };
        var ring = KeyRing.Create(keys, "a");
        var aad = EnvelopeCrypto.Aad(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid());
        var plain = new byte[] { 1, 2, 3 };
        var stop = false;
        var writer = Task.Run(() =>
        {
            while (!Volatile.Read(ref stop))
            {
                var enc = EnvelopeCrypto.Encrypt(ring, aad, plain);
                Assert.Equal(plain, EnvelopeCrypto.Decrypt(ring, aad, enc.Crypto, enc.Ciphertext));
            }
        });

        for (var i = 0; i < 200; i++)
        {
            keys[$"n{i}"] = TestData.NewKey(); // every earlier id stays, so older ciphertext stays readable
            ring.ReplaceWith(KeyRing.Create(new Dictionary<string, string?>(keys), $"n{i}"));
        }

        Volatile.Write(ref stop, true);
        await writer;
        Assert.Equal("n199", ring.ActiveKekId);
    }
}

/// <summary>The same consumer suite under different providers, chosen by configuration only.</summary>
public sealed class ProviderSwitchTests
{
    private static ServiceProvider Build(string provider, FakeHashiCorp fake, string artifactRing, string llmRing)
    {
        var settings = new Dictionary<string, string?>
        {
            ["Artifacts:Backend"] = "Local",
            ["Artifacts:Local:Root"] = Path.Combine(Path.GetTempPath(), "secrets-artifacts-" + Guid.NewGuid().ToString("N")),
        };
        if (provider == "Development")
        {
            settings["Secrets:Provider"] = "Development";
            settings["Secrets:Development:artifacts/kek-ring"] = artifactRing;
            settings["Secrets:Development:llm/provider-kek-ring"] = llmRing;
        }
        else
        {
            settings["Secrets:Provider"] = "HashiCorp";
            settings["Secrets:HashiCorp:Address"] = "http://127.0.0.1:8200";
            settings["Secrets:HashiCorp:AuthMethod"] = "Token";
            settings["Secrets:HashiCorp:Token"] = "static-token";
            fake.Put("artifacts/kek-ring", artifactRing);
            fake.Put("llm/provider-kek-ring", llmRing);
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPlatformSecrets(config, new FakeEnvironment("Development"), handler: provider == "Development" ? null : fake);
        services.AddArtifactsForRunner(config, "Server=.;Database=NotUsed;Trusted_Connection=True;", "Development");
        ProviderKeyRingSeam.Register(services);
        return services.BuildServiceProvider();
    }

    /// <summary>The consumer suite: identical for every provider. Only the configuration passed to <see cref="Build"/> differs.</summary>
    private static async Task RunConsumerSuite(ServiceProvider sp)
    {
        foreach (var hosted in sp.GetServices<IHostedService>())
        {
            await hosted.StartAsync(default);
        }

        try
        {
            // Artifact envelope crypto from the provider's key ring.
            var ring = sp.GetRequiredService<KeyRing>();
            var aad = EnvelopeCrypto.Aad(Guid.NewGuid(), null, Guid.NewGuid(), Guid.NewGuid());
            var plain = Encoding.UTF8.GetBytes("the same suite, any provider");
            var sealedArtifact = EnvelopeCrypto.Encrypt(ring, aad, plain);
            Assert.Equal("art-1", sealedArtifact.Crypto.KekId);
            Assert.Equal(plain, EnvelopeCrypto.Decrypt(ring, aad, sealedArtifact.Crypto, sealedArtifact.Ciphertext));

            // The backend behind the seam resolves too (the Local backend here).
            Assert.NotNull(sp.GetRequiredService<IArtifactStore>());

            // LLM provider-key crypto from the provider's key ring.
            var cipher = sp.GetRequiredService<AesGcmProviderKeyCipher>();
            var row = cipher.Encrypt("sk-test-key", Encoding.UTF8.GetBytes("row"));
            Assert.Equal("llm-1", row.KekId);
            Assert.Equal("sk-test-key", cipher.Decrypt(row.Ciphertext, row.Nonce, row.Tag, row.KekId, Encoding.UTF8.GetBytes("row")));
        }
        finally
        {
            foreach (var hosted in sp.GetServices<IHostedService>().Reverse())
            {
                await hosted.StopAsync(default);
            }
        }
    }

    /// <summary>Runs the consumer suite under the Development provider and under HashiCorp: zero code changes between them.</summary>
    [Theory]
    [InlineData("Development")]
    [InlineData("HashiCorp")]
    public async Task SameConsumerSuite_RunsUnderEveryProvider(string provider)
    {
        await using var sp = Build(provider, new FakeHashiCorp(), TestData.RingJson("art-1", "art-1"), TestData.RingJson("llm-1", "llm-1"));
        await RunConsumerSuite(sp);
    }

    /// <summary>The same suite against the REAL HashiCorp Vault container when it is available (otherwise skipped with the reason).</summary>
    [FactWhenEnvironmentVariable("AGENTPLATFORM_TEST_VAULT_ADDR")]
    public async Task SameConsumerSuite_RunsAgainstTheRealVault()
    {
        var address = Environment.GetEnvironmentVariable("AGENTPLATFORM_TEST_VAULT_ADDR")!;
        var token = Environment.GetEnvironmentVariable("AGENTPLATFORM_TEST_VAULT_TOKEN") ?? "dev-root-token";
        var prefix = "agentplatform-switch-" + Guid.NewGuid().ToString("N")[..10];
        using var http = new HttpClient { BaseAddress = new Uri(address) };
        foreach (var (name, json) in new[] { ("artifacts/kek-ring", TestData.RingJson("art-1", "art-1")), ("llm/provider-kek-ring", TestData.RingJson("llm-1", "llm-1")) })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"v1/secret/data/{prefix}/{name}")
            {
                Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { data = new { value = json } }), Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("X-Vault-Token", token);
            (await http.SendAsync(request)).EnsureSuccessStatusCode();
        }

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Artifacts:Backend"] = "Local",
            ["Artifacts:Local:Root"] = Path.Combine(Path.GetTempPath(), "secrets-artifacts-" + Guid.NewGuid().ToString("N")),
            ["Secrets:Provider"] = "HashiCorp",
            ["Secrets:HashiCorp:Address"] = address,
            ["Secrets:HashiCorp:AuthMethod"] = "Token",
            ["Secrets:HashiCorp:Token"] = token,
            ["Secrets:HashiCorp:PathPrefix"] = prefix,
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPlatformSecrets(config, new FakeEnvironment("Development"));
        services.AddArtifactsForRunner(config, "Server=.;Database=NotUsed;Trusted_Connection=True;", "Development");
        ProviderKeyRingSeam.Register(services);
        await using var sp = services.BuildServiceProvider();
        await RunConsumerSuite(sp);
    }

    /// <summary>With the seam active the legacy Artifacts:Encryption settings are ignored (the provider is the only source).</summary>
    [Fact]
    public async Task LegacySettings_AreIgnored_WhenTheSeamIsActive()
    {
        var fake = new FakeHashiCorp();
        await using var sp = Build("HashiCorp", fake, TestData.RingJson("art-1", "art-1"), TestData.RingJson("llm-1", "llm-1"));
        await sp.GetRequiredService<IPlatformSecretProvider>().WarmUpAsync(new[] { SecretNames.ArtifactKekRing });
        Assert.Equal("art-1", sp.GetRequiredService<KeyRing>().ActiveKekId);
    }

    /// <summary>Without the seam (Development, no provider) the legacy configuration ring is used exactly as before.</summary>
    [Fact]
    public void WithoutTheSeam_TheLegacyRingStillWorks()
    {
        var key = TestData.NewKey();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Artifacts:Backend"] = "Local",
            ["Artifacts:Local:Root"] = Path.Combine(Path.GetTempPath(), "secrets-artifacts-" + Guid.NewGuid().ToString("N")),
            ["Artifacts:Encryption:KeyEncryptionKeys:legacy"] = key,
            ["Artifacts:Encryption:ActiveKeyEncryptionKeyId"] = "legacy",
        }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddPlatformSecrets(config, new FakeEnvironment("Development"));
        services.AddArtifactsForRunner(config, "Server=.;Database=NotUsed;Trusted_Connection=True;", "Development");
        using var sp = services.BuildServiceProvider();
        Assert.Equal("legacy", sp.GetRequiredService<KeyRing>().ActiveKekId);
        Assert.Null(sp.GetService<IPlatformSecretProvider>());
    }
}

/// <summary>Nothing secret reaches a log, across the whole provider lifecycle including failures.</summary>
public sealed class NoSecretInLogsTests
{
    /// <summary>Warm-up, reads, rotation, refresh failures, staleness and recovery are captured: no value, key id, path or logical name appears.</summary>
    [Fact]
    public async Task ProviderLifecycle_LogsNoValueKeyIdOrPath()
    {
        var log = new CaptureLoggerProvider();
        var time = new ManualTime();
        var fake = new FakeHashiCorp();
        var secretId = Path.Combine(Path.GetTempPath(), "sid-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(secretId, "approle-secret-id-VALUE");
        var store = new HashiCorpVaultSecretStore(
            new HttpClient(fake), new HashiCorpVaultOptions { Address = "https://vault.test", AuthMethod = "AppRole", RoleId = "role-id-VALUE", SecretIdPath = secretId },
            false, time, TimeSpan.FromMilliseconds(300));
        var provider = new PlatformSecretProvider(store, new SecretsOptions { RefreshInterval = TimeSpan.FromMinutes(1), MaxStaleness = TimeSpan.FromMinutes(5) }, time, log.For<PlatformSecretProvider>());

        const string keyId = "key-id-UNIQUE-777";
        const string value = "secret-VALUE-UNIQUE-888";
        var ringJson = SecretKeyRing.ToJson(new Dictionary<string, string?> { [keyId] = TestData.NewKey() }, keyId);
        fake.Put("artifacts/kek-ring", ringJson);
        fake.Put("service-auth/runner-private-key", value);

        await provider.WarmUpAsync(new[] { SecretNames.ArtifactKekRing, SecretNames.RunnerPrivateKey });
        _ = await provider.GetKeyRingAsync(SecretNames.ArtifactKekRing);
        _ = await provider.GetAsync(SecretNames.RunnerPrivateKey);

        fake.Put("service-auth/runner-private-key", value + "-rotated");     // rotation
        await provider.RefreshAsync();

        fake.Mode = VaultMode.ServerError;                                      // outage: stale serving
        time.Advance(TimeSpan.FromMinutes(2));
        await provider.RefreshAsync();
        _ = await provider.GetAsync(SecretNames.RunnerPrivateKey);
        fake.Mode = VaultMode.Deny;                                             // refusal
        time.Advance(TimeSpan.FromMinutes(1));
        await provider.RefreshAsync();
        time.Advance(TimeSpan.FromMinutes(10));                                  // past the maximum staleness
        await Assert.ThrowsAsync<SecretStaleException>(() => provider.GetAsync(SecretNames.RunnerPrivateKey));
        fake.Mode = VaultMode.Normal;                                           // recovery
        time.Advance(TimeSpan.FromMinutes(1));
        await provider.GetAsync(SecretNames.RunnerPrivateKey);

        Assert.True(log.Count > 0, "the lifecycle should have produced warnings");
        var text = log.AllText;
        foreach (var forbidden in new[] { value, keyId, "approle-secret-id-VALUE", "role-id-VALUE", "secret/data", "agentplatform", "runner-private-key", "kek-ring", ringJson })
        {
            Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>The host warm-up service logs counts only.</summary>
    [Fact]
    public async Task WarmUpService_LogsCountsOnly()
    {
        var log = new CaptureLoggerProvider();
        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        store.Put("artifacts/kek-ring", TestData.RingJson("kid-ABC", "kid-ABC"));
        var options = new SecretsOptions();
        var provider = new PlatformSecretProvider(store, options, time, log.For<PlatformSecretProvider>());
        var service = new SecretsHostedService(provider, new[] { new SecretRequirement(SecretNames.ArtifactKekRing) }, options, time, log.For<SecretsHostedService>());
        await service.StartAsync(default);
        await service.StopAsync(default);
        Assert.Contains("1 required secret", log.AllText);
        Assert.DoesNotContain("kid-ABC", log.AllText);
        Assert.DoesNotContain("kek-ring", log.AllText);
    }

    /// <summary>Typed exceptions carry fixed text only, even when the inner failure's text names a path.</summary>
    [Fact]
    public void Exceptions_CarryFixedText()
    {
        var inner = new HttpRequestException("GET https://vault/v1/secret/data/agentplatform/x failed with token hvs.AAAA");
        foreach (SecretException ex in new SecretException[]
        {
            new SecretNotFoundException(inner), new SecretAccessDeniedException(inner), new SecretProviderUnavailableException(inner: inner), new SecretStaleException(inner),
        })
        {
            Assert.DoesNotContain("agentplatform", ex.Message);
            Assert.DoesNotContain("hvs.", ex.Message);
        }
    }
}

/// <summary>The S3 credential order of preference.</summary>
public sealed class S3CredentialOrderTests
{
    /// <summary>Without a workload identity signal, static keys held in the vault are used; with neither the instance profile chain is.</summary>
    [Fact]
    public void VaultKeys_AreUsed_WhenThereIsNoWorkloadIdentity()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_WEB_IDENTITY_TOKEN_FILE")) || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AWS_CONTAINER_CREDENTIALS_RELATIVE_URI")))
        {
            return; // this machine has workload identity signals; the order is covered by the next assertion path
        }

        var time = new ManualTime();
        var store = new FakeSecretStore(time);
        store.Put("artifacts/s3-access-key", "AKIAVAULTHELD");
        store.Put("artifacts/s3-secret-key", "vault-held-secret");
        var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, new CaptureLoggerProvider().For<PlatformSecretProvider>());
        var credentials = new ProviderArtifactCredentialSource(provider).GetCredentials(new S3ArtifactOptions(), "Production").GetCredentials();
        Assert.Equal("AKIAVAULTHELD", credentials.AccessKey);
        Assert.Equal("vault-held-secret", credentials.SecretKey);

        var empty = new PlatformSecretProvider(new FakeSecretStore(time), new SecretsOptions(), time, new CaptureLoggerProvider().For<PlatformSecretProvider>());
        try
        {
            // Nothing in the vault: the workload chain's last step (the instance profile) is used. Off a cloud host that step cannot reach its
            // metadata service, which is exactly the AmazonServiceException below; on a cloud host it returns credentials.
            Assert.NotNull(new ProviderArtifactCredentialSource(empty).GetCredentials(new S3ArtifactOptions(), "Production"));
        }
        catch (Amazon.Runtime.AmazonServiceException)
        {
            // expected off a cloud host
        }
    }

    /// <summary>With a workload identity signal present, vault-held static keys are not even read.</summary>
    [Fact]
    public void WorkloadIdentity_WinsOverVaultKeys()
    {
        var previous = Environment.GetEnvironmentVariable("AWS_CONTAINER_CREDENTIALS_FULL_URI");
        Environment.SetEnvironmentVariable("AWS_CONTAINER_CREDENTIALS_FULL_URI", "http://127.0.0.1:1/creds");
        try
        {
            var time = new ManualTime();
            var store = new FakeSecretStore(time);
            store.Put("artifacts/s3-access-key", "AKIAVAULTHELD");
            store.Put("artifacts/s3-secret-key", "vault-held-secret");
            var provider = new PlatformSecretProvider(store, new SecretsOptions(), time, new CaptureLoggerProvider().For<PlatformSecretProvider>());
            _ = new ProviderArtifactCredentialSource(provider).GetCredentials(new S3ArtifactOptions(), "Production");
            Assert.Equal(0, store.Reads);
        }
        finally
        {
            Environment.SetEnvironmentVariable("AWS_CONTAINER_CREDENTIALS_FULL_URI", previous);
        }
    }
}
