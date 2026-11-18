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
/// Adapter over Anthropic's real Messages API shape. See this file's header for the (unit-only,
/// not integration) verification status of this class.
/// </summary>
public sealed class AnthropicMessagesLlmProviderClient : ILlmProviderClient
{
    /// <summary>Per-million-token USD rates for models this adapter knows about, keyed by model id. Unlisted models fall back to <see cref="DefaultInputRatePerMillionTokensUsd"/>/<see cref="DefaultOutputRatePerMillionTokensUsd"/>.
    /// Updated 2026-10-31: keys corrected to the real model ids this environment's LlmRouting
    /// config actually resolves to (claude-sonnet-5-5/claude-haiku-5-5, not the earlier
    /// claude-sonnet-5/claude-haiku-5, which no routing table entry has ever pointed at) - a real
    /// call previously always missed this table and silently fell back to the generic default
    /// rate for both tiers, which would have understated the real cost difference the whole
    /// cheap-vs-frontier routing split exists to capture.</summary>
    private static readonly IReadOnlyDictionary<string, (decimal InputPerMillion, decimal OutputPerMillion)> RateCard =
        new Dictionary<string, (decimal, decimal)>
        {
            ["claude-sonnet-5-5"] = (3.00m, 15.00m),
            ["claude-haiku-5-5"] = (0.80m, 4.00m)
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
    /// 1. Map the normalized LlmRequest onto Anthropic's real request shape (see BuildRequestBody): "system" role
    ///    messages go to the top-level "system" field, typed tool definitions to "tools[].input_schema", assistant
    ///    tool calls to "tool_use" blocks, and consecutive "tool" messages to ONE user message of "tool_result" blocks.
    /// 2. POST to /v1/messages and time the call.
    /// 3. Parse Anthropic's real response envelope (text blocks, tool_use blocks, usage.input_tokens/output_tokens);
    ///    tool_use blocks become the normalized ToolCallsJson (malformed ones flagged, see ProviderToolCallSupport).
    /// 4. Compute cost from the rate card and return the normalized LlmResponse.
    /// </remarks>
    /// <exception cref="LlmProviderCallException">Thrown on any HTTP failure, non-success status, or unparseable response - normalizes Anthropic's own failure shape (including 429 rate-limit responses, flagged via IsRateLimitError) into the Gateway's uniform provider-failure type.</exception>
    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        // In practice always set: LlmGatewayService.CompleteAsync Step 4 unconditionally binds
        // Metadata["model"] from the resolved route before this client ever runs - this fallback
        // only guards a caller that somehow reaches this adapter directly, bypassing the Gateway.
        // DEFAULT BUMPED 2026-10-31: 1024 was too tight once tested against a real Claude 5 model
        // for the first time - see this method's own Step 3 comment on extended-thinking content
        // blocks consuming part of this same token budget before the actual text block even
        // starts. 4096 leaves real room for both on a "deep-reasoning"-tier call without the
        // response being cut off mid-thought (stop_reason "max_tokens") before any text block
        // appears at all.
        var modelId = request.Metadata is not null && request.Metadata.TryGetValue("model", out var requestedModel)
            ? requestedModel
            : "claude-sonnet-5-5";

        var requestBody = BuildRequestBody(request, modelId);

        var stopwatch = Stopwatch.StartNew();
        HttpResponseMessage response;
        try
        {
            // The per-call credential travels on this one HttpRequestMessage (never on DefaultRequestHeaders or a
            // shared singleton), so two projects calling concurrently can never share a key. The delegating
            // handler attaches the header from it.
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, "v1/messages")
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

        // REAL BUG FOUND 2026-10-31, once a real Claude 5 model was reached for the first time:
        // Anthropic's content array is not always one plain text block. A Claude 5 model returns
        // a "thinking" block FIRST (type "thinking", field "thinking", no "text" field) followed
        // by the actual "type":"text" block - confirmed directly against the live API. The
        // previous Content?.FirstOrDefault()?.Text silently grabbed the thinking block's null Text
        // field every time, so every real completion from a thinking-capable model came back as an
        // empty string despite CompletionTokens correctly reflecting real spend - the call
        // genuinely succeeded and genuinely cost money, but its answer was silently discarded.
        // Concatenating every "text"-typed block (never a "thinking"/"redacted_thinking"/other
        // block) is correct for both a thinking-enabled response (skip the thinking block, keep
        // the text block) and a plain, no-thinking response (exactly one text block, unchanged
        // behavior from before this fix).
        var completionText = string.Concat((body.Content ?? Array.Empty<AnthropicContentBlock>())
            .Where(b => b.Type == "text")
            .Select(b => b.Text ?? string.Empty));
        var toolCallsJson = ProviderToolCallSupport.Normalize((body.Content ?? Array.Empty<AnthropicContentBlock>())
            .Where(b => b.Type == "tool_use")
            .Select(b => new ProviderToolCallSupport.RawToolCall(
                b.Id, b.Name,
                b.Input is { ValueKind: not JsonValueKind.Undefined and not JsonValueKind.Null } input ? input.GetRawText() : null))
            .ToList());
        var promptTokens = body.Usage?.InputTokens ?? 0;
        var completionTokens = body.Usage?.OutputTokens ?? 0;

        var (inputRate, outputRate) = RateCard.TryGetValue(modelId, out var rates)
            ? rates
            : (DefaultInputRatePerMillionTokensUsd, DefaultOutputRatePerMillionTokensUsd);
        var costUsd = (promptTokens * inputRate + completionTokens * outputRate) / 1_000_000m;

        return new LlmResponse(ProviderId, modelId, completionText, promptTokens, completionTokens, stopwatch.Elapsed, costUsd, BudgetStatus.Ok, ToolCallsJson: toolCallsJson);
    }

