// File: CredentialLoginContracts.cs
// Response bodies of the "logins by name" routes (build-browser-connection-wizard A4; revision 3 of build-project-connections): api/v1/credential-logins. There is no request type: the create route reads
// its body by hand (CredentialLoginsController), and since revision 3 it refuses any value (the platform never takes a username or password). No response type has a username, password, vault path or
// physical secret name: ids, names, the target type, the derived scope name, the kind, the LOGICAL vault entry name and the secret field NAMES only.

namespace AgentPlatform.WebApiGateway.Api.Contracts;

/// <summary>GET /api/v1/credential-logins/capabilities.</summary>
/// <param name="CanAdd">True when the caller may add a login (decided by permissions only; no store is needed).</param>
/// <param name="Reason">A fixed code when <paramref name="CanAdd"/> is false, else null.</param>
public sealed record CredentialLoginCapabilitiesHttpResponse(bool CanAdd, string? Reason);

/// <summary>One saved login (a Credential asset) in the list.</summary>
/// <param name="AssetId">The Credential asset id.</param>
/// <param name="Name">The asset name.</param>
/// <param name="ProjectId">The owning project, or null for a tenant-wide asset.</param>
/// <param name="TargetType">Browser, Relational or Mailbox.</param>
/// <param name="ScopeName">The credential scope name.</param>
/// <param name="ConnectionCount">How many of the tenant's connections use the login.</param>
/// <param name="ActiveConnectionCount">How many of the tenant's connections (archived ones too) have an Active revision that uses the login; above 0, replacing it needs connectors.publish (SE-L01).</param>
/// <param name="Kind">UsernamePassword, Microsoft365App, ApiCredential, or null when not stated.</param>
/// <param name="KindLabel">The plain label of the kind (SQL login, Website login, Mailbox login, Microsoft 365 app, API credential, Credential).</param>
/// <param name="Vault">The latest vault presence check of the login's pair (status notChecked when none).</param>
public sealed record SavedLoginHttpResponse(Guid AssetId, string Name, Guid? ProjectId, string TargetType, string ScopeName, int ConnectionCount, int ActiveConnectionCount, string? Kind, string KindLabel, SavedLoginVaultHttpResponse Vault);

/// <summary>The latest vault presence check of a saved login's pair (never a value, path or entry name).</summary>
/// <param name="Status">notChecked, Pending, Done or Failed.</param>
/// <param name="Result">Present, Absent or Unknown once closed; null otherwise.</param>
/// <param name="CheckedAt">When the Broker closed the check (UTC), or null.</param>
public sealed record SavedLoginVaultHttpResponse(string Status, string? Result, DateTime? CheckedAt);

/// <summary>201 of POST /api/v1/credential-logins.</summary>
/// <param name="AssetId">The new Credential asset id.</param>
/// <param name="LoginName">The asset name.</param>
/// <param name="TargetType">The derived target type.</param>
/// <param name="ScopeName">The derived scope name.</param>
/// <param name="Kind">The kind of the login.</param>
/// <param name="VaultEntryName">The logical name the vault team stores the login under (credentials/&lt;tenant&gt;/&lt;target&gt;/&lt;scope&gt;, or the role name when CredentialLogins:VaultEntryForm is DynamicRole).</param>
/// <param name="Fields">The secret field names the platform reads for this kind (UsernamePassword: username, password; Microsoft365App: tenantId, clientId, clientSecret; ApiCredential: apiKey).</param>
public sealed record CreatedLoginHttpResponse(Guid AssetId, string LoginName, string TargetType, string ScopeName, string Kind, string VaultEntryName, IReadOnlyList<string> Fields);

/// <summary>202 of POST /api/v1/credential-logins/{assetId}/vault-check.</summary>
/// <param name="CheckId">The new check, or the one already Pending for the login's pair.</param>
public sealed record VaultCheckRequestedHttpResponse(Guid CheckId);

/// <summary>200 of GET /api/v1/credential-logins/{assetId}/vault-check.</summary>
/// <param name="Status">notChecked, Pending, Done or Failed.</param>
/// <param name="Result">Present, Absent or Unknown (Done or Failed), else null.</param>
/// <param name="CheckedAt">When the Broker answered (UTC), or null.</param>
/// <param name="CheckId">The latest check id, or null for notChecked.</param>
public sealed record VaultCheckHttpResponse(string Status, string? Result, DateTime? CheckedAt, Guid? CheckId);
