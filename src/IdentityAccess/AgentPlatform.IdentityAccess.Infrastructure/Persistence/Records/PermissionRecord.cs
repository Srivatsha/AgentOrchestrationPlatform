// File: PermissionRecord.cs
// EF-mapped view of tenancy.Permissions - owned by this component
// (0015_IdentityAccess_PermissionsAndRolePermissions.sql).

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence.Records;

/// <summary>One row in <c>tenancy.Permissions</c>: a fine-grained permission code.</summary>
public sealed class PermissionRecord
{
    /// <summary>Primary key.</summary>
    public Guid PermissionId { get; set; }

    /// <summary>The permission's unique code, e.g. "runs.view".</summary>
    public string Code { get; set; } = string.Empty;
}
