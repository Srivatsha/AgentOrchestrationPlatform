// File: UserRecord.cs
// Read-only view of the columns this component needs from tenancy.Users
// (data-model-specification.md's tenancy schema) - a global identity table this component never
// writes to, read only to resolve an AssigneeRule's "user:<guid>" form and to fetch a resolved
// assignee's contact details for notification.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>Read-only view of one row in <c>tenancy.Users</c>.</summary>
public sealed class UserRecord
{
    /// <summary>Primary key.</summary>
    public Guid UserId { get; set; }

    /// <summary>The user's email address, used by the email notification channel.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>The user's display name, used in notification bodies.</summary>
    public string DisplayName { get; set; } = string.Empty;
}
