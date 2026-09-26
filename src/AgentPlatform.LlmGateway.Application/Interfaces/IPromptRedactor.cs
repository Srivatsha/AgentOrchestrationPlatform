// File: IPromptRedactor.cs
// A thin, Gateway-local port over redaction, deliberately NOT the same type as
// AgentPlatform.Observability.Application.Interfaces.IRedactionFilter. This project (Application)
// may only reference its own Domain project per the Project structure convention, so it cannot
// import Observability.Application's IRedactionFilter type directly - the same "awkward seam"
// build-workflow-registry's own ledger entry documented for TenantId. The concrete adapter
// (Infrastructure/ExternalServices/ObservabilityPromptRedactorAdapter) implements this port by
// delegating every call, unchanged, straight to an injected real IRedactionFilter - no redaction
// logic is duplicated anywhere in this component, satisfying this chunk's Do-not list ("do not
// couple the redaction policy's implementation to any one exporter - build-observability-library
// needs the same filter, not a second copy of it") while keeping LlmGatewayService's own
// orchestration logic sitting in Application, not Infrastructure.

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>
/// Gateway-local redaction port. The shipped implementation is a pure pass-through adapter over
/// <c>AgentPlatform.Observability.Application.Interfaces.IRedactionFilter</c> - see this file's
/// header for why this type exists instead of referencing that interface directly.
/// </summary>
public interface IPromptRedactor
{
    /// <summary>
    /// Returns a copy of <paramref name="content"/> with sensitive substrings replaced by fixed
    /// placeholder tokens. Idempotent - redacting already-redacted content is a no-op.
    /// </summary>
    /// <param name="content">The raw text to scan. Null or empty returns unchanged.</param>
    /// <returns>The redacted text.</returns>
    string Redact(string content);
}