    /// <summary>Builds the Anthropic Messages request body from the normalized request.</summary>
    /// <param name="request">The (already redacted) normalized request.</param>
    /// <param name="modelId">The resolved model id.</param>
    /// <returns>The JSON body.</returns>
    /// <remarks>
    /// Steps:
    /// 1. "system" messages are joined into the top-level "system" string; they are the only text that ever lands there.
    /// 2. Typed tool definitions become tools[] of { name, description, input_schema }.
    /// 3. A "user" message is { role, content: text }. An "assistant" message with tool calls is { role, content: [text?, tool_use...] }
    ///    with each call's input an object (an earlier malformed call is replaced by {}).
    /// 4. "tool" messages are held and written as ONE user message of tool_result blocks { tool_use_id, content, is_error? } when the next
    ///    non-tool message (or the end) is reached, which is the shape Anthropic requires after parallel tool calls.
    /// </remarks>
    private static JsonObject BuildRequestBody(LlmRequest request, string modelId)
    {
        var systemPrompt = string.Join("\n", request.Messages.Where(m => m.Role == LlmMessageRoles.System).Select(m => m.Content));
        var body = new JsonObject
        {
            ["model"] = modelId,
            ["max_tokens"] = request.MaxOutputTokens ?? 4096
        };
        if (!string.IsNullOrEmpty(systemPrompt))
        {
            body["system"] = systemPrompt;
        }

        if (request.Tools is { Count: > 0 } tools)
        {
            var toolArray = new JsonArray();
            foreach (var tool in tools)
            {
                toolArray.Add(new JsonObject
                {
                    ["name"] = tool.Name,
                    ["description"] = tool.Description,
                    ["input_schema"] = ProviderToolCallSupport.ParseSchema(tool)
                });
            }

            body["tools"] = toolArray;
        }

        var messages = new JsonArray();
        var pendingResults = new JsonArray();

        void FlushResults()
        {
            if (pendingResults.Count == 0)
            {
                return;
            }

            messages.Add(new JsonObject { ["role"] = "user", ["content"] = pendingResults });
            pendingResults = new JsonArray();
        }

        foreach (var message in request.Messages)
        {
            switch (message.Role)
            {
                case LlmMessageRoles.System:
                    break;
                case LlmMessageRoles.Tool:
                    var result = new JsonObject
                    {
                        ["type"] = "tool_result",
                        ["tool_use_id"] = message.ToolCallId ?? string.Empty,
                        ["content"] = message.Content
                    };
                    if (message.IsToolError)
                    {
                        result["is_error"] = true;
                    }

                    pendingResults.Add(result);
                    break;
                case LlmMessageRoles.Assistant when message.ToolCalls is { Count: > 0 } calls:
                    FlushResults();
                    var blocks = new JsonArray();
                    if (!string.IsNullOrEmpty(message.Content))
                    {
                        blocks.Add(new JsonObject { ["type"] = "text", ["text"] = message.Content });
                    }

                    foreach (var call in calls)
                    {
                        blocks.Add(new JsonObject
                        {
                            ["type"] = "tool_use",
                            ["id"] = call.Id,
                            ["name"] = call.Name,
                            ["input"] = ProviderToolCallSupport.ArgumentsForProvider(call.ArgumentsJson)
                        });
                    }

                    messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = blocks });
                    break;
                default:
                    FlushResults();
                    messages.Add(new JsonObject { ["role"] = message.Role, ["content"] = message.Content });
                    break;
            }
        }

        FlushResults();
        body["messages"] = messages;
        return body;
    }

    /// <summary>The real response envelope shape for POST /v1/messages.</summary>
    private sealed record AnthropicMessagesResponse(
        [property: JsonPropertyName("content")] AnthropicContentBlock[]? Content,
        [property: JsonPropertyName("usage")] AnthropicUsage? Usage);

    /// <summary>One block of Anthropic's real "content" array. Known real block types include
    /// "text" (this adapter's only interest), "thinking"/"redacted_thinking" (extended-thinking
    /// output, field "thinking" not "text" - deliberately NOT mapped here, so Text stays null and
    /// such a block is correctly skipped), and "tool_use" (the model's tool call: id, name, input
    /// object). Only the fields above are modeled; other block-specific fields are ignored.</summary>
    private sealed record AnthropicContentBlock(
        [property: JsonPropertyName("type")] string Type,
        [property: JsonPropertyName("text")] string? Text,
        [property: JsonPropertyName("id")] string? Id = null,
        [property: JsonPropertyName("name")] string? Name = null,
        [property: JsonPropertyName("input")] JsonElement? Input = null);

    /// <summary>Anthropic's real token-usage shape.</summary>
    private sealed record AnthropicUsage(
        [property: JsonPropertyName("input_tokens")] int InputTokens,
        [property: JsonPropertyName("output_tokens")] int OutputTokens);
}
