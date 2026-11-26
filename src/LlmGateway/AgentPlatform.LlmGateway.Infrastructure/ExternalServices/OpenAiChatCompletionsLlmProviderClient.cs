// File: OpenAiChatCompletionsLlmProviderClient.cs
// HONEST VERIFICATION NOTE: this is the SECOND real provider adapter, built specifically to prove
// component-technical-specification.md §9's OCP claim concretely ("a new provider is onboarded by
// implementing ILlmProviderClient; the Gateway's routing and rate-limiting logic is unaffected") -
// this class and AnthropicMessagesLlmProviderClient are both real, independently-shaped adapters
// registered under the same ILlmProviderClient contract, and LlmGatewayService/DefaultModelRoutingPolicy
// contain zero code referencing either one by name. Shaped to OpenAI's real, documented Chat
// Completions API (https://platform.openai.com/docs/api-reference/chat - POST
// /v1/chat/completions, header Authorization: Bearer {key}, body {model, messages, max_tokens}).
// There is no real OpenAI API key configured in this environment - like the Anthropic adapter,
// this class is verified ONLY by unit tests against a mocked HttpMessageHandler
// (OpenAiChatCompletionsLlmProviderClientTests). It has NOT been integration-tested against the
// live OpenAI API.

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Domain.Exceptions;

using Microsoft.Extensions.Logging;

/// <summary>
/// Adapter over OpenAI's real Chat Completions API shape. See this file's header for the
/// (unit-only, not integration) verification status of this class, and for why it exists (proving
/// OCP/second-provider support concretely, not just in prose).
/// </summary>
public sealed class OpenAiChatCompletionsLlmProviderClient : ILlmProviderClient
{
    private const decimal InputRatePerMillionTokensUsd = 2.50m;
    private const decimal OutputRatePerMillionTokensUsd = 10.00m;

    private readonly HttpClient _httpClient;
    private readonly ILogger<OpenAiChatCompletionsLlmProviderClient> _logger;

    /// <inheritdoc/>
    public string ProviderId => "openai";

    /// <summary>Creates the adapter over an <see cref="HttpClient"/> pre-configured with OpenAI's base address and Bearer authorization header.</summary>
    /// <param name="httpClient">An HttpClient whose BaseAddress points at https://api.openai.com and whose default Authorization header already carries a valid Bearer token.</param>
    /// <param name="logger">Logs request failures - never logs the API key or raw prompt/completion content.</param>
    public OpenAiChatCompletionsLlmProviderClient(HttpClient httpClient, ILogger<OpenAiChatCompletionsLlmProviderClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Map the normalized LlmRequest onto OpenAI's real request shape (see BuildRequestBody) - unlike Anthropic,
    ///    OpenAI's "messages" array accepts a "system" role entry directly; typed tool definitions become
    ///    tools[] of type "function", assistant tool calls become tool_calls with string arguments, and each
    ///    "tool" message becomes a role "tool" message with its tool_call_id.
    /// 2. POST to /v1/chat/completions and time the call.
    /// 3. Parse OpenAI's real response envelope (choices[0].message.content and tool_calls, usage.prompt_tokens/
    ///    completion_tokens); tool_calls become the normalized ToolCallsJson (malformed ones flagged).
    /// 4. Compute cost from this adapter's fixed rate card and return the normalized LlmResponse.
    /// </remarks>
    /// <exception cref="LlmProviderCallException">Thrown on any HTTP failure, non-success status, or unparseable response - including 429 rate-limit responses, flagged via IsRateLimitError.</exception>
    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        var modelId = request.Metadata is not null && request.Metadata.TryGetValue("model", out var requestedModel)
            ? requestedModel
            : "gpt-4o";

        var requestBody = BuildRequestBody(request, modelId);

        var stopwatch = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            // The per-call credential travels on this one HttpRequestMessage (never on DefaultRequestHeaders or a
            // shared singleton), so two projects calling concurrently can never share a key. The delegating
            // handler attaches the header from it.
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions")
            {
                Content = new StringContent(requestBody.ToJsonString(), Encoding.UTF8, "application/json")
            };
            if (request.Credential is not null)
            {
                httpRequest.Options.Set(ProviderCredentialRequestOption.Key, request.Credential);
            }

            response = await _httpClient.SendAsync(httpRequest, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "OpenAI Chat Completions API call failed.");
            throw new LlmProviderCallException(ProviderId, isRateLimitError: false, "OpenAI Chat Completions API request failed.", ex);
        }
        stopwatch.Stop();

