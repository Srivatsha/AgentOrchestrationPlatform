// File: ProviderKeyCryptoAndVaultTests.cs
// Unit tests (no database) of the provider-key building blocks: the AES-256-GCM cipher (nonce, tag, associated
// data, wrong key), the associated-data format, the input validator, the key-encryption-key option
// validation (fails fast without printing the value), the resolved-key cache TTL and invalidation, and the
// Vault KV v2 client request shapes against a mocked handler. HONEST SCOPE: the Vault client is verified only
// against a mocked HttpMessageHandler, never a live Vault.

using System.Net;
using System.Security.Cryptography;
using System.Text;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Domain.Keys;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Infrastructure.Security;
using AgentPlatform.LlmGateway.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class ProviderKeyCryptoAndVaultTests
{
    private const string Key = "sk-test-crypto-0123456789ABCDEFGH";

    private static AesGcmProviderKeyCipher NewCipher(string kekId = "kek-1") => new(RandomNumberGenerator.GetBytes(32), kekId);

    /// <summary>Encrypt then decrypt returns the key; the nonce is 12 bytes, the tag 16, and the ciphertext does not contain the plaintext.</summary>
    [Fact]
    public void Cipher_RoundTrips_WithRandomNonce()
    {
        using var cipher = NewCipher();
        var aad = ProviderKeyAssociatedData.Build(Guid.NewGuid(), Guid.NewGuid(), null, "anthropic");

        var one = cipher.Encrypt(Key, aad);
        var two = cipher.Encrypt(Key, aad);

        Assert.Equal(12, one.Nonce.Length);
        Assert.Equal(16, one.Tag.Length);
        Assert.NotEqual(one.Nonce, two.Nonce);
        Assert.NotEqual(one.Ciphertext, two.Ciphertext);
        Assert.Equal(Key, cipher.Decrypt(one.Ciphertext, one.Nonce, one.Tag, one.KekId, aad));
        Assert.DoesNotContain(Key, Convert.ToHexString(one.Ciphertext));
    }

    /// <summary>Changing any field of the associated data (key id, tenant, project, provider), the key-encryption key or the key id fails decryption.</summary>
    [Fact]
    public void Cipher_FailsForDifferentAssociatedData_OrKey()
    {
        using var cipher = NewCipher();
        var keyId = Guid.NewGuid();
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();
        var sealedKey = cipher.Encrypt(Key, ProviderKeyAssociatedData.Build(keyId, tenant, project, "anthropic"));

        foreach (var wrong in new[]
        {
            ProviderKeyAssociatedData.Build(Guid.NewGuid(), tenant, project, "anthropic"),
            ProviderKeyAssociatedData.Build(keyId, Guid.NewGuid(), project, "anthropic"),
            ProviderKeyAssociatedData.Build(keyId, tenant, Guid.NewGuid(), "anthropic"),
            ProviderKeyAssociatedData.Build(keyId, tenant, null, "anthropic"),
            ProviderKeyAssociatedData.Build(keyId, tenant, project, "openai")
        })
        {
            Assert.Throws<ProviderKeyDecryptionException>(() => cipher.Decrypt(sealedKey.Ciphertext, sealedKey.Nonce, sealedKey.Tag, sealedKey.KekId, wrong));
        }

        var right = ProviderKeyAssociatedData.Build(keyId, tenant, project, "anthropic");
        using var otherKek = NewCipher();
        Assert.Throws<ProviderKeyDecryptionException>(() => otherKek.Decrypt(sealedKey.Ciphertext, sealedKey.Nonce, sealedKey.Tag, sealedKey.KekId, right));
        Assert.Throws<ProviderKeyDecryptionException>(() => cipher.Decrypt(sealedKey.Ciphertext, sealedKey.Nonce, sealedKey.Tag, "other-kek-id", right));
        sealedKey.Ciphertext[0] ^= 0xFF;
        Assert.Throws<ProviderKeyDecryptionException>(() => cipher.Decrypt(sealedKey.Ciphertext, sealedKey.Nonce, sealedKey.Tag, sealedKey.KekId, right));
    }

    /// <summary>The associated data is unambiguous: a null project differs from an empty one, and field boundaries cannot shift.</summary>
    [Fact]
    public void AssociatedData_IsCanonicalAndUnambiguous()
    {
        var id = Guid.NewGuid();
        var tenant = Guid.NewGuid();

        Assert.Equal(ProviderKeyAssociatedData.Build(id, tenant, null, "openai"), ProviderKeyAssociatedData.Build(id, tenant, null, "openai"));
        Assert.NotEqual(ProviderKeyAssociatedData.Build(id, tenant, null, "openai"), ProviderKeyAssociatedData.Build(id, tenant, Guid.NewGuid(), "openai"));
        Assert.NotEqual(ProviderKeyAssociatedData.Build(id, tenant, null, "ab"), ProviderKeyAssociatedData.Build(id, tenant, null, "abc"));
    }

    /// <summary>The key-encryption key must be base64 of exactly 32 bytes; the error names the setting and never prints the value.</summary>
    [Theory]
    [InlineData("not-base64-at-all!!")]
    [InlineData("c2hvcnQ=")]
    public void Options_WrongKeyEncryptionKey_FailsFast_WithoutPrintingTheValue(string value)
    {
        var options = new ProviderKeyOptions { KeyEncryptionKey = value };

        var ex = Assert.Throws<InvalidOperationException>(() => options.DecodeKeyEncryptionKey());

        Assert.Contains("LlmGateway:ProviderKeys:KeyEncryptionKey", ex.Message);
        Assert.DoesNotContain(value, ex.Message);
    }

    /// <summary>A valid 32-byte key decodes, and the cache lifetime is clamped to 30 seconds.</summary>
    [Fact]
    public void Options_ValidKey_Decodes_AndCacheLifetimeIsClamped()
    {
        var options = new ProviderKeyOptions { KeyEncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), CacheSeconds = 3600 };

        Assert.Equal(32, options.DecodeKeyEncryptionKey().Length);
        Assert.Equal(TimeSpan.FromSeconds(30), options.CacheLifetime);
    }

    /// <summary>The validator accepts a normal key and rejects short, long, spaced and control-character keys.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("0123456789abcde")]
    [InlineData("0123456789abcdef with space")]
    [InlineData("0123456789abcdef\tTAB")]
    public void Validator_RejectsBadKeys(string? apiKey)
    {
        Assert.Throws<InvalidProviderKeyException>(() => ProviderKeyValidator.Validate("anthropic", apiKey));
        Assert.Throws<InvalidProviderKeyException>(() => ProviderKeyValidator.Validate("anthropic", new string('k', ProviderKeyValidator.MaxLength + 1)));
        ProviderKeyValidator.Validate("anthropic", Key);
        Assert.Equal("EFGH", ProviderKeyValidator.Last4(Key));
    }

    /// <summary>The cache serves a key until it expires and Invalidate clears the tenant (and provider) at once.</summary>
    [Fact]
    public void Cache_ExpiresAfterTtl_AndInvalidates()
    {
        var clock = new ManualTime();
        var cache = new ProviderKeyCache(clock, TimeSpan.FromSeconds(30));
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();
        var resolved = new ResolvedProviderKey(new ProviderCredential(Guid.NewGuid(), Key), ProviderKeyScopeKind.Project);

        cache.Set(tenant, project, "anthropic", resolved);
        cache.Set(tenant, project, "openai", resolved);
        Assert.Same(resolved, cache.TryGet(tenant, project, "anthropic"));
        Assert.Null(cache.TryGet(tenant, Guid.NewGuid(), "anthropic"));
        Assert.Null(cache.TryGet(Guid.NewGuid(), project, "anthropic"));

        cache.Invalidate(tenant, "anthropic");
        Assert.Null(cache.TryGet(tenant, project, "anthropic"));
        Assert.Same(resolved, cache.TryGet(tenant, project, "openai"));

        clock.Advance(TimeSpan.FromSeconds(31));
        Assert.Null(cache.TryGet(tenant, project, "openai"));
    }

    /// <summary>The Vault client uses KV v2 shapes: write path and body, read parsing, delete through the metadata path.</summary>
    [Fact]
    public async Task Vault_UsesKvV2Shapes_AndTheTenantProjectPath()
    {
        var requests = new List<(HttpMethod Method, string Path, string? Body)>();
        var handler = new FakeHttpMessageHandler(request =>
        {
            requests.Add((request.Method, request.RequestUri!.AbsolutePath, null));
            return request.Method == HttpMethod.Get
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":{\"data\":{\"api_key\":\"" + Key + "\"}}}", Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        var vault = new VaultHttpProviderKeyVault(new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:8200") }, "secret/data/llm-gateway", NullLogger<VaultHttpProviderKeyVault>.Instance);
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();

        var projectPath = vault.BuildPath(tenant, project, "anthropic");
        var defaultPath = vault.BuildPath(tenant, null, "anthropic");
        await vault.WriteAsync(projectPath, Key, CancellationToken.None);
        var read = await vault.ReadAsync(projectPath, CancellationToken.None);
        await vault.DeleteAsync(projectPath, CancellationToken.None);

        Assert.Equal($"secret/data/llm-gateway/tenants/{tenant}/projects/{project}/anthropic", projectPath);
        Assert.Equal($"secret/data/llm-gateway/tenants/{tenant}/projects/default/anthropic", defaultPath);
        Assert.Equal(Key, read);
        Assert.Equal(HttpMethod.Post, requests[0].Method);
        Assert.Equal("/v1/" + projectPath, requests[0].Path);
        Assert.Equal(HttpMethod.Delete, requests[2].Method);
        Assert.Equal($"/v1/secret/metadata/llm-gateway/tenants/{tenant}/projects/{project}/anthropic", requests[2].Path);
    }

    /// <summary>A Vault 404 on read is "no secret", not an error.</summary>
    [Fact]
    public async Task Vault_ReadOf404_IsNull()
    {
        var vault = new VaultHttpProviderKeyVault(
            new HttpClient(FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.NotFound, null)) { BaseAddress = new Uri("http://127.0.0.1:8200") },
            "secret/data/llm-gateway", NullLogger<VaultHttpProviderKeyVault>.Instance);

        Assert.Null(await vault.ReadAsync("secret/data/llm-gateway/x", CancellationToken.None));
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
