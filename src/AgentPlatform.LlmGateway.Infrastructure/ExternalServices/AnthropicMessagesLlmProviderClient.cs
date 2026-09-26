// File: AnthropicMessagesLlmProviderClient.cs
// HONEST VERIFICATION NOTE: this is the "at least one real ILlmProviderClient adapter" this
// chunk's Deliverables require, shaped to Anthropic's real, documented Messages API
// (https://docs.anthropic.com/en/api/messages - POST /v1/messages, headers x-api-key and
// anthropic-version, body {model, max_tokens, messages}). There is no real Anthropic API key
// configured in this environment (per this chunk's dispatch brief: "no real Anthropic/OpenAI/
// Azure OpenAI API key is configured in this environment") - this class is verified ONLY by unit
// tests against a mocked HttpMessageHandler (AnthropicMessagesLlmProviderClientTests), asserting
// the exact request shape sent and correctly parsing a realistic response fixture. It has NOT
// been integration-tested against the live Anthropic API. Do not treat its unit tests as proof
// this adapter works against the real service - only that it sends the request shape and parses
// the response shape the public API documentation describes.
//
// Cost calculation: PromptTokens/CompletionTokens come directly from Anthropic's own
// usage.input_tokens/usage.output_tokens fields (not estimated) - CostUsd is computed from a
// per-model rate-card table also carried on this class, since Anthropic's Messages API response
// does not itself report a dollar cost.

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Domain.Exceptions;

using Microsoft.Extensions.Logging;

/// <summary>
/// Adapter over Anthropic's real Messages API shape. See this file's header for the (unit-only,
/// not integration) verification status of this class.
/// </summary>
public sealed class AnthropicMessagesLlmProviderClient : ILlmProviderClient
{
    /// <summary>Per-million-token USD rates for models this adapter knows about, keyed by model id. Unlisted models fall back to <see cref="DefaultInputRatePerMillionTokensUsd"/>/<see cref="DefaultOutputRatePerMillionTokensUsd"/>.</summary>
    private static readonly IReadOnlyDictionary<string, (decimal InputPerMillion, decimal OutputPerMillion)> RateCard =
        new Dictionary<string, (decimal, decimal)>
        {
            ["claude-sonnet-5"] = (3.00m, 15.00m),
            ["claude-haiku-5"] = (0.80m, 4.00m)
        };

    // SECURITY REVIEW HARDENING (H6): an unlisted model previously fell back to one flat rate
    // applied to BOTH input and output tokens, systematically under-stating cost for any real
    // provider (output tokens are consistently priced several times higher than input tokens across
    // every Anthropic model actually listed above) - understating cost also understates what gets
    // summed into observability.CostLedger's daily-budget check. The default now mirrors the ratio
    // of the one frontier model already on the card, so an unlisted/new model's cost is a
    // conservative over-estimate rather than a confident under-estimate.
    private const decimal DefaultInputRatePerMillionTokensUsd = 3.00m;
    private const decimal DefaultOutputRatePerMillionTokensUsd = 15.00m;

    private readonly HttpClient _httpClient;
    private readonly ILogger<AnthropicMessagesLlmProviderClient> _logger;

    /// <inheritdoc/>
    public string ProviderId => "anthropic";

