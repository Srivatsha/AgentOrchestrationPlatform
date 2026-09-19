// File: IRedactionFilter.cs
// The shared redaction contract referenced by component-technical-specification.md §13's
// Security checklist: "LLM spans carry redacted content only - the same redaction policy
// applied before the outbound call, applied again to what gets recorded." This interface
// (and its default implementation in Application/Services/DefaultRedactionFilter.cs) is
// exported publicly from this library specifically so build-llm-gateway can take a
// dependency on the exact same type for its own outbound redaction, rather than growing
// a second implementation that can drift from this one - see this chunk's Definition of
// Done: "verify this is actually shared code, not a second implementation."

namespace AgentPlatform.Observability.Application.Interfaces;

/// <summary>
/// Redacts sensitive content (secrets, credentials, PII-shaped substrings) out of free
/// text before it is logged, spanned, or sent to an LLM provider.
/// </summary>
public interface IRedactionFilter
{
    /// <summary>
    /// Returns a copy of <paramref name="content"/> with sensitive substrings replaced
    /// by fixed placeholder tokens. Idempotent - redacting already-redacted content
    /// is a no-op.
    /// </summary>
    /// <param name="content">The raw text to scan. Null or empty returns unchanged.</param>
    /// <returns>The redacted text.</returns>
    string Redact(string content);
}
