// File: CredentialLoginContracts.cs
// Response bodies of the "logins by name" routes (build-browser-connection-wizard A4): api/v1/credential-logins. There is no request type: the write routes read their body by hand
// (CredentialLoginsController), so no username or password ever sits in a bound model. No response type has a username, password, vault path or secret name: ids, names, the target type
// and the derived scope name only.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>GET /api/v1/credential-logins/capabilities.</summary>
/// <param name="CanAdd">True when this platform has a login store.</param>
/// <param name="Reason">LOGIN_STORE_NOT_CONFIGURED when <paramref name="CanAdd"/> is false, else null.</param>
public sealed record CredentialLoginCapabilitiesHttpResponse(bool CanAdd, string? Reason);

/// <summary>One saved login (a Credential asset) in the list.</summary>
/// <param name="AssetId">The Credential asset id.</param>
/// <param name="Name">The asset name.</param>
/// <param name="ProjectId">The owning project, or null for a tenant-wide asset.</param>
/// <param name="TargetType">Browser, Relational or Mailbox.</param>
/// <param name="ScopeName">The credential scope name.</param>
/// <param name="ConnectionCount">How many of the tenant's connections use the login.</param>
/// <param name="ActiveConnectionCount">How many of the tenant's connections (archived ones too) have an Active revision that uses the login; above 0, replacing it needs connectors.publish (SE-L01).</param>
public sealed record SavedLoginHttpResponse(Guid AssetId, string Name, Guid? ProjectId, string TargetType, string ScopeName, int ConnectionCount, int ActiveConnectionCount);

/// <summary>201 of POST /api/v1/credential-logins.</summary>
/// <param name="AssetId">The new Credential asset id.</param>
/// <param name="LoginName">The asset name.</param>
/// <param name="TargetType">The derived target type.</param>
/// <param name="ScopeName">The derived scope name.</param>
public sealed record StoredLoginHttpResponse(Guid AssetId, string LoginName, string TargetType, string ScopeName);
