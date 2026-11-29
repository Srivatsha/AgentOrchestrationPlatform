// File: ISecretsOnlyRedactionFilter.cs
// A redaction seam for queue item DATA (owner decision 2026-11-29): the text a business author puts in a queue item (result, reporting fields, input fields) may hold
// personal data such as an email address, and that must be kept as written so the item is useful and exportable. Secrets, tokens, keys and long token-like strings are
// still masked. This is a standalone interface (it does NOT extend IRedactionFilter), so a host cannot pass it where the full filter used for logs, telemetry, prompts
// and run step details is expected: mixing the two is a compile error.

namespace AgentPlatform.Observability.Application.Interfaces;

/// <summary>
/// A redaction filter that masks secrets (bearer/basic credentials, JWTs, provider API keys, URL passwords, secret-named assignments and URL parameters, card-like digit runs)
/// but leaves personal data such as email addresses alone. Use it only for queue item data, never for logs, telemetry, prompts or run step details.
/// </summary>
public interface ISecretsOnlyRedactionFilter
{
    /// <summary>Masks secrets in the text, leaving email addresses intact.</summary>
    /// <param name="content">The raw text. Null or empty returns unchanged.</param>
    /// <returns>The text with secrets replaced by fixed placeholders.</returns>
    string Redact(string content);
}
