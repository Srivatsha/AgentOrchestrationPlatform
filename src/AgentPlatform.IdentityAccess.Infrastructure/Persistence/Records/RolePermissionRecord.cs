// File: RolePermissionRecord.cs
// EF-mapped view of tenancy.RolePermissions - owned by this component
// (0015_IdentityAccess_PermissionsAndRolePermissions.sql). Composite key (RoleId, PermissionId)
// mirrored exactly from that table's real DDL - no non-key attribute besides the key itself, so 2NF
// is trivially satisfied (data-model-specification.md §5.1's own rationale for every
// composite-key table in this schema).

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence.Records;

/// <summary>One row in <c>tenancy.RolePermissions</c>: a persona (role) granting a permission.</summary>
public sealed class RolePermissionRecord
{
    /// <summary>Part of the composite primary key - the granting persona.</summary>
    public Guid RoleId { get; set; }

    /// <summary>Part of the composite primary key - the granted permission.</summary>
    public Guid PermissionId { get; set; }
}
