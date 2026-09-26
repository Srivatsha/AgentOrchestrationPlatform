// File: AssigneeRule.cs
// Structured parse of hitl.ApprovalTasks.AssigneeRule (NVARCHAR(200) - data-model-specification.md
// §4.4). The raw column is free text by schema design (a workflow author configures it as
// arbitrary "who approves this node" text), so this value object is this component's own
// convention for that text, not a schema requirement: "user:<guid>" names one specific
// tenancy.Users row directly; "role:<name>" names every user holding that tenancy.Roles.Name
// within the run's tenant. See AssigneeKind.cs's header for why "group:" is deliberately not
// supported - no group-membership table exists in the schema to resolve it against.

namespace AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.Exceptions;

/// <summary>
/// A parsed <c>hitl.ApprovalTasks.AssigneeRule</c> value - who is allowed to resolve a given
/// approval task.
/// </summary>
public readonly record struct AssigneeRule
{
    /// <summary>Whether this rule names one user or every holder of a role.</summary>
    public AssigneeKind Kind { get; }

    /// <summary>The raw identifier: a <see cref="Guid"/> string for <see cref="AssigneeKind.User"/>, or a role name for <see cref="AssigneeKind.Role"/>.</summary>
    public string Identifier { get; }

    /// <summary>Creates an already-validated rule. Use <see cref="Parse"/> for raw, untrusted input.</summary>
    /// <param name="kind">The rule's kind.</param>
    /// <param name="identifier">The kind-specific identifier; must not be null/blank.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="identifier"/> is null/blank.</exception>
    public AssigneeRule(AssigneeKind kind, string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier))
        {
            throw new ArgumentException("An assignee rule's identifier must not be null or blank.", nameof(identifier));
        }

        Kind = kind;
        Identifier = identifier;
    }

    /// <summary>Convenience factory for a role-based rule, used when building an override/escalation rule programmatically.</summary>
    /// <param name="roleName">The <c>tenancy.Roles.Name</c> value.</param>
    public static AssigneeRule Role(string roleName) => new(AssigneeKind.Role, roleName);

    /// <summary>Convenience factory for a single-user rule.</summary>
    /// <param name="userId">The specific user this rule names.</param>
    public static AssigneeRule ForUser(UserId userId) => new(AssigneeKind.User, userId.Value.ToString());

    /// <summary>
    /// Parses the raw <c>hitl.ApprovalTasks.AssigneeRule</c> column text into a structured rule.
    /// </summary>
    /// <param name="raw">The raw text, expected as <c>"user:&lt;guid&gt;"</c> or <c>"role:&lt;name&gt;"</c>.</param>
    /// <returns>The parsed rule.</returns>
    /// <exception cref="InvalidAssigneeRuleException">Thrown when <paramref name="raw"/> does not
    /// match either supported form - this fails loudly at task-creation time rather than silently
    /// resolving to an empty assignee set later.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Split on the first colon into a prefix and the remainder.
    /// 2. "user" - the remainder must parse as a non-empty Guid.
    /// 3. "role" - the remainder is used verbatim as the role name.
    /// 4. Anything else (including a bare "group:" rule, or malformed text) throws.
    /// </remarks>
    public static AssigneeRule Parse(string raw)
    {
        var separatorIndex = raw.IndexOf(':');
        if (separatorIndex <= 0 || separatorIndex == raw.Length - 1)
        {
            throw new InvalidAssigneeRuleException(raw);
        }

        var prefix = raw[..separatorIndex];
        var remainder = raw[(separatorIndex + 1)..];

        return prefix switch
        {
            "user" when Guid.TryParse(remainder, out var userGuid) && userGuid != Guid.Empty => new AssigneeRule(AssigneeKind.User, remainder),
            "role" => new AssigneeRule(AssigneeKind.Role, remainder),
            _ => throw new InvalidAssigneeRuleException(raw),
        };
    }

    /// <summary>Renders this rule back into its persisted <c>"kind:identifier"</c> form.</summary>
    public override string ToString() => Kind switch
    {
        AssigneeKind.User => $"user:{Identifier}",
        AssigneeKind.Role => $"role:{Identifier}",
        _ => throw new ArgumentOutOfRangeException(nameof(Kind), Kind, "Unknown AssigneeKind."),
    };
}
