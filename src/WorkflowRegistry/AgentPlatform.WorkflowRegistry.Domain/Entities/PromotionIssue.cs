// File: PromotionIssue.cs
// One reason a version cannot be promoted, as a stable code plus text for a person.

namespace AgentPlatform.WorkflowRegistry.Domain.Entities;

/// <summary>One problem that blocks promoting a version.</summary>
/// <param name="Code">Stable identifier, for example <c>CYCLE_NO_EXIT</c>.</param>
/// <param name="Message">What is wrong, written for the person fixing it.</param>
/// <param name="NodeId">The node concerned, when there is one.</param>
/// <param name="Field">The field concerned, when there is one (agent contracts: the input field or mapping path an AGENT_INPUT_MISMATCH is about, for example <c>subject.total</c>). Added after the first three members so existing callers are unchanged.</param>
public sealed record PromotionIssue(string Code, string Message, string? NodeId = null, string? Field = null);
