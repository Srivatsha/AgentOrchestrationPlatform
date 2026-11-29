// File: SecretsOnlyRedactionFilter.cs
// The secrets-only redactor for queue item data (owner decision 2026-11-29). It reuses the secret patterns of DefaultRedactionFilter (no second pattern list that could drift)
// and simply skips the email step. Not registered as IRedactionFilter, so nothing but the queue data paths can receive it by accident.

using AgentPlatform.Observability.Application.Interfaces;

namespace AgentPlatform.Observability.Application.Services;

/// <summary>Masks secrets, tokens, keys and card-like digit runs; keeps email addresses and other personal data as written.</summary>
public sealed class SecretsOnlyRedactionFilter : ISecretsOnlyRedactionFilter
{
    private static readonly DefaultRedactionFilter Inner = new();

    /// <summary>Redacts secrets from the text, leaving email addresses intact.</summary>
    /// <param name="content">The raw text. Null or empty returns unchanged.</param>
    /// <returns>The text with secrets replaced by fixed placeholders.</returns>
    /// <remarks>Steps: delegate to the shared secret patterns (DefaultRedactionFilter.RedactSecrets); the email step is not part of them.</remarks>
    public string Redact(string content) => Inner.RedactSecrets(content);
}
