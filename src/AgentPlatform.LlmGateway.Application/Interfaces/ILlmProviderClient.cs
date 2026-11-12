// File: ILlmProviderClient.cs
// Exact contract from component-technical-specification.md §9's Core contracts block, verbatim -
// this is the fixed interface every provider adapter (AnthropicMessagesLlmProviderClient,
// OpenAiChatCompletionsLlmProviderClient, FakeLlmProviderClient) implements, and the ONLY
// interface any component outside this Gateway's own Infrastructure/ExternalServices may ever
// see a concrete implementation of - per this chunk's Do-not list, no node executor or the Agent
// Harness may reference a provider SDK type directly.
//
// ISP note (per §9's SOLID text): this interface exposes only CompleteAsync - provider-specific
// extras like embeddings deliberately do not appear here, and would live on a separate optional
// interface if this platform ever needed them. §9's SOLID prose also mentions "StreamAsync" as
// part of the LSP guarantee, but the Core contracts code block itself defines only CompleteAsync;
// this implementation follows the literal fixed contract (CompleteAsync only), since Team Member
// guidance is explicit that interfaces "match the exact signatures already fixed... not free to
// redesign them for elegance" - adding an un-specified StreamAsync member would be exactly that
// kind of unrequested redesign. Flagged here, not silently reconciled, in case a future revision
// of §9 intends to add it.

using AgentPlatform.LlmGateway.Application.Dtos;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Normalized contract every model provider adapter implements.</summary>
public interface ILlmProviderClient
{
    /// <summary>This adapter's stable provider identifier (e.g. "anthropic", "openai"), used by routing tables and circuit-breaker state keys.</summary>
    string ProviderId { get; }

    /// <summary>
    /// Whether calls to this provider carry an API key resolved per call. True for every real provider; only the
    /// in-process fake overrides it to false so it never triggers key resolution.
    /// </summary>
    bool RequiresApiKey => true;

    /// <summary>
    /// Sends a normalized request to this provider and returns its normalized response.
    /// </summary>
    /// <param name="request">The (already redacted) outbound request.</param>
    /// <param name="ct">Propagates cancellation of the underlying network call.</param>
    /// <returns>The provider's normalized response.</returns>
    /// <exception cref="AgentPlatform.LlmGateway.Domain.Exceptions.LlmProviderCallException">
    /// Thrown on any provider-side failure (network fault, non-success HTTP status, malformed
    /// response, provider-reported rate limit) - every adapter normalizes its own failure shape
    /// into this one exception type so the Gateway's retry/circuit-breaker logic works identically
    /// regardless of provider, per §9's LSP note.
    /// </exception>
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct);
}
