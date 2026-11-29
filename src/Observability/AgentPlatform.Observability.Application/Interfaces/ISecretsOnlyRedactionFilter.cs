// File: ISecretsOnlyRedactionFilter.cs
// A redaction seam for queue item DATA (owner decision 2026-11-29): the text a business author puts in a queue item (result, reporting fields, input fields) may hold
// personal data such as an email address, and that must be kept as written so the item is useful and exportable. Secrets, tokens, keys and long token-like strings are
// still masked. This is a separate type so a host cannot mix it up with the full filter used for logs, telemetry, prompts and run step details (IRedactionFilter).

namespace AgentPlatform.Observability.Application.Interfaces;

/// <summary>
/// A redaction filter that masks secrets (bearer/basic credentials, JWTs, provider API keys, secret-named assignments and URL parameters, card-like digit runs)
/// but leaves personal data such as email addresses alone. Use it only for queue item data, never for logs, telemetry, prompts or run step details.
/// </summary>
public interface ISecretsOnlyRedactionFilter : IRedactionFilter
{
}
