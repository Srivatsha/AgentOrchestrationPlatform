// File: LlmProviders.cs
// The provider ids the platform has a client for, and which of them need an API key. Adding a provider
// needs a new ILlmProviderClient implementation anyway, so the list is code, not configuration; routing
// rows and key rows are validated against it so a typo cannot create an entry nobody can ever call.

namespace AgentPlatform.LlmGateway.Domain;

/// <summary>The known LLM provider ids.</summary>
public static class LlmProviders
{
    /// <summary>Anthropic Messages API.</summary>
    public const string Anthropic = "anthropic";

    /// <summary>OpenAI Chat Completions API.</summary>
    public const string OpenAi = "openai";

    /// <summary>The deterministic in-process fake used in development and tests; needs no key.</summary>
    public const string Fake = "fake-provider";

    /// <summary>Every provider id a routing chain may name.</summary>
    public static readonly IReadOnlyList<string> All = new[] { Anthropic, OpenAi, Fake };

    /// <summary>Whether a provider id is one the platform knows.</summary>
    /// <param name="providerId">The id to test (case-sensitive, lower case).</param>
    /// <returns>True when known.</returns>
    public static bool IsKnown(string? providerId) => providerId is not null && All.Contains(providerId);

    /// <summary>Whether calls to the provider carry an API key. Only the fake provider is key-free.</summary>
    /// <param name="providerId">The provider id.</param>
    /// <returns>True when a key must be resolved before calling it.</returns>
    public static bool RequiresApiKey(string providerId) => providerId != Fake;
}
