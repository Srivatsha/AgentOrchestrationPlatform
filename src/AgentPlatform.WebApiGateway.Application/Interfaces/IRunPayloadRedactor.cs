// File: IRunPayloadRedactor.cs
// The Gateway's redaction ports (component-technical-specification.md section 22, "Redaction").
//   IRunTextRedactionFilter  the Gateway-owned seam onto the shared Observability IRedactionFilter
//                            (section 13). Application cannot reference another component's
//                            Application project, so Infrastructure supplies an adapter that adds no
//                            pattern of its own - the same pattern as the LLM Gateway's IPromptRedactor.
//   IRunPayloadRedactor      what the Gateway's response builders call: JSON-aware, fail closed.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Redacts sensitive substrings out of free text; implemented over the shared Observability filter.</summary>
public interface IRunTextRedactionFilter
{
    /// <summary>Returns <paramref name="content"/> with sensitive substrings replaced by placeholders.</summary>
    /// <param name="content">The raw text.</param>
    /// <returns>The redacted text.</returns>
    string Redact(string content);
}

/// <summary>Redacts run data (inputs, outputs, messages) before it leaves the Gateway in a response.</summary>
public interface IRunPayloadRedactor
{
    /// <summary>
    /// Redacts one run-data field. JSON stays valid JSON (sensitive property values become
    /// <c>"[REDACTED]"</c>, other strings go through the shared filter); anything else is treated as
    /// plain text. Fails closed: if redaction cannot be completed the result is <c>null</c>, never the raw value.
    /// </summary>
    /// <param name="payload">The raw field, or null.</param>
    /// <returns>The redacted field; null when the input is null or redaction failed.</returns>
    string? Redact(string? payload);
}
