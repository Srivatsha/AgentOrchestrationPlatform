// File: IServicePrincipalReader.cs
// The Broker's read access to the service-principal tables (tenancy.ServiceAccounts, tenancy.ServiceAccountPermissions; migration 0040): is this
// client id a registered, ACTIVE service account that holds this svc.* permission? Fail-closed: any doubt answers false. The Api's authorization
// handler is the only caller; the user personas never apply here (a user token is refused before this is reached).

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

/// <summary>Answers service-account permission questions for the Broker's authorization.</summary>
public interface IServicePrincipalReader
{
    /// <summary>Tells whether an active service account with exactly this client id holds the given service permission.</summary>
    /// <param name="clientId">The client id from the validated token (matched exactly, case-sensitively).</param>
    /// <param name="permissionCode">A <c>svc.*</c> permission code, for example <c>svc.credentials.lease</c>.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True only for an active account that holds the permission.</returns>
    Task<bool> HoldsPermissionAsync(string clientId, string permissionCode, CancellationToken cancellationToken = default);

    /// <summary>Tells why a client id does or does not hold a permission, and which account it is (the audit reason code and the audit service account id).</summary>
    /// <param name="clientId">The client id from the token.</param>
    /// <param name="permissionCode">A <c>svc.*</c> permission code.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Unknown (no account), Inactive, PermissionMissing or Granted, with the account id when an account exists. A failed lookup answers Unknown.</returns>
    Task<ServiceAccountStanding> GetStandingAsync(string clientId, string permissionCode, CancellationToken cancellationToken = default);
}

/// <summary>The standing of a service account for one permission, with its id when an account exists.</summary>
/// <param name="Status">The standing.</param>
/// <param name="ServiceAccountId">The account id, or null when no account has the client id.</param>
public sealed record ServiceAccountStanding(ServiceAccountStatus Status, Guid? ServiceAccountId);

/// <summary>The status part of a <see cref="ServiceAccountStanding"/>.</summary>
public enum ServiceAccountStatus
{
    /// <summary>No account has this client id.</summary>
    Unknown,

    /// <summary>The account exists but is inactive.</summary>
    Inactive,

    /// <summary>The account is active but lacks the permission.</summary>
    PermissionMissing,

    /// <summary>The account is active and holds the permission.</summary>
    Granted,
}
