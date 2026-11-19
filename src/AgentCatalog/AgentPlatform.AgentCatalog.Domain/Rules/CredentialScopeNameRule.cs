// File: CredentialScopeNameRule.cs
// The ONE rule for a credential scope name (build-connector-credentials, CC-F10). The Credential Broker turns a scope name into a vault path segment and
// accepts only ASCII letters, digits and inner hyphens, at most 40 characters, starting and ending with a letter or digit (it lower-cases the name). A name
// the Broker would always refuse must never be saved, so every place that defines a scope name (connection revision, tool version, workflow promotion)
// applies this same rule and reports the same clear error. The check is made on the raw text, before any lower-casing, so characters such as the Kelvin
// sign (U+212A) that fold onto ASCII letters are refused rather than colliding with another name.

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>The shared credential scope name rule.</summary>
public static class CredentialScopeNameRule
{
    /// <summary>The longest scope name (the Broker's segment limit).</summary>
    public const int MaxLength = 40;

    /// <summary>The wording shown with a refusal, so every caller says the same thing.</summary>
    public const string Description = "A credential scope name must be 1 to 40 ASCII letters, digits or hyphens, starting and ending with a letter or digit (for example invoke or payments-read).";

    /// <summary>True when the name is acceptable to the Credential Broker.</summary>
    /// <param name="scopeName">The scope name as entered (not lower-cased).</param>
    /// <returns>True when well-formed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse null, empty and anything over the maximum length.
    /// 2. Every character must be an ASCII letter, digit or hyphen (tested per character on the raw text; no culture or case folding).
    /// 3. The first and last characters must not be a hyphen.
    /// </remarks>
    public static bool IsValid(string? scopeName)
    {
        if (string.IsNullOrEmpty(scopeName) || scopeName.Length > MaxLength)
        {
            return false;
        }

        foreach (var c in scopeName)
        {
            var ok = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-';
            if (!ok)
            {
                return false;
            }
        }

        return scopeName[0] != '-' && scopeName[^1] != '-';
    }
}
