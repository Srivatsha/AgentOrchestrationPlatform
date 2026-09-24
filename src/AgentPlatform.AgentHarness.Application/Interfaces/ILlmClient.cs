// File: the Harness's own port onto the LLM Gateway - component-technical-specification.md §8
// names this interface in prose only (the SOLID/DIP bullet "the Harness depends on ILlmClient
// (implemented by the LLM Gateway)... never on a concrete model SDK", and RunTurnAsync's Steps,
// step 3: "Call ILlmClient.CompleteAsync"), without a §8 "Core contracts" C# block defining it.
// §9's own Core contracts block fixes the Gateway's real entry point instead:
//
//     Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct);
//     // (ILlmGateway.CompleteAsync, component-technical-specification.md §9)
//
// This chunk cannot reference build-llm-gateway's own Application assembly directly (that would
// violate DIP exactly as §8 forbids - "never on a concrete model SDK", and more generally no
// chunk depends on another Tier 2 chunk's implementation, only its already-fixed contract per
// master-build-orchestrator/SKILL.md point 3). So ILlmClient is this component's own Application
// port, method-for-method identical to §9's ILlmGateway.CompleteAsync, that whatever composition
// root wires this component up (build-agent-runner-executor, eventually) adapts the real
// ILlmGateway onto — the same "each side of a Tier-2-to-Tier-2 boundary owns its own port,
// shaped to match" resolution already used, without escalation, by build-workflow-registry
// (IWorkflowVersionReader) and build-credential-broker (ISecretIssuer/ISecretRevoker) — see this
// chunk's own ledger entry for the recorded reasoning.

using AgentPlatform.AgentHarness.Application.Models;

namespace AgentPlatform.AgentHarness.Application.Interfaces;

/// <summary>The Harness's port onto the LLM Gateway — never a concrete provider SDK.</summary>
public interface ILlmClient
{
    /// <summary>
    /// Sends one completion request through whatever implements the LLM Gateway's routing,
    /// rate-limiting, redaction, and budget-enforcement pipeline (component-technical-specification.md
    /// §9), and returns its normalized response.
    /// </summary>
    /// <param name="request">The normalized request to send.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The Gateway's normalized response.</returns>
    Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct);
}
