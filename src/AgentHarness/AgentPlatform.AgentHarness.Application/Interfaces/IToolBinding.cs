// File: IToolBinding.cs
// The per-request tool allow-list and dispatcher an agent run hands the Harness. It exists so a
// caller that pins a fixed tool set (the agent.invoke node) can make the Harness itself refuse any
// tool name outside that set BEFORE the call goes anywhere, instead of trusting whatever the model
// names. A plain harness.turn request carries no binding and keeps using the injected IToolInvoker
// exactly as before.
//
// Contract: the binding is built by the caller from a pinned, already-validated tool set. The
// Harness checks AllowedToolNames first; only a name on that list is ever passed to InvokeAsync,
// and the binding validates the arguments and decides everything that matters (connector,
// credential scope) from its own pinned data, never from the model's output.

using AgentPlatform.AgentHarness.Application.Models;

namespace AgentPlatform.AgentHarness.Application.Interfaces;

/// <summary>A caller-supplied, per-request allow-list of tools plus the dispatcher that serves them.</summary>
public interface IToolBinding
{
    /// <summary>The exact tool names the model may call in this request. Anything else is refused by the Harness before dispatch.</summary>
    IReadOnlyCollection<string> AllowedToolNames { get; }

    /// <summary>
    /// Serves one allow-listed tool call. A call whose arguments fail validation returns a failed
    /// result with <see cref="ToolInvocationErrorKind.Refused"/> and never reaches a connector.
    /// </summary>
    /// <param name="request">The call, whose tool name the Harness has already checked against <see cref="AllowedToolNames"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The outcome, with a structured JSON body on failure so the model can read why.</returns>
    Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct);
}
