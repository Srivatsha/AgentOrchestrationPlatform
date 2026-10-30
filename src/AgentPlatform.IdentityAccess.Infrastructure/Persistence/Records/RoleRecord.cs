// File: RoleRecord.cs
// EF-mapped view of the real, already-migrated tenancy.Roles table (0002_Tenancy.sql) - owned by
// build-multitenancy-library; this component reads and attaches new RolePermissions rows to it, but
// never inserts/renames any of its four pre-existing rows (see
// 0015_IdentityAccess_PermissionsAndRolePermissions.sql's own header).

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence.Records;

/// <summary>Read/attach-only view of one row in <c>tenancy.Roles</c>.</summary>
public sealed class RoleRecord
{
    /// <summary>Primary key.</summary>
    public Guid RoleId { get; set; }

    /// <summary>The role's unique name, e.g. "Admin" or "Project Owner".</summary>
    public string Name { get; set; } = string.Empty;
}