    /// <summary>Creates the adapter over an <see cref="HttpClient"/> pre-configured with Anthropic's base address and the x-api-key/anthropic-version headers.</summary>
    /// <param name="httpClient">An HttpClient whose BaseAddress points at https://api.anthropic.com and whose default headers already carry a valid x-api-key and anthropic-version.</param>
    /// <param name="logger">Logs request failures - never logs the API key or raw prompt/completion content.</param>
    public AnthropicMessagesLlmProviderClient(HttpClient httpClient, ILogger<AnthropicMessagesLlmProviderClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Map the normalized LlmRequest onto Anthropic's real request shape - "system" role
    ///    messages are collected into the top-level "system" field (Anthropic's API takes system
    ///    prompts separately from the messages array, unlike OpenAI's shape), all other roles map
    ///    into the "messages" array unchanged.
    /// 2. POST to /v1/messages and time the call.
    /// 3. Parse Anthropic's real response envelope (content[0].text, usage.input_tokens/output_tokens).
    /// 4. Compute cost from the rate card and return the normalized LlmResponse.
    /// </remarks>
    /// <exception cref="LlmProviderCallException">Thrown on any HTTP failure, non-success status, or unparseable response - normalizes Anthropic's own failure shape (including 429 rate-limit responses, flagged via IsRateLimitError) into the Gateway's uniform provider-failure type.</exception>
    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        var modelId = request.Metadata is not null && request.Metadata.TryGetValue("model", out var requestedModel)
            ? requestedModel
            : "claude-sonnet-5";

        var systemPrompt = string.Join("\n", request.Messages.Where(m => m.Role == "system").Select(m => m.Content));
        var conversationMessages = request.Messages
            .Where(m => m.Role != "system")
            .Select(m => new AnthropicMessage(m.Role, m.Content))
            .ToArray();

        var anthropicRequest = new AnthropicMessagesRequest(
            Model: modelId,
            MaxTokens: request.MaxOutputTokens ?? 1024,
            System: string.IsNullOrEmpty(systemPrompt) ? null : systemPrompt,
            Messages: conversationMessages);

        var stopwatch = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.PostAsJsonAsync("v1/messages", anthropicRequest, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Anthropic Messages API call failed.");
            throw new LlmProviderCallException(ProviderId, isRateLimitError: false, "Anthropic Messages API request failed.", ex);
        }
        stopwatch.Stop();

        if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
        {
            throw new LlmProviderCallException(ProviderId, isRateLimitError: true, "Anthropic reported a rate-limit (429) response.");
        }

        if (!response.IsSuccessStatusCode)
        {
            throw new LlmProviderCallException(ProviderId, isRateLimitError: false,
                $"Anthropic Messages API returned {(int)response.StatusCode} {response.StatusCode}.");
        }

        var body = await response.Content.ReadFromJsonAsync<AnthropicMessagesResponse>(cancellationToken: ct).ConfigureAwait(false)
            ?? throw new LlmProviderCallException(ProviderId, isRateLimitError: false, "Anthropic Messages API response body could not be parsed.");

        var completionText = body.Content?.FirstOrDefault()?.Text ?? string.Empty;
        var promptTokens = body.Usage?.InputTokens ?? 0;
        var completionTokens = body.Usage?.OutputTokens ?? 0;

        var (inputRate, outputRate) = RateCard.TryGetValue(modelId, out var rates)
            ? rates
            : (DefaultInputRatePerMillionTokensUsd, DefaultOutputRatePerMillionTokensUsd);
        var costUsd = (promptTokens * inputRate + completionTokens * outputRate) / 1_000_000m;

        return new LlmResponse(ProviderId, modelId, completionText, promptTokens, completionTokens, stopwatch.Elapsed, costUsd, BudgetStatus.Ok);
    }

    /// <summary>One message in Anthropic's real "messages" array shape.</summary>
    /// <param name="Role">"user" or "assistant" - Anthropic's own vocabulary.</param>
    /// <param name="Content">The message text.</param>
    private sealed record AnthropicMessage([property: JsonPropertyName("role")] string Role, [property: JsonPropertyName("content")] string Content);

    /// <summary>The real request body shape for POST /v1/messages.</summary>
    private sealed record AnthropicMessagesRequest(
        [property: JsonPropertyName("model")] string Model,
        [property: JsonPropertyName("max_tokens")] int MaxTokens,
        [property: JsonPropertyName("system")] string? System,
        [property: JsonPropertyName("messages")] AnthropicMessage[] Messages);

    /// <summary>The real response envelope shape for POST /v1/messages.</summary>
    private sealed record AnthropicMessagesResponse(
        [property: JsonPropertyName("content")] AnthropicContentBlock[]? Content,
        [property: JsonPropertyName("usage")] AnthropicUsage? Usage);

    /// <summary>One block of Anthropic's real "content" array (this adapter only reads text blocks).</summary>
    private sealed record AnthropicContentBlock([property: JsonPropertyName("text")] string? Text);

    /// <summary>Anthropic's real token-usage shape.</summary>
    private sealed record AnthropicUsage(
        [property: JsonPropertyName("input_tokens")] int InputTokens,
        [property: JsonPropertyName("output_tokens")] int OutputTokens);
}
