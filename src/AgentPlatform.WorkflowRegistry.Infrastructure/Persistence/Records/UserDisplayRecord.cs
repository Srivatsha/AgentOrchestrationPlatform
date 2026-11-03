// File: UserDisplayRecord.cs
// Read-only projection of the two columns of tenancy.Users the version-history panel needs to show
// "who" instead of a raw GUID. tenancy.Users is a global identity table this component never
// writes; it is mapped keyless-and-view-like so EF never tries to insert or update it. Callers
// only ever look up ids that already came from tenant-filtered registry rows, so this does not
// widen what a tenant can learn about other tenants' users.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

/// <summary>Read-only view of one <c>tenancy.Users</c> row.</summary>
public sealed class UserDisplayRecord
{
    /// <summary>The user's id.</summary>
    public Guid UserId { get; set; }

    /// <summary>The user's display name.</summary>
    public string DisplayName { get; set; } = string.Empty;
}
