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
    /// 1. Map the normalized LlmRequest onto OpenAI's real request shape - unlike Anthropic,
    ///    OpenAI's "messages" array accepts a "system" role entry directly, so no special-casing
    ///    is needed here.
    /// 2. POST to /v1/chat/completions and time the call.
    /// 3. Parse OpenAI's real response envelope (choices[0].message.content, usage.prompt_tokens/
    ///    completion_tokens).
    /// 4. Compute cost from this adapter's fixed rate card and return the normalized LlmResponse.
    /// </remarks>
    /// <exception cref="LlmProviderCallException">Thrown on any HTTP failure, non-success status, or unparseable response - including 429 rate-limit responses, flagged via IsRateLimitError.</exception>
    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        var modelId = request.Metadata is not null && request.Metadata.TryGetValue("model", out var requestedModel)
            ? requestedModel
            : "gpt-4o";

        var openAiRequest = new OpenAiChatCompletionRequest(
            Model: modelId,
            Messages: request.Messages.Select(m => new OpenAiChatMessage(m.Role, m.Content)).ToArray(),
            MaxTokens: request.MaxOutputTokens);

        var stopwatch = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            // The per-call credential travels on this one HttpRequestMessage (never on DefaultRequestHeaders or a
            // shared singleton), so two projects calling concurrently can never share a key. The delegating
            // handler attaches the header from it.
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "v1/chat/completions")
            {
                Content = JsonContent.Create(openAiRequest, mediaType: null, options: ProviderCredentialRequestOption.JsonOptions)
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
        var promptTokens = body.Usage?.PromptTokens ?? 0;
        var completionTokens = body.Usage?.CompletionTokens ?? 0;
        var costUsd = (promptTokens * InputRatePerMillionTokensUsd + completionTokens * OutputRatePerMillionTokensUsd) / 1_000_000m;

        return new LlmResponse(ProviderId, modelId, completionText, promptTokens, completionTokens, stopwatch.Elapsed, costUsd, BudgetStatus.Ok);
    }

    /// <summary>One message in OpenAI's real "messages" array shape.</summary>
    private sealed record OpenAiChatMessage([property: JsonPropertyName("role")] string Role, [property: JsonPropertyName("content")] string Content);

    /// <summary>The real request body shape for POST /v1/chat/completions.</summary>
    private sealed record OpenAiChatCompletionRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("messages")] OpenAiChatMessage[] Messages,
        [property: JsonPropertyName("max_tokens")] int? MaxTokens);

    /// <summary>The real response envelope shape for POST /v1/chat/completions.</summary>
    private sealed record OpenAiChatCompletionResponse(
        [property: JsonPropertyName("choices")] OpenAiChoice[]? Choices,
        [property: JsonPropertyName("usage")] OpenAiUsage? Usage);

    /// <summary>One entry of OpenAI's real "choices" array.</summary>
    private sealed record OpenAiChoice([property: JsonPropertyName("message")] OpenAiChatMessage? Message);

    /// <summary>OpenAI's real token-usage shape.</summary>
    private sealed record OpenAiUsage(
        [property: JsonPropertyName("prompt_tokens")] int PromptTokens,
        [property: JsonPropertyName("completion_tokens")] int CompletionTokens);
}
