// File: the primary port this whole chunk exists to deliver - component-technical-specification.md
// §8's IAgentHarness, signature and Steps text reproduced verbatim. AgentPlatform.AgentHarness.Application.Services.AgentHarnessService
// is the one implementation shipped by this chunk.
//
// IMPORTANT — do not confuse this with the workflow graph's own loop-back edges: RunTurnAsync's
// internal "loop back to step 4" (see Steps below) is entirely local to one call, for one node,
// for one agent turn sequence. It never crosses a node boundary and knows nothing about which
// graph node runs next - that decision belongs exclusively to build-agent-runner-executor's
// graph interpreter (the same mechanism the walking skeleton's GraphWalkerService/
// WorkflowOrchestration established in Tier 0), which calls into RunTurnAsync from inside a
// single node's execution and treats it as an opaque, non-looping unit of work. A HarnessRequest/
// HarnessResult pair never carries a "next node" or "loop-back edge" concept — see those types'
// own file headers for the same note from the other side.

using AgentPlatform.AgentHarness.Application.Dtos;

namespace AgentPlatform.AgentHarness.Application.Interfaces;

/// <summary>Drives the assemble → call → parse → invoke loop for one agent turn sequence.</summary>
public interface IAgentHarness
{
    /// <summary>
    /// Runs one agent turn sequence to completion: repeatedly assembling a prompt, calling the
    /// model, parsing any requested tool calls, and invoking them, until the model returns a
    /// final answer or the iteration ceiling is reached.
    /// </summary>
    /// <param name="request">The node's input for this turn sequence — see <see cref="HarnessRequest"/>.</param>
    /// <param name="ct">Cancellation token observed between iterations and by the underlying LLM/tool calls.</param>
    /// <returns>The outcome of the turn sequence — see <see cref="HarnessResult"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Load current context via IContextStore; if it exceeds the
    ///    configured token budget, invoke IContextCompactor before
    ///    building the next prompt — never send an over-budget prompt.
    /// 2. Build the prompt via IPromptAssembler (stable content — system
    ///    instructions, tool schemas, knowledge — first; volatile content
    ///    last, to maximize prompt-cache hits at the Gateway).
    /// 3. Call ILlmClient.CompleteAsync; on a rate-limit response, the
    ///    Gateway itself handles backoff — the Harness simply awaits.
    /// 4. Parse the response via IToolCallParser. If it contains tool
    ///    calls, invoke each via IToolInvoker, append results to context,
    ///    and loop back to step 1 (this is the agent's own internal
    ///    loop — distinct from the workflow graph's loop-back edges).
    /// 5. If the response is a final answer (no tool calls), append it
    ///    to context and return control to the calling INodeExecutor.
    /// 6. Enforce a max-tool-call-iterations ceiling independent of any
    ///    model-side stopping behavior, as a cost and runaway-loop guard.
    /// </remarks>
    Task<HarnessResult> RunTurnAsync(HarnessRequest request, CancellationToken ct);
}
