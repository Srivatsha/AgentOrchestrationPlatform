// File: InvalidAssigneeRuleException.cs
// Thrown by AssigneeRule.Parse when hitl.ApprovalTasks.AssigneeRule's free-text column does not
// match either supported "user:<guid>" / "role:<name>" form - see AssigneeRule.cs's header.

namespace AgentPlatform.ApprovalsHitl.Domain.Exceptions;

/// <summary>Thrown when a raw <c>AssigneeRule</c> string cannot be parsed into a known kind.</summary>
public sealed class InvalidAssigneeRuleException : Exception
{
    /// <summary>The raw, unparseable text.</summary>
    public string RawRule { get; }

    /// <summary>Creates the exception for the given raw text.</summary>
    /// <param name="rawRule">The raw, unparseable <c>AssigneeRule</c> text.</param>
    public InvalidAssigneeRuleException(string rawRule)
        : base($"'{rawRule}' is not a valid assignee rule. Expected 'user:<guid>' or 'role:<name>'.")
    {
        RawRule = rawRule;
    }
}
