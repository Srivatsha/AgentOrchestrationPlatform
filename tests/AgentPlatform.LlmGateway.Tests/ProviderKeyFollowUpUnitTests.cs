// File: ProviderKeyFollowUpUnitTests.cs
// Unit tests (no database) of the provider-key follow-ups from build-llm-provider-settings that are folded into
// build-opentelemetry:
//   V3  Vault delete rewrites only the FIRST /data/ segment of the path.
//   V2  The structural guard that decides whether an old Vault path may be deleted after a prefix change.
//   V5  The real DI-registered Vault HttpClient never writes the token or the key to a log line or span tag.
//   K1  The key-encryption key ring configuration: valid shapes, and every refusal with a value-free message.
//   K2  The cipher decrypts by the row's key id, encrypts only with the active key, and re-encrypts with the same associated data.
// Every key here is generated at runtime or an obvious fake; nothing sensitive is committed.

using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;

using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Domain.Keys;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Infrastructure.Security;
using AgentPlatform.LlmGateway.Tests.Fakes;
using AgentPlatform.LlmGateway.Tests.Integration;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class ProviderKeyFollowUpUnitTests
{
    /// <summary>Returns a random 32-byte key-encryption key as base64.</summary>
    private static string NewKekBase64() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    // ---------------------------------------------------------------- V3

    /// <summary>V3: with prefix kv/data/app/data/x only the first /data/ becomes /metadata/ on delete.</summary>
    [Fact]
    public async Task V3_Delete_RewritesOnlyTheFirstDataSegment()
    {
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.NoContent, null);
        var vault = new VaultHttpProviderKeyVault(new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:8200") }, "kv/data/app/data/x", NullLogger<VaultHttpProviderKeyVault>.Instance);
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();

        await vault.DeleteAsync(vault.BuildPath(tenant, project, "openai"), CancellationToken.None);

        Assert.Equal(HttpMethod.Delete, handler.LastRequest!.Method);
        Assert.Equal($"/v1/kv/metadata/app/data/x/tenants/{tenant}/projects/{project}/openai", handler.LastRequest.RequestUri!.AbsolutePath);
    }

    /// <summary>V4: a Vault 404 on delete counts as deleted (an idempotent retry), while a 500 still fails.</summary>
    [Fact]
    public async Task V4_Delete_Vault404IsDeleted_Vault500Fails()
    {
        var notFound = new VaultHttpProviderKeyVault(
            new HttpClient(FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.NotFound, null)) { BaseAddress = new Uri("http://127.0.0.1:8200") },
            "secret/data/llm-gateway", NullLogger<VaultHttpProviderKeyVault>.Instance);
        var broken = new VaultHttpProviderKeyVault(
            new HttpClient(FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.InternalServerError, null)) { BaseAddress = new Uri("http://127.0.0.1:8200") },
            "secret/data/llm-gateway", NullLogger<VaultHttpProviderKeyVault>.Instance);

        await notFound.DeleteAsync("secret/data/llm-gateway/tenants/x", CancellationToken.None);
        await Assert.ThrowsAsync<HttpRequestException>(() => broken.DeleteAsync("secret/data/llm-gateway/tenants/x", CancellationToken.None));
    }

    // ---------------------------------------------------------------- V2 (guard)

    /// <summary>V2: a path built for the row's own identity is accepted; a different tenant, project or provider, traversal or smuggling characters are not.</summary>
    [Fact]
    public void V2_PathGuard_AcceptsOnlyTheRowsOwnShape()
    {
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();
        var good = $"secret/data/old-prefix/tenants/{tenant}/projects/{project}/openai";
        var allowed = new[] { "secret/data/old-prefix", "secret/data/p" };

        Assert.True(VaultPathGuard.IsSafeToDelete(good, tenant, project, "openai", allowed));
        Assert.True(VaultPathGuard.IsSafeToDelete($"secret/data/p/tenants/{tenant}/projects/default/openai", tenant, null, "openai", allowed));

        Assert.False(VaultPathGuard.IsSafeToDelete(good, Guid.NewGuid(), project, "openai", allowed));
        Assert.False(VaultPathGuard.IsSafeToDelete(good, tenant, Guid.NewGuid(), "openai", allowed));
        Assert.False(VaultPathGuard.IsSafeToDelete(good, tenant, project, "anthropic", allowed));
        Assert.False(VaultPathGuard.IsSafeToDelete(good, tenant, null, "openai", allowed));
        Assert.False(VaultPathGuard.IsSafeToDelete(null, tenant, project, "openai", allowed));
        Assert.False(VaultPathGuard.IsSafeToDelete("/" + good, tenant, project, "openai", allowed));
        Assert.False(VaultPathGuard.IsSafeToDelete(good.Replace("secret/data", "secret\\data", StringComparison.Ordinal), tenant, project, "openai", allowed));
        Assert.False(VaultPathGuard.IsSafeToDelete("secret/metadata/old/" + good[(good.IndexOf("/tenants", StringComparison.Ordinal) + 1)..], tenant, project, "openai", allowed));
        Assert.False(VaultPathGuard.IsSafeToDelete("secret/data/../other/" + good[(good.IndexOf("tenants", StringComparison.Ordinal))..], tenant, project, "openai", allowed));
        Assert.False(VaultPathGuard.IsSafeToDelete(good + "?x=1", tenant, project, "openai", allowed));
        Assert.False(VaultPathGuard.IsSafeToDelete("secret/data/a#b/tenants/" + good[(good.IndexOf("tenants/", StringComparison.Ordinal) + 8)..], tenant, project, "openai", allowed));
        Assert.False(VaultPathGuard.IsSafeToDelete("secret/data/a%2fb" + good[(good.IndexOf("/tenants", StringComparison.Ordinal))..], tenant, project, "openai", allowed));
        Assert.False(VaultPathGuard.IsSafeToDelete("secret/data/a%2Eb" + good[(good.IndexOf("/tenants", StringComparison.Ordinal))..], tenant, project, "openai", allowed));
    }

    /// <summary>NB-6: the rotation service has exactly one public constructor and it takes no delegate, so dependency injection can never supply the test seam.</summary>
    [Fact]
    public void NB6_RotationService_HasOnePublicConstructor_WithoutADelegateParameter()
    {
        var publicConstructors = typeof(AgentPlatform.LlmGateway.Infrastructure.Persistence.SqlProviderKeyRotationService).GetConstructors();

        var only = Assert.Single(publicConstructors);
        Assert.DoesNotContain(only.GetParameters(), p => typeof(Delegate).IsAssignableFrom(p.ParameterType));
    }

    /// <summary>NB-4: a path under another mount is refused; a path under a listed previous prefix is accepted; the previous-prefix list is validated like the current one.</summary>
    [Fact]
    public void NB4_PathGuard_RequiresAConfiguredPrefix()
    {
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();
        var tail = $"tenants/{tenant}/projects/{project}/openai";
        var current = new[] { "secret/data/llm-gateway" };

        Assert.True(VaultPathGuard.IsSafeToDelete($"secret/data/llm-gateway/{tail}", tenant, project, "openai", current));
        Assert.False(VaultPathGuard.IsSafeToDelete($"othermount/data/llm-gateway/{tail}", tenant, project, "openai", current));
        Assert.False(VaultPathGuard.IsSafeToDelete($"secret/data/llm-gateway-evil/{tail}", tenant, project, "openai", current));
        Assert.False(VaultPathGuard.IsSafeToDelete($"secret/data/llm-gateway/extra/{tail}", tenant, project, "openai", current));
        Assert.True(VaultPathGuard.IsSafeToDelete($"secret/data/old/{tail}", tenant, project, "openai", current.Append("secret/data/old/")));

        var vault = new VaultHttpProviderKeyVault(new HttpClient(), "secret/data/llm-gateway", NullLogger<VaultHttpProviderKeyVault>.Instance, new[] { "/secret/data/old/" });
        Assert.Equal(new[] { "secret/data/llm-gateway", "secret/data/old" }, vault.DeletablePathPrefixes);
        Assert.Throws<InvalidOperationException>(() => new VaultHttpProviderKeyVault(new HttpClient(), "secret/data/llm-gateway", NullLogger<VaultHttpProviderKeyVault>.Instance, new[] { "secret/nodata" }));
    }

    // ---------------------------------------------------------------- K1

    /// <summary>K1: every refusal names the setting and never prints a key or its base64.</summary>
    [Theory]
    [InlineData("short")]
    [InlineData("duplicate-id")]
    [InlineData("same-material")]
    [InlineData("active-missing")]
    [InlineData("active-unset-two-keys")]
    [InlineData("id-too-long")]
    [InlineData("both-shapes")]
    [InlineData("not-base64")]
    public void K1_Options_RefuseBadRing_WithoutKeyMaterialInTheMessage(string scenario)
    {
        var keyA = NewKekBase64();
        var keyB = NewKekBase64();
        var tooShort = Convert.ToBase64String(RandomNumberGenerator.GetBytes(31));
        var longId = new string('i', 51);
        var options = scenario switch
        {
            "short" => new ProviderKeyOptions { KeyEncryptionKeys = { new() { Id = "a", Key = tooShort } }, ActiveKeyEncryptionKeyId = "a" },
            "duplicate-id" => new ProviderKeyOptions { KeyEncryptionKeys = { new() { Id = "a", Key = keyA }, new() { Id = "a", Key = keyB } }, ActiveKeyEncryptionKeyId = "a" },
            "same-material" => new ProviderKeyOptions { KeyEncryptionKeys = { new() { Id = "a", Key = keyA }, new() { Id = "b", Key = keyA } }, ActiveKeyEncryptionKeyId = "a" },
            "active-missing" => new ProviderKeyOptions { KeyEncryptionKeys = { new() { Id = "a", Key = keyA }, new() { Id = "b", Key = keyB } }, ActiveKeyEncryptionKeyId = "zzz" },
            "active-unset-two-keys" => new ProviderKeyOptions { KeyEncryptionKeys = { new() { Id = "a", Key = keyA }, new() { Id = "b", Key = keyB } } },
            "id-too-long" => new ProviderKeyOptions { KeyEncryptionKeys = { new() { Id = longId, Key = keyA } }, ActiveKeyEncryptionKeyId = longId },
            "both-shapes" => new ProviderKeyOptions { KeyEncryptionKey = keyA, KeyEncryptionKeys = { new() { Id = "b", Key = keyB } }, ActiveKeyEncryptionKeyId = "b" },
            _ => new ProviderKeyOptions { KeyEncryptionKeys = { new() { Id = "a", Key = "not*base64*at*all" } }, ActiveKeyEncryptionKeyId = "a" },
        };

        var ex = Assert.Throws<InvalidOperationException>(() => options.BuildKeyRing());

        Assert.Contains("LlmGateway:ProviderKeys", ex.Message);
        foreach (var secret in new[] { keyA, keyB, tooShort, "not*base64*at*all" })
        {
            Assert.DoesNotContain(secret, ex.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>K1: the single-key shorthand is still a valid one-element ring (backward compatible).</summary>
    [Fact]
    public void K1_Options_ShorthandIsAOneElementRing()
    {
        var options = new ProviderKeyOptions { KeyEncryptionKey = NewKekBase64(), KeyEncryptionKeyId = "kek-7" };

        var ring = options.BuildKeyRing();

        Assert.NotNull(ring);
        Assert.Equal("kek-7", ring!.ActiveId);
        Assert.Single(ring.Keys);
        Assert.Null(new ProviderKeyOptions().BuildKeyRing());
    }

    /// <summary>K1: a valid ring (old and new key, new active) is accepted, a one-key ring may omit the active id, and the ring binds from configuration.</summary>
    [Fact]
    public void K1_Options_ValidRing_BindsFromConfiguration()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["LlmGateway:ProviderKeys:KeyEncryptionKeys:0:Id"] = "old",
            ["LlmGateway:ProviderKeys:KeyEncryptionKeys:0:Key"] = NewKekBase64(),
            ["LlmGateway:ProviderKeys:KeyEncryptionKeys:1:Id"] = "new",
            ["LlmGateway:ProviderKeys:KeyEncryptionKeys:1:Key"] = NewKekBase64(),
            ["LlmGateway:ProviderKeys:ActiveKeyEncryptionKeyId"] = "new",
        }).Build();

        var options = config.GetSection(ProviderKeyOptions.SectionName).Get<ProviderKeyOptions>()!;
        var ring = options.BuildKeyRing();

        Assert.Equal("new", ring!.ActiveId);
        Assert.Equal(2, ring.Keys.Count);
        Assert.Equal("only", new ProviderKeyOptions { KeyEncryptionKeys = { new() { Id = "only", Key = NewKekBase64() } } }.BuildKeyRing()!.ActiveId);
    }

    /// <summary>K1: the DI composition refuses to start on a bad ring (the failure is at registration, not at first use).</summary>
    [Fact]
    public void K1_AddLlmGateway_RefusesBadRingAtStartup()
    {
        var key = NewKekBase64();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["LlmGateway:ProviderKeys:KeyEncryptionKeys:0:Id"] = "a",
            ["LlmGateway:ProviderKeys:KeyEncryptionKeys:0:Key"] = key,
            ["LlmGateway:ProviderKeys:KeyEncryptionKeys:1:Id"] = "b",
            ["LlmGateway:ProviderKeys:KeyEncryptionKeys:1:Key"] = key,
            ["LlmGateway:ProviderKeys:ActiveKeyEncryptionKeyId"] = "a",
        }).Build();

        var ex = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLlmGateway(config, "Server=.;Database=none"));

        Assert.DoesNotContain(key, ex.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- K2 cipher

    /// <summary>K2: new ciphertext uses only the active key, old ciphertext still decrypts by its own key id, and an unknown id fails value-free.</summary>
    [Fact]
    public void K2_Cipher_EncryptsWithActive_DecryptsByRowKeyId_UnknownIdFails()
    {
        var oldKey = RandomNumberGenerator.GetBytes(32);
        var newKey = RandomNumberGenerator.GetBytes(32);
        using var oldOnly = new AesGcmProviderKeyCipher((byte[])oldKey.Clone(), "old");
        using var both = new AesGcmProviderKeyCipher(new Dictionary<string, byte[]> { ["old"] = oldKey, ["new"] = newKey }, "new");
        var aad = ProviderKeyAssociatedData.Build(Guid.NewGuid(), Guid.NewGuid(), null, "openai");

        var legacy = oldOnly.Encrypt("sk-test-rotation-0123456789ABCDEF", aad);
        var fresh = both.Encrypt("sk-test-rotation-0123456789ABCDEF", aad);
        var moved = both.Reencrypt(legacy.Ciphertext, legacy.Nonce, legacy.Tag, legacy.KekId, aad);

        Assert.Equal("old", legacy.KekId);
        Assert.Equal("new", fresh.KekId);
        Assert.Equal("new", moved.KekId);
        Assert.NotEqual(legacy.Nonce, moved.Nonce);
        Assert.Equal("sk-test-rotation-0123456789ABCDEF", both.Decrypt(legacy.Ciphertext, legacy.Nonce, legacy.Tag, "old", aad));
        Assert.Equal("sk-test-rotation-0123456789ABCDEF", both.Decrypt(moved.Ciphertext, moved.Nonce, moved.Tag, "new", aad));
        Assert.Throws<ProviderKeyDecryptionException>(() => oldOnly.Decrypt(moved.Ciphertext, moved.Nonce, moved.Tag, "new", aad));
        Assert.Throws<ProviderKeyDecryptionException>(() => both.Decrypt(legacy.Ciphertext, legacy.Nonce, legacy.Tag, "never-configured", aad));
        // The wrong id for the material (old ciphertext presented as "new") fails authentication, never "tries the other key".
        Assert.Throws<ProviderKeyDecryptionException>(() => both.Decrypt(legacy.Ciphertext, legacy.Nonce, legacy.Tag, "new", aad));
    }

    // ---------------------------------------------------------------- V5

    /// <summary>
    /// V5: through the real DI-registered named Vault client (logging at Trace, an ActivityListener on every source) a write, read,
    /// delete, a 500 and a transport failure never put the X-Vault-Token value or the api_key value in a log line or span tag.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Register AddLlmGateway with a Vault address and a random token, a Trace-level capturing logger, and a stub primary handler on the named client.
    /// 2. Listen to every ActivityListener source and keep every tag value.
    /// 3. Do the five operations (swallowing the expected failures) and assert the stub really saw the token and the key (so the test is not vacuous).
    /// 4. Assert neither secret appears in any captured log line or tag.
    /// </remarks>
    [Fact]
    public async Task V5_VaultClient_NeverLogsTokenOrKey()
    {
        var token = "hvs.test-token-" + Guid.NewGuid().ToString("N");
        var apiKey = "sk-test-v5-" + Guid.NewGuid().ToString("N");
        var seenToken = false;
        var seenKey = false;
        FakeHttpMessageHandler? handler = null;
        handler = new FakeHttpMessageHandler(request =>
        {
            seenKey |= handler!.LastRequestBody?.Contains(apiKey, StringComparison.Ordinal) == true;
            seenToken |= request.Headers.TryGetValues("X-Vault-Token", out var values) && values.Contains(token);
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/transport", StringComparison.Ordinal))
            {
                throw new HttpRequestException("connection refused");
            }

            if (path.EndsWith("/boom", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("{\"errors\":[\"internal\"]}", Encoding.UTF8, "application/json") };
            }

            return request.Method == HttpMethod.Get
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"data\":{\"data\":{\"api_key\":\"" + apiKey + "\"}}}", Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NoContent);
        });

        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["LlmGateway:Vault:Address"] = "http://127.0.0.1:8200/",
            ["LlmGateway:Vault:Token"] = token,
            ["LlmGateway:Vault:SecretPathPrefix"] = "secret/data/llm-gateway",
        }).Build();
        services.AddLlmGateway(config, "Server=.;Database=none");
        services.AddHttpClient(nameof(VaultHttpProviderKeyVault)).ConfigurePrimaryHttpMessageHandler(() => handler);
        await using var provider = services.BuildServiceProvider();

        var tags = new List<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (tags)
                {
                    tags.AddRange(activity.TagObjects.Select(t => $"{t.Key}={t.Value}"));
                    tags.Add(activity.DisplayName);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        var vault = provider.GetRequiredService<IProviderKeyVault>();
        var tenant = Guid.NewGuid();
        var path = vault.BuildPath(tenant, null, "openai");
        await vault.WriteAsync(path, apiKey, CancellationToken.None);
        Assert.Equal(apiKey, await vault.ReadAsync(path, CancellationToken.None));
        await vault.DeleteAsync(path, CancellationToken.None);
        await Assert.ThrowsAsync<HttpRequestException>(() => vault.WriteAsync("secret/data/llm-gateway/boom", apiKey, CancellationToken.None));
        await Assert.ThrowsAsync<HttpRequestException>(() => vault.ReadAsync("secret/data/llm-gateway/transport", CancellationToken.None));


        Assert.True(seenToken, "the stub must have received the token, or the test proves nothing");
        Assert.True(seenKey);
        Assert.NotEmpty(logs.Lines);
        Assert.DoesNotContain(logs.Lines, line => line.Contains(token, StringComparison.Ordinal) || line.Contains(apiKey, StringComparison.Ordinal));
        lock (tags)
        {
            Assert.DoesNotContain(tags, tag => tag.Contains(token, StringComparison.Ordinal) || tag.Contains(apiKey, StringComparison.Ordinal));
        }
    }
}
