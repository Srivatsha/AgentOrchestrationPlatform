// File: IPromptComplexityClassifier.cs
// Added 2026-10-31, per the user's own explicit request: "make sure there is an abstraction to
// the llm call... a router based on the prompt and route to the appropriate model based on the
// complexity." The routing abstraction itself already existed and is real (IModelRoutingPolicy ->
// ITenantRoutingTableProvider's config-driven fallback chains, keyed by ComplexityHint - see
// DefaultModelRoutingPolicy.cs) and model switching was already a pure config change (no code
// touches a model id directly outside appsettings' DefaultChainsByComplexityHint table). What was
// missing: every real caller (HarnessActionNodeOptions, AgentHarnessOptions) declares its
// ComplexityHint as a FIXED, intrinsic property of the node type ("classification" for a
// classification node, "deep-reasoning" for a reasoning node) - that works because a node's
// complexity tier is fixed by what kind of node it is. Workflow Studio's chat
// (WorkflowStudioChatController.cs) has no such intrinsic tier: every turn is the same generic
// "chat about this graph" call, but a one-line rename request and a "redesign this entire
// workflow" request are not equally complex. This port is the piece that actually looks at a
// prompt's content and picks a tier for a caller like that - the one case in this codebase where
// complexity cannot be known in advance from the call site alone.

using AgentPlatform.LlmGateway.Application.Dtos;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>
/// Classifies a conversation's complexity into one of this platform's established
/// <c>ComplexityHint</c> values ("classification" or "deep-reasoning" - see
/// <see cref="Dtos.LlmRequest.ComplexityHint"/>'s own doc comment for that vocabulary), for a
/// caller whose complexity is NOT already fixed by its own node/call-site type.
/// </summary>
public interface IPromptComplexityClassifier
{
    /// <summary>
    /// Classifies a conversation (already including any system-role context, such as an embedded
    /// workflow graph) into a <c>ComplexityHint</c>.
    /// </summary>
    /// <param name="messages">The full conversation so far, in order - the same shape that will
    /// become <see cref="LlmRequest.Messages"/>.</param>
    /// <returns>A <c>ComplexityHint</c> value already present in this platform's routing
    /// vocabulary ("classification" or "deep-reasoning"), never an invented third tier - so the
    /// same <c>LlmRouting:DefaultChainsByComplexityHint</c> table every other caller's hint
    /// resolves against already covers it.</returns>
    string Classify(IReadOnlyList<LlmMessage> messages);
}
