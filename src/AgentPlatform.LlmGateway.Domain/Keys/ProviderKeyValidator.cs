// File: ProviderKeyValidator.cs
// Pure input validation for a submitted provider API key. The rules keep a mistyped paste (spaces,
// newlines, a stray quote) from being stored and keep "last 4" from revealing most of a short key.
// Messages state the rule only; they never echo the value.

using AgentPlatform.LlmGateway.Domain.Exceptions;

namespace AgentPlatform.LlmGateway.Domain.Keys;

/// <summary>Validates provider API key input and derives its display aid.</summary>
public static class ProviderKeyValidator
{
    /// <summary>Shortest accepted key; keeps the last four characters a small part of the key.</summary>
    public const int MinLength = 16;

    /// <summary>Longest accepted key.</summary>
    public const int MaxLength = 512;

    /// <summary>Checks a key and a provider id; throws a value-free exception when either is not acceptable.</summary>
    /// <param name="providerId">The provider the key is for.</param>
    /// <param name="apiKey">The submitted key.</param>
    /// <remarks>
    /// Steps:
    /// 1. The provider must be known and must use a key (the fake provider does not).
    /// 2. The key must be present, between MinLength and MaxLength characters, with no whitespace or control characters.
    /// </remarks>
    public static void Validate(string? providerId, string? apiKey)
    {
        if (!LlmProviders.IsKnown(providerId))
        {
            throw new InvalidProviderKeyException("The provider id is not a known provider.");
        }

        if (!LlmProviders.RequiresApiKey(providerId!))
        {
            throw new InvalidProviderKeyException("That provider does not use an API key.");
        }

        if (string.IsNullOrEmpty(apiKey))
        {
            throw new InvalidProviderKeyException("The API key must not be empty.");
        }

        if (apiKey.Length < MinLength || apiKey.Length > MaxLength)
        {
            throw new InvalidProviderKeyException($"The API key must be between {MinLength} and {MaxLength} characters.");
        }

        foreach (var c in apiKey)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c))
            {
                throw new InvalidProviderKeyException("The API key must not contain whitespace or control characters.");
            }
        }
    }

    /// <summary>Returns the last four characters of an already validated key, the only display aid kept.</summary>
    /// <param name="apiKey">A key that passed <see cref="Validate"/>.</param>
    /// <returns>The final four characters.</returns>
    public static string Last4(string apiKey) => apiKey[^4..];
}
