// File: AnthropicPromptCachingTests.cs
// build-agent-execution-performance (deliverable 1): proves, through a stub HttpMessageHandler, where the Anthropic adapter puts cache_control
// breakpoints, that the optional cache counts in usage are parsed, that PromptTokens is the TOTAL input (input + cache write + cache read) and that
// cost is priced input x rate + write x 1.25 x rate + read x 0.10 x rate + output x rate. Also covers the OpenAI cached_tokens read and the fake
// provider's reported cache counts. Same honest scope as the other adapter tests: request/response shapes against a stub, not the live API.

using System.Net;
using System.Text.Json.Nodes;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

/// <summary>Prompt caching in the provider adapters.</summary>
public sealed class AnthropicPromptCachingTests
{
    private static LlmRequest AgentRequest(string lastRole = "tool") => new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "deep-reasoning",
        new List<LlmMessage>
        {
            new("system", "You are an agent."),
            new("user", "do the task"),
            new("assistant", string.Empty, ToolCalls: new[] { new LlmToolCall("call_1", "lookup", "{}") }),
            lastRole == "tool" ? new("tool", "result text", ToolCallId: "call_1") : new("user", "plain last message"),
        })
    {
        Tools = new[]
        {
            new LlmToolDefinition("lookup", "Looks things up", "{\"type\":\"object\",\"properties\":{}}"),
            new LlmToolDefinition("other", "Other", "{\"type\":\"object\",\"properties\":{}}"),
        },
    };

    private static (AnthropicMessagesLlmProviderClient Client, FakeHttpMessageHandler Handler) Build(string responseJson)
    {
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.OK, responseJson);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.anthropic.com") };
        return (new AnthropicMessagesLlmProviderClient(http, NullLogger<AnthropicMessagesLlmProviderClient>.Instance), handler);
    }

    private static int CountCacheControl(JsonNode? node) => node switch
    {
        JsonObject o => (o.ContainsKey("cache_control") ? 1 : 0) + o.Sum(p => CountCacheControl(p.Value)) - (o.ContainsKey("cache_control") ? CountCacheControl(o["cache_control"]) : 0),
        JsonArray a => a.Sum(CountCacheControl),
        _ => 0,
    };

    /// <summary>System is an array of one text block with cache_control; the last tool and the last block of the last message carry it; no more than 4 in total.</summary>
    [Fact]
    public async Task Request_PlacesCacheControlOnSystemLastToolAndLastMessageBlock()
    {
        var (client, handler) = Build("""{"content":[{"type":"text","text":"ok"}],"usage":{"input_tokens":1,"output_tokens":1}}""");

        await client.CompleteAsync(AgentRequest(), CancellationToken.None);

        var body = JsonNode.Parse(handler.LastRequestBody!)!.AsObject();
        var system = body["system"]!.AsArray();
        Assert.Single(system);
        Assert.Equal("text", system[0]!["type"]!.GetValue<string>());
        Assert.Equal("You are an agent.", system[0]!["text"]!.GetValue<string>());
        Assert.Equal("ephemeral", system[0]!["cache_control"]!["type"]!.GetValue<string>());

        var tools = body["tools"]!.AsArray();
        Assert.Null(tools[0]!["cache_control"]);
        Assert.Equal("ephemeral", tools[^1]!["cache_control"]!["type"]!.GetValue<string>());

        var messages = body["messages"]!.AsArray();
        var lastBlocks = messages[^1]!["content"]!.AsArray();
        Assert.Equal("tool_result", lastBlocks[^1]!["type"]!.GetValue<string>());
        Assert.Equal("ephemeral", lastBlocks[^1]!["cache_control"]!["type"]!.GetValue<string>());
        Assert.IsAssignableFrom<JsonValue>(messages[0]!["content"]); // earlier messages stay plain strings, uncached

        var total = CountCacheControl(body);
        Assert.Equal(3, total);
        Assert.True(total <= 4);
        Assert.DoesNotContain("anthropic-beta", handler.LastRequest!.Headers.Select(h => h.Key));
    }

    /// <summary>A string content in the last message becomes a text block carrying cache_control.</summary>
    [Fact]
    public async Task Request_StringContentOfLastMessage_BecomesCachedTextBlock()
    {
        var (client, handler) = Build("""{"content":[{"type":"text","text":"ok"}],"usage":{"input_tokens":1,"output_tokens":1}}""");

        await client.CompleteAsync(AgentRequest("user"), CancellationToken.None);

        var body = JsonNode.Parse(handler.LastRequestBody!)!.AsObject();
        var last = body["messages"]!.AsArray()[^1]!["content"]!.AsArray();
        Assert.Equal("text", last[0]!["type"]!.GetValue<string>());
        Assert.Equal("plain last message", last[0]!["text"]!.GetValue<string>());
        Assert.Equal("ephemeral", last[0]!["cache_control"]!["type"]!.GetValue<string>());
    }

    /// <summary>A request with no tools and no system text has no tools or system member and still caches the last message.</summary>
    [Fact]
    public async Task Request_NoToolsNoSystem_OnlyLastMessageIsMarked()
    {
        var (client, handler) = Build("""{"content":[{"type":"text","text":"ok"}],"usage":{"input_tokens":1,"output_tokens":1}}""");
        var request = new LlmRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "x", new List<LlmMessage> { new("user", "hi") });

        await client.CompleteAsync(request, CancellationToken.None);

        var body = JsonNode.Parse(handler.LastRequestBody!)!.AsObject();
        Assert.False(body.ContainsKey("system"));
        Assert.False(body.ContainsKey("tools"));
        Assert.Equal(1, CountCacheControl(body));
    }

    /// <summary>Cache counts are parsed; PromptTokens is the TOTAL input; cost uses 1.25x for writes and 0.10x for reads (claude-sonnet-5-5: 3.00 in, 15.00 out per million).</summary>
    [Fact]
    public async Task Response_CacheCounts_AreParsedPromptTokensIsTotalAndCostIsPriced()
    {
        var (client, _) = Build("""
        {"content":[{"type":"text","text":"ok"}],"usage":{"input_tokens":100,"output_tokens":50,"cache_creation_input_tokens":2000,"cache_read_input_tokens":10000}}
        """);

        var response = await client.CompleteAsync(AgentRequest(), CancellationToken.None);

        Assert.Equal(12100, response.PromptTokens);
        Assert.Equal(50, response.CompletionTokens);
        Assert.Equal(10000, response.CacheReadTokens);
        Assert.Equal(2000, response.CacheWriteTokens);
        var expected = (100 * 3.00m + 2000 * 1.25m * 3.00m + 10000 * 0.10m * 3.00m + 50 * 15.00m) / 1_000_000m;
        Assert.Equal(expected, response.CostUsd);
    }

    /// <summary>A usage block without the cache fields behaves exactly as before: zero counts, uncached pricing.</summary>
    [Fact]
    public async Task Response_WithoutCacheFields_HasZeroCountsAndPlainCost()
    {
        var (client, _) = Build("""{"content":[{"type":"text","text":"ok"}],"usage":{"input_tokens":1000,"output_tokens":100}}""");

        var response = await client.CompleteAsync(AgentRequest(), CancellationToken.None);

        Assert.Equal(1000, response.PromptTokens);
        Assert.Equal(0, response.CacheReadTokens);
        Assert.Equal(0, response.CacheWriteTokens);
        Assert.Equal((1000 * 3.00m + 100 * 15.00m) / 1_000_000m, response.CostUsd);
    }

    /// <summary>OpenAI: prompt_tokens_details.cached_tokens is read into the cache-read count; prompt_tokens (already total) and the full-rate cost are unchanged.</summary>
    [Fact]
    public async Task OpenAi_CachedTokens_AreReadAndCostIsNotUnderstated()
    {
        var handler = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.OK, """
        {"choices":[{"message":{"content":"ok"}}],"usage":{"prompt_tokens":2000,"completion_tokens":10,"prompt_tokens_details":{"cached_tokens":1536}}}
        """);
        var client = new OpenAiChatCompletionsLlmProviderClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://api.openai.com") }, NullLogger<OpenAiChatCompletionsLlmProviderClient>.Instance);

        var response = await client.CompleteAsync(AgentRequest("user"), CancellationToken.None);

        Assert.Equal(2000, response.PromptTokens);
        Assert.Equal(1536, response.CacheReadTokens);
        Assert.Equal(0, response.CacheWriteTokens);

        var plain = FakeHttpMessageHandler.WithFixedResponse(HttpStatusCode.OK, """{"choices":[{"message":{"content":"ok"}}],"usage":{"prompt_tokens":2000,"completion_tokens":10}}""");
        var plainClient = new OpenAiChatCompletionsLlmProviderClient(
            new HttpClient(plain) { BaseAddress = new Uri("https://api.openai.com") }, NullLogger<OpenAiChatCompletionsLlmProviderClient>.Instance);
        var plainResponse = await plainClient.CompleteAsync(AgentRequest("user"), CancellationToken.None);
        Assert.Equal(plainResponse.CostUsd, response.CostUsd);
    }

    /// <summary>The fake provider can report cache counts so pipeline tests drive the path.</summary>
    [Fact]
    public async Task FakeProvider_ReportsConfiguredCacheCounts()
    {
        var fake = new FakeLlmProviderClient("fake") { ReportedCacheReadTokens = 7, ReportedCacheWriteTokens = 3 };

        var response = await fake.CompleteAsync(AgentRequest("user"), CancellationToken.None);

        Assert.Equal(7, response.CacheReadTokens);
        Assert.Equal(3, response.CacheWriteTokens);
    }
}
