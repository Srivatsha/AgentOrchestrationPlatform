// File: SecretAssetRules.cs
// build-asset-secrets (revision 1): the one place that says how short a secret Text value may be. The Gateway
// masks a secret out of run payloads by matching its text, and a very short value (a few characters) would
// match inside ordinary words and shred every payload, so it is refused at write time and the Gateway's masker
// withholds a whole payload rather than mask a short value it meets in an older run. The Gateway keeps its own
// copy of the number (RunSecretMasker.MinimumSecretLength) because components do not reference each other.

namespace AgentPlatform.AssetsService.Domain.ValueObjects;

/// <summary>Rules for secret Text assets that do not depend on any storage.</summary>
public static class SecretAssetRules
{
    /// <summary>The fewest characters a secret Text value may have.</summary>
    public const int MinimumValueLength = 8;

    /// <summary>The caller-safe message for a secret value that is too short (never contains the value).</summary>
    public const string TooShortMessage = "A secret value must be at least 8 characters.";

    /// <summary>True when <paramref name="value"/> is long enough to be a secret value.</summary>
    /// <param name="value">The candidate value; null counts as too short.</param>
    public static bool IsLongEnough(string? value) => value is not null && value.Length >= MinimumValueLength;
}
