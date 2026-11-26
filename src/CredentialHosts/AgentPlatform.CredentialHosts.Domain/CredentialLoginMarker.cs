// File: CredentialLoginMarker.cs
// The "login replaced" marker (build-browser-connection-wizard, revision cycle 1, SE-L01). When a stored login (a credential scope registered from the Console) is replaced after its first
// write, the connection detail and the approval view show when and by whom, so the next approver sees that the login behind an approved connection changed. This file is the read port
// the connection and approval services use; the SQL reader lives in CredentialHosts.Infrastructure. The marker holds a time and a DISPLAY NAME only: never an e-mail address, a
// username, a password, a vault path or a secret name.

namespace AgentPlatform.CredentialHosts.Domain;

/// <summary>When a stored login was replaced and by whom (display name).</summary>
/// <param name="ReplacedAt">The UTC time of the latest replace.</param>
/// <param name="ReplacedByName">The display name of the person who replaced it ("Unknown user" when they are no longer a member of the tenant).</param>
public sealed record CredentialLoginMarker(DateTime ReplacedAt, string ReplacedByName);

/// <summary>Reads the replaced marker of a credential pair.</summary>
public interface ICredentialLoginMarkerReader
{
    /// <summary>Reads the marker of one pair for the tenant.</summary>
    /// <param name="tenantId">The caller's tenant (validated claims).</param>
    /// <param name="targetType">The credential target type.</param>
    /// <param name="scopeName">The credential scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The marker, or null when the pair is not a tenant-registered scope or its login was never replaced after the first write.</returns>
    Task<CredentialLoginMarker?> FindAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken);
}
