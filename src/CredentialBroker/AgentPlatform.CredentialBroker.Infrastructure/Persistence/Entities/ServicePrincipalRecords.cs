// File: ServicePrincipalRecords.cs
// Read-only EF Core shapes of tenancy.ServiceAccounts and tenancy.ServiceAccountPermissions (migration 0040), so the Broker can answer "is this
// client id an active service account holding this svc.* permission" itself. The tables are owned by the identity component; this component only
// reads them (and the database denies writes to the application role: migration 0041).

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Entities;

/// <summary>Read-only shape of one <c>tenancy.ServiceAccounts</c> row.</summary>
public sealed class ServiceAccountRecord
{
    /// <summary>Primary key.</summary>
    public Guid ServiceAccountId { get; set; }

    /// <summary>The client id a validated service token's <c>client_id</c> claim maps to.</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>Whether the account may be used; an inactive account is refused whatever its token says.</summary>
    public bool IsActive { get; set; }
}

/// <summary>Read-only shape of one <c>tenancy.ServiceAccountPermissions</c> row.</summary>
public sealed class ServiceAccountPermissionRecord
{
    /// <summary>The account holding the permission.</summary>
    public Guid ServiceAccountId { get; set; }

    /// <summary>The <c>svc.*</c> permission code.</summary>
    public string PermissionCode { get; set; } = string.Empty;
}
