// File: HumanApprovalNodeOptions.cs
// Strongly-typed view over an "approval.human" GraphNode's Properties bag - the sample workflow's
// "Human Approval" node (platform-flow-atlas.html §02). AssigneeRule is raw text in the
// "kind:identifier" form AgentPlatform.ApprovalsHitl.Domain.ValueObjects.AssigneeRule.Parse
// expects (e.g. "role:Approver") - this component never parses it itself, only forwards it, since
// build-approvals-hitl owns that vocabulary.
namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>Parses an <c>"approval.human"</c> node's <c>Properties</c> into strongly-typed fields.</summary>
public sealed class HumanApprovalNodeOptions
{
    /// <summary>Who may resolve this task, as raw <c>"kind:identifier"</c> text - forwarded verbatim to the real Approvals service.</summary>
    public string AssigneeRule { get; init; } = "role:Approver";

    /// <summary>How long, in minutes, the resolver has before the SLA monitor escalates. Default 1440 (24 hours).</summary>
    public int SlaWindowMinutes { get; init; } = 1440;

    /// <summary>
    /// Parses an <c>approval.human</c> node's <c>Properties</c> bag into a validated options instance.
    /// </summary>
    /// <param name="properties">The node's raw configuration.</param>
    /// <returns>The parsed options.</returns>
    public static HumanApprovalNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties) => new()
    {
        AssigneeRule = properties.TryGetValue("AssigneeRule", out var rule) && !string.IsNullOrWhiteSpace(rule) ? rule : "role:Approver",
        SlaWindowMinutes = properties.TryGetValue("SlaWindowMinutes", out var sla) && int.TryParse(sla, out var parsedSla) ? parsedSla : 1440
    };
}
