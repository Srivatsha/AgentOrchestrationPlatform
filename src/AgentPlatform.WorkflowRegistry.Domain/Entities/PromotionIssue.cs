// File: PromotionIssue.cs
// One reason a version cannot be promoted, as a stable code plus text for a person.

namespace AgentPlatform.WorkflowRegistry.Domain.Entities;

/// <summary>One problem that blocks promoting a version.</summary>
/// <param name="Code">Stable identifier, for example <c>CYCLE_NO_EXIT</c>.</param>
/// <param name="Message">What is wrong, written for the person fixing it.</param>
/// <param name="NodeId">The node concerned, when there is one.</param>
public sealed record PromotionIssue(string Code, string Message, string? NodeId = null);
