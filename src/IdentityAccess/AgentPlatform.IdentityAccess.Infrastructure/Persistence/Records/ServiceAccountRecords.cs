// File: ServiceAccountRecords.cs
// EF-mapped views of tenancy.ServiceAccounts and tenancy.ServiceAccountPermissions (migration 0040). The service
// permission catalogue (tenancy.ServicePermissions) is never read at request time: the foreign key from
// ServiceAccountPermissions guarantees every granted code exists there, so the grant table alone answers the check.

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence.Records;

/// <summary>One row of <c>tenancy.ServiceAccounts</c>.</summary>
public sealed class ServiceAccountRecord
{
    /// <summary>Primary key.</summary>
    public Guid ServiceAccountId { get; set; }

    /// <summary>The unique client id a validated service token maps to.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>Whether the account may act.</summary>
    public bool IsActive { get; set; }
}

/// <summary>One row of <c>tenancy.ServiceAccountPermissions</c>: an account holding a service permission code.</summary>
public sealed class ServiceAccountPermissionRecord
{
    /// <summary>Part of the composite key: the account.</summary>
    public Guid ServiceAccountId { get; set; }

    /// <summary>Part of the composite key: the granted <c>svc.*</c> code.</summary>
    public string PermissionCode { get; set; } = string.Empty;
}
