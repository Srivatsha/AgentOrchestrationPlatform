// File: VaultHttpProviderKeySecretStoreTests.cs
// HONEST VERIFICATION SCOPE: proves VaultHttpProviderKeySecretStore sends the request shape and
// parses Vault's real, documented KV v2 response envelope against a mocked HttpMessageHandler
// only - no Vault server is reachable in this environment. See that class's own file header.

using System.Net;

using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class VaultHttpProviderKeySecretStoreTests
{
    /// <summary>A well-formed Vault KV v2 response is parsed into the api_key field, requested via the expected v1/{prefix}/{providerId} path.</summary>
    [Fact]
    public async Task GetApiKeyAsync_ValidKvV2Response_ReturnsApiKey()
    {
        const string responseJson = """{"data":{"data":{"api_key":"sk-vaulted-value"}}}""";
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.OK, responseJson);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://vault.internal:8200") };
        var store = new VaultHttpProviderKeySecretStore(httpClient, "secret/data/llm-gateway", NullLogger<VaultHttpProviderKeySecretStore>.Instance);

        var apiKey = await store.GetApiKeyAsync("anthropic", CancellationToken.None);

        Assert.Equal("sk-vaulted-value", apiKey);
        Assert.NotNull(handler.LastRequest);
        Assert.Equal("v1/secret/data/llm-gateway/anthropic", handler.LastRequest!.RequestUri!.AbsolutePath.TrimStart('/'));
    }

    /// <summary>A KV v2 response whose secret data lacks an api_key field fails closed with KeyNotFoundException, rather than returning an empty/fabricated key.</summary>
    [Fact]
    public async Task GetApiKeyAsync_MissingApiKeyField_ThrowsKeyNotFoundException()
    {
        const string responseJson = """{"data":{"data":{}}}""";
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.OK, responseJson);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://vault.internal:8200") };
        var store = new VaultHttpProviderKeySecretStore(httpClient, "secret/data/llm-gateway", NullLogger<VaultHttpProviderKeySecretStore>.Instance);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => store.GetApiKeyAsync("anthropic", CancellationToken.None));
    }

    /// <summary>A non-success Vault response (e.g. 403) surfaces as HttpRequestException rather than being swallowed.</summary>
    [Fact]
    public async Task GetApiKeyAsync_NonSuccessStatus_ThrowsHttpRequestException()
    {
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.Forbidden, null);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://vault.internal:8200") };
        var store = new VaultHttpProviderKeySecretStore(httpClient, "secret/data/llm-gateway", NullLogger<VaultHttpProviderKeySecretStore>.Instance);

        await Assert.ThrowsAsync<HttpRequestException>(() => store.GetApiKeyAsync("anthropic", CancellationToken.None));
    }
}
