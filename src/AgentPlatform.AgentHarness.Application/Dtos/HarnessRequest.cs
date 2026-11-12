// File: the input to IAgentHarness.RunTurnAsync - one node's worth of work for one agent turn
// sequence. Deliberately carries nothing resembling a "next node" or graph position: a
// HarnessRequest describes a single node's own reasoning task in isolation, never where the
// workflow graph goes afterward (that decision is build-agent-runner-executor's graph
// interpreter's alone, per this chunk's Do-not list and IAgentHarness.cs's own header note).

using AgentPlatform.AgentHarness.Domain.ValueObjects;

namespace AgentPlatform.AgentHarness.Application.Dtos;

/// <summary>The input to one <see cref="Interfaces.IAgentHarness.RunTurnAsync"/> call.</summary>
/// <param name="RunId">The orchestration run this turn sequence belongs to.</param>
/// <param name="NodeId">The single graph node this turn sequence belongs to.</param>
/// <param name="TenantId">The owning tenant.</param>
/// <param name="SystemInstructions">
/// The node's static system instructions. Supplied fresh to <see cref="Interfaces.IPromptAssembler"/>
/// on every iteration — never stored as a context turn, so it can never need compaction.
/// </param>
/// <param name="TaskInput">
/// The node's task input for this turn sequence (e.g. the original task instructions). Seeded
/// into a new context as a pinned turn, so it survives every compaction pass regardless of how
/// long the turn sequence runs — see <see cref="Services.AgentHarnessService"/>'s remarks.
/// </param>
/// <param name="ToolSchemas">The tool schemas available to this node.</param>
/// <param name="Budget">The token budget this turn sequence must respect.</param>
/// <param name="Agent">Optional agent-run settings (tool binding, model alias, iteration ceiling). Null for harness.turn, which behaves exactly as before.</param>
public sealed record HarnessRequest(
    Guid RunId,
    string NodeId,
    Guid TenantId,
    string SystemInstructions,
    string TaskInput,
    IReadOnlyList<string> ToolSchemas,
    TokenBudget Budget,
    HarnessAgentOptions? Agent = null);