        if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            throw new LlmProviderCallException(ProviderId, isRateLimitError: true, "OpenAI reported a rate-limit (429) response.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new LlmProviderCallException(ProviderId, isRateLimitError: false,
                $"OpenAI Chat Completions API returned {(int)response.StatusCode} {response.StatusCode}.");
        }

        var body = await response.Content.ReadFromJsonAsync<OpenAiChatCompletionResponse>(cancellationToken: ct).ConfigureAwait(false)
            ?? throw new LlmProviderCallException(ProviderId, isRateLimitError: false, "OpenAI Chat Completions API response body could not be parsed.");

        var completionText = body.Choices?.FirstOrDefault()?.Message?.Content ?? string.Empty;
        var toolCallsJson = ProviderToolCallSupport.Normalize(
            (body.Choices?.FirstOrDefault()?.Message?.ToolCalls ?? Array.Empty<OpenAiToolCall>())
                .Select(c => new ProviderToolCallSupport.RawToolCall(c.Id, c.Function?.Name, c.Function?.Arguments))
                .ToList());
        var promptTokens = body.Usage?.PromptTokens ?? 0;
        // Caching is automatic at OpenAI; prompt_tokens already includes the cached part. Cached tokens are priced at the
        // full input rate here (never under-state cost); only the count is recorded.
        var cacheReadTokens = Math.Clamp(body.Usage?.PromptTokensDetails?.CachedTokens ?? 0, 0, promptTokens);
        var completionTokens = body.Usage?.CompletionTokens ?? 0;
        var costUsd = (promptTokens * InputRatePerMillionTokensUsd + completionTokens * OutputRatePerMillionTokensUsd) / 1_000_000m;

        return new LlmResponse(ProviderId, modelId, completionText, promptTokens, completionTokens, stopwatch.Elapsed, costUsd, BudgetStatus.Ok, ToolCallsJson: toolCallsJson, CacheReadTokens: cacheReadTokens);
    }

    /// <summary>Builds the OpenAI Chat Completions request body from the normalized request.</summary>
    /// <param name="request">The (already redacted) normalized request.</param>
    /// <param name="modelId">The resolved model id.</param>
    /// <returns>The JSON body.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Each message keeps its role. An assistant message with tool calls carries tool_calls of
    ///    { id, type: "function", function: { name, arguments: string } } and null content when it has no text.
    /// 2. A "tool" message becomes { role: "tool", tool_call_id, content }, one per call (OpenAI wants them separate).
    /// 3. Typed tool definitions become tools[] of { type: "function", function: { name, description, parameters } }.
    /// 4. max_tokens is written only when set.
    /// </remarks>
    private static JsonObject BuildRequestBody(LlmRequest request, string modelId)
    {
        var messages = new JsonArray();
        foreach (var message in request.Messages)
        {
            switch (message.Role)
            {
                case LlmMessageRoles.Tool:
                    messages.Add(new JsonObject
                    {
                        ["role"] = "tool",
                        ["tool_call_id"] = message.ToolCallId ?? string.Empty,
                        ["content"] = message.Content
                    });
                    break;
                case LlmMessageRoles.Assistant when message.ToolCalls is { Count: > 0 } calls:
                    var toolCalls = new JsonArray();
                    foreach (var call in calls)
                    {
                        toolCalls.Add(new JsonObject
                        {
                            ["id"] = call.Id,
                            ["type"] = "function",
                            ["function"] = new JsonObject
                            {
                                ["name"] = call.Name,
                                ["arguments"] = ProviderToolCallSupport.ArgumentsForProvider(call.ArgumentsJson).ToJsonString()
                            }
                        });
                    }

                    messages.Add(new JsonObject
                    {
                        ["role"] = "assistant",
                        ["content"] = string.IsNullOrEmpty(message.Content) ? null : message.Content,
                        ["tool_calls"] = toolCalls
                    });
                    break;
                default:
                    messages.Add(new JsonObject { ["role"] = message.Role, ["content"] = message.Content });
                    break;
            }
        }

        var body = new JsonObject
        {
            ["model"] = modelId,
            ["messages"] = messages
        };
        if (request.MaxOutputTokens is { } maxTokens)
        {
            body["max_tokens"] = maxTokens;
        }

        if (request.Tools is { Count: > 0 } tools)
        {
            var toolArray = new JsonArray();
            foreach (var tool in tools)
            {
                toolArray.Add(new JsonObject
                {
                    ["type"] = "function",
                    ["function"] = new JsonObject
                    {
                        ["name"] = tool.Name,
                        ["description"] = tool.Description,
                        ["parameters"] = ProviderToolCallSupport.ParseSchema(tool)
                    }
                });
            }

            body["tools"] = toolArray;
        }

        return body;
    }

    /// <summary>One message in OpenAI's real response "choices[].message" shape.</summary>
    private sealed record OpenAiChatMessage(
        [property: JsonPropertyName("role")] string? Role,
        [property: JsonPropertyName("content")] string? Content,
        [property: JsonPropertyName("tool_calls")] OpenAiToolCall[]? ToolCalls = null);

    /// <summary>One tool call in a response message.</summary>
    private sealed record OpenAiToolCall(
        [property: JsonPropertyName("id")] string? Id,
        [property: JsonPropertyName("function")] OpenAiFunctionCall? Function);

    /// <summary>The function part of a response tool call; Arguments is a JSON string.</summary>
    private sealed record OpenAiFunctionCall(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("arguments")] string? Arguments);

    /// <summary>The real response envelope shape for POST /v1/chat/completions.</summary>
    private sealed record OpenAiChatCompletionResponse(
        [property: JsonPropertyName("choices")] OpenAiChoice[]? Choices,
        [property: JsonPropertyName("usage")] OpenAiUsage? Usage);

    /// <summary>One entry of OpenAI's real "choices" array.</summary>
    private sealed record OpenAiChoice([property: JsonPropertyName("message")] OpenAiChatMessage? Message);

    /// <summary>OpenAI's real token-usage shape.</summary>
    private sealed record OpenAiUsage(
        [property: JsonPropertyName("prompt_tokens")] int PromptTokens,
        [property: JsonPropertyName("completion_tokens")] int CompletionTokens,
        [property: JsonPropertyName("prompt_tokens_details")] OpenAiPromptTokensDetails? PromptTokensDetails = null);

    /// <summary>OpenAI's optional prompt_tokens_details block; only the cached count is read.</summary>
    private sealed record OpenAiPromptTokensDetails([property: JsonPropertyName("cached_tokens")] int? CachedTokens);
}
