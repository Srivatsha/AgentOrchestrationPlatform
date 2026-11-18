// File: RoleRecord.cs
// Read-only view of tenancy.Roles (data-model-specification.md's tenancy schema, seeded rows:
// Viewer, Author, Approver, Admin) - read only to translate an AssigneeRule's "role:<name>" text
// into the RoleId tenancy.TenantUserRoles actually keys on.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>Read-only view of one row in <c>tenancy.Roles</c>.</summary>
public sealed class RoleRecord
{
    /// <summary>Primary key.</summary>
    public Guid RoleId { get; set; }

    /// <summary>The role's unique name, e.g. "Admin".</summary>
    public string Name { get; set; } = string.Empty;
}
