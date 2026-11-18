// File: TenantUserRoleRecord.cs
// Read-only view of tenancy.TenantUserRoles (data-model-specification.md's tenancy schema) - the
// per-tenant role-membership table a "role:<name>" AssigneeRule resolves against. Composite
// primary key (TenantId, UserId, RoleId) mirrored exactly, per that table's own real DDL.

namespace AgentPlatform.ApprovalsHitl.Infrastructure.Persistence.Records;

/// <summary>Read-only view of one row in <c>tenancy.TenantUserRoles</c>.</summary>
public sealed class TenantUserRoleRecord
{
    /// <summary>Part of the composite primary key - the tenant this role grant applies within.</summary>
    public Guid TenantId { get; set; }

    /// <summary>Part of the composite primary key - the user holding the role.</summary>
    public Guid UserId { get; set; }

    /// <summary>Part of the composite primary key - FK to <c>tenancy.Roles</c>.</summary>
    public Guid RoleId { get; set; }
}
