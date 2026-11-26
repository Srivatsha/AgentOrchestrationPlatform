// File: AnthropicMessagesLlmProviderClientTests.cs
// HONEST VERIFICATION SCOPE: these tests prove AnthropicMessagesLlmProviderClient sends the
// request shape and parses the response shape Anthropic's public API documentation describes,
// against a mocked HttpMessageHandler - see that class's own file header. They do NOT prove the
// adapter works against the live Anthropic API; no real API key is configured in this environment.

using System.Net;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class AnthropicMessagesLlmProviderClientTests
{
    /// <summary>Builds a minimal normalized request for these tests, optionally including a system-role message.</summary>
    /// <param name="userContent">The user message content.</param>
    /// <param name="systemContent">Optional system message content, prepended when supplied.</param>
    /// <returns>A one- or two-message <see cref="LlmRequest"/>.</returns>
    private static LlmRequest BuildRequest(string userContent, string? systemContent = null)
    {
        var messages = new List<LlmMessage>();
        if (systemContent is not null)
        {
            messages.Add(new LlmMessage("system", systemContent));
        }
        messages.Add(new LlmMessage("user", userContent));
        return new LlmRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "deep-reasoning", messages);
    }

    /// <summary>A well-formed 200 response is parsed into the normalized LlmResponse's text and token counts.</summary>
    [Fact]
    public async Task CompleteAsync_SuccessResponse_ParsesTextAndUsage()
    {
        const string responseJson = """
        {"content":[{"type":"text","text":"Hello there!"}],"usage":{"input_tokens":12,"output_tokens":5}}
        """;
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.OK, responseJson);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.anthropic.com") };
        var client = new AnthropicMessagesLlmProviderClient(httpClient, NullLogger<AnthropicMessagesLlmProviderClient>.Instance);

        var response = await client.CompleteAsync(BuildRequest("hi"), CancellationToken.None);

        Assert.Equal("Hello there!", response.CompletionText);
        Assert.Equal(12, response.PromptTokens);
        Assert.Equal(5, response.CompletionTokens);
        Assert.True(response.CostUsd > 0);
        Assert.Equal("anthropic", response.ProviderId);
    }

    /// <summary>
    /// Real bug found 2026-10-31 against the live API: a Claude 5 model's response content array
    /// is not always one plain text block - a thinking-enabled model returns a "thinking" block
    /// (field "thinking", no "text") BEFORE the real "text" block. The previous
    /// Content?.FirstOrDefault()?.Text silently returned an empty string for every such response
    /// (grabbing the thinking block's null Text), even though the call succeeded and genuinely
    /// cost real tokens - this proves the fix: only "text"-typed blocks are read, in order,
    /// skipping any "thinking"/other block ahead of or after them.
    /// </summary>
    [Fact]
    public async Task CompleteAsync_ThinkingBlockPrecedesTextBlock_OnlyTextBlockContentIsReturned()
    {
        const string responseJson = """
        {"content":[{"type":"thinking","thinking":"Let me consider this..."},{"type":"text","text":"Here is my answer."}],"usage":{"input_tokens":20,"output_tokens":30}}
        """;
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.OK, responseJson);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.anthropic.com") };
        var client = new AnthropicMessagesLlmProviderClient(httpClient, NullLogger<AnthropicMessagesLlmProviderClient>.Instance);

        var response = await client.CompleteAsync(BuildRequest("hi"), CancellationToken.None);

        Assert.Equal("Here is my answer.", response.CompletionText);
        Assert.Equal(30, response.CompletionTokens); // the real spend is still recorded even though only the text block's content is surfaced
    }

    /// <summary>Anthropic's Messages API takes system prompts via a top-level "system" field, not inside the "messages" array - proves this adapter maps a "system"-role LlmMessage accordingly.</summary>
    [Fact]
    public async Task CompleteAsync_SystemMessage_IsSentAsTopLevelSystemField_NotInMessagesArray()
    {
        const string responseJson = """{"content":[{"type":"text","text":"ok"}],"usage":{"input_tokens":1,"output_tokens":1}}""";
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.OK, responseJson);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.anthropic.com") };
        var client = new AnthropicMessagesLlmProviderClient(httpClient, NullLogger<AnthropicMessagesLlmProviderClient>.Instance);

        await client.CompleteAsync(BuildRequest("hi", systemContent: "you are a helpful assistant"), CancellationToken.None);

        Assert.NotNull(handler.LastRequestBody);
        Assert.Contains("\"text\":\"you are a helpful assistant\"", handler.LastRequestBody);
        Assert.Contains("\"system\":[{", handler.LastRequestBody);
        Assert.DoesNotContain("\"role\":\"system\"", handler.LastRequestBody);
    }

    /// <summary>A 429 response is normalized into LlmProviderCallException with IsRateLimitError true, so the Gateway's own rate-limit handling can distinguish it from a generic failure.</summary>
    [Fact]
    public async Task CompleteAsync_RateLimitResponse_ThrowsWithIsRateLimitErrorTrue()
    {
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.TooManyRequests, null);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.anthropic.com") };
        var client = new AnthropicMessagesLlmProviderClient(httpClient, NullLogger<AnthropicMessagesLlmProviderClient>.Instance);

        var ex = await Assert.ThrowsAsync<LlmProviderCallException>(() => client.CompleteAsync(BuildRequest("hi"), CancellationToken.None));

        Assert.True(ex.IsRateLimitError);
        Assert.Equal("anthropic", ex.ProviderId);
    }

    /// <summary>A 5xx response is normalized into LlmProviderCallException with IsRateLimitError false, distinguishing it from a 429.</summary>
    [Fact]
    public async Task CompleteAsync_ServerError_ThrowsWithIsRateLimitErrorFalse()
    {
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.InternalServerError, null);
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("https://api.anthropic.com") };
        var client = new AnthropicMessagesLlmProviderClient(httpClient, NullLogger<AnthropicMessagesLlmProviderClient>.Instance);

        var ex = await Assert.ThrowsAsync<LlmProviderCallException>(() => client.CompleteAsync(BuildRequest("hi"), CancellationToken.None));

        Assert.False(ex.IsRateLimitError);
    }
}
