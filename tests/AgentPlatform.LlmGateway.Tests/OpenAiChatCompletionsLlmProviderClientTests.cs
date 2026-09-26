// File: OpenAiChatCompletionsLlmProviderClientTests.cs
// HONEST VERIFICATION SCOPE: same as AnthropicMessagesLlmProviderClientTests - proves request/
// response shape against a mocked HttpMessageHandler only, not a live OpenAI API call. This class
// is also the concrete proof of this chunk's OCP requirement: a second, independently-shaped
// provider implementing the same ILlmProviderClient contract with zero changes to
// LlmGatewayService/DefaultModelRoutingPolicy (see FallbackChainTests for the routing-level proof).

using System.Net;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class OpenAiChatCompletionsLlmProviderClientTests
{
    /// <summary>Builds a minimal single-user-message normalized request for these tests.</summary>
    /// <param name="userContent">The user message content.</param>
    /// <returns>A one-message <see cref="LlmRequest"/>.</returns>
    private static LlmRequest BuildRequest(string userContent) =>
        new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "classification", new[] { new LlmMessage("user", userContent) });

    /// <summary>A well-formed 200 response is parsed into the normalized LlmResponse's text and token counts.</summary>
    [Fact]
    public async Task CompleteAsync_SuccessResponse_ParsesContentAndUsage()
    {
        const string responseJson = """
        {"choices":[{"message":{"role":"assistant","content":"Hi!"}}],"usage":{"prompt_tokens":8,"completion_tokens":3}}
        """;
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.OK, responseJson);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com") };
        var client = new OpenAiChatCompletionsLlmProviderClient(httpClient, NullLogger<OpenAiChatCompletionsLlmProviderClient>.Instance);

        var response = await client.CompleteAsync(BuildRequest("hi"), CancellationToken.None);

        Assert.Equal("Hi!", response.CompletionText);
        Assert.Equal(8, response.PromptTokens);
        Assert.Equal(3, response.CompletionTokens);
        Assert.True(response.CostUsd > 0);
        Assert.Equal("openai", response.ProviderId);
    }

    /// <summary>A 429 response is normalized into LlmProviderCallException with IsRateLimitError true.</summary>
    [Fact]
    public async Task CompleteAsync_RateLimitResponse_ThrowsWithIsRateLimitErrorTrue()
    {
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.TooManyRequests, null);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com") };
        var client = new OpenAiChatCompletionsLlmProviderClient(httpClient, NullLogger<OpenAiChatCompletionsLlmProviderClient>.Instance);

        var ex = await Assert.ThrowsAsync<LlmProviderCallException>(() => client.CompleteAsync(BuildRequest("hi"), CancellationToken.None));

        Assert.True(ex.IsRateLimitError);
    }

    /// <summary>Unlike Anthropic, OpenAI's Chat Completions API accepts a "system"-role entry directly inside the "messages" array - proves this adapter does not special-case it the way the Anthropic adapter must.</summary>
    [Fact]
    public async Task CompleteAsync_SystemMessage_IsSentInsideMessagesArray_UnlikeAnthropic()
    {
        const string responseJson = """{"choices":[{"message":{"role":"assistant","content":"ok"}}],"usage":{"prompt_tokens":1,"completion_tokens":1}}""";
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.OK, responseJson);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com") };
        var client = new OpenAiChatCompletionsLlmProviderClient(httpClient, NullLogger<OpenAiChatCompletionsLlmProviderClient>.Instance);

        var request = new LlmRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "classification",
            new[] { new LlmMessage("system", "be terse"), new LlmMessage("user", "hi") });
        await client.CompleteAsync(request, CancellationToken.None);

        Assert.NotNull(handler.LastRequestBody);
        Assert.Contains("\"role\":\"system\"", handler.LastRequestBody);
    }
}
