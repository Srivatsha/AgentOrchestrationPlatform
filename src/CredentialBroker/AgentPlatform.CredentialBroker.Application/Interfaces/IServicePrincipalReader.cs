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
}
