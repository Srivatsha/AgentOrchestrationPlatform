// File: TenantUserRoleRecord.cs
// EF-mapped view of the real, already-migrated tenancy.TenantUserRoles table (0002_Tenancy.sql) -
// owned by build-multitenancy-library; this component is the one that gives its rows real meaning
// by attaching RolePermissions to the RoleIds they reference, and is the sole owner of writes
// against it going forward (IPersonaAssignmentStore). Composite key (TenantId, UserId, RoleId)
// mirrored exactly from that table's real DDL. Deliberately NOT marked IHasTenant / filtered by an
// ambient tenant - see IdentityAccessDbContext.cs's header for why every query against this table
// uses an explicit tenantId parameter instead, the same pattern build-approvals-hitl's own mapping
// of this identical table already established.

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence.Records;

/// <summary>One row in <c>tenancy.TenantUserRoles</c>: a user's persona assignment within a tenant.</summary>
public sealed class TenantUserRoleRecord
{
    /// <summary>Part of the composite primary key.</summary>
    public Guid TenantId { get; set; }

    /// <summary>Part of the composite primary key.</summary>
    public Guid UserId { get; set; }

    /// <summary>Part of the composite primary key - the assigned persona.</summary>
    public Guid RoleId { get; set; }
}
