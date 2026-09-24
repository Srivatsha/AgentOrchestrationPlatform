// File: the Harness's own port onto the Agent Toolkit - component-technical-specification.md §8
// names this interface in prose only (the SOLID/DIP bullet "IToolInvoker (implemented by the
// Toolkit)", and RunTurnAsync's Steps, step 4: "invoke each via IToolInvoker"), and §10's own DIP
// bullet describes it from the Toolkit's side ("the Harness's IToolInvoker depends on
// IToolConnector abstractions resolved from an IConnectorRegistry") without either section
// giving IToolInvoker itself a "Core contracts" C# block. §10 does fix the request/response
// shape a connector actually produces:
//
//     Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct);
//     // (IToolConnector.InvokeAsync, component-technical-specification.md §10)
//
// IToolInvoker is this component's own Application port, one call wide and shaped around that
// exact request/response pair, that hides which IConnectorRegistry/IToolConnector combination
// actually served the call — the Harness never knows or cares which connector technology
// handled a given tool name, matching §10's own OCP rationale. Recorded in this chunk's ledger
// entry alongside the identical ILlmClient resolution, for the same reason.

using AgentPlatform.AgentHarness.Application.Models;

namespace AgentPlatform.AgentHarness.Application.Interfaces;

/// <summary>The Harness's port onto the Agent Toolkit — never a concrete connector type.</summary>
public interface IToolInvoker
{
    /// <summary>
    /// Dispatches one tool call to whichever <c>IToolConnector</c> the Toolkit's connector
    /// registry resolves for the requested tool name, and returns its result.
    /// </summary>
    /// <param name="request">The tool call to invoke.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The tool's result, including error classification on failure.</returns>
    Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct);
}
