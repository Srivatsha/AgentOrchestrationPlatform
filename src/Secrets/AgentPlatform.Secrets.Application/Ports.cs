// File: Ports.cs
// The ports of the secrets seam.
//   ISecretStore            low level, one per vault adapter: read a named secret (current or a specific version) and list versions.
//   ISecretLeaseStore       optional capability of a backend that can issue and revoke dynamic, short-lived credentials (used only by the Broker).
//   IPlatformSecretProvider what platform code uses: cached, refreshed, rotation-aware, fails closed past a maximum staleness.
// Platform code depends on IPlatformSecretProvider only. Only an adapter project knows a vault's REST shape.

using AgentPlatform.Secrets.Domain;

namespace AgentPlatform.Secrets.Application;

/// <summary>Metadata of one version of a secret (never the value).</summary>
/// <param name="Version">The vault's version label.</param>
/// <param name="CreatedAt">When the version was created, when known.</param>
/// <param name="Disabled">True when the vault marks the version destroyed or disabled.</param>
public sealed record SecretVersionInfo(string Version, DateTimeOffset? CreatedAt, bool Disabled);

/// <summary>The low-level port every vault adapter implements.</summary>
public interface ISecretStore
{
    /// <summary>Reads the current version of a secret.</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The value with its version metadata.</returns>
    /// <exception cref="SecretNotFoundException">No such secret.</exception>
    /// <exception cref="SecretAccessDeniedException">The vault denied the read.</exception>
    /// <exception cref="SecretProviderUnavailableException">The vault timed out, errored or answered unusably.</exception>
    Task<SecretValue> GetAsync(SecretName name, CancellationToken ct);

    /// <summary>Reads one specific version of a secret.</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="version">The vault's version label.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The value of that version.</returns>
    /// <exception cref="SecretNotFoundException">No such secret or version.</exception>
    /// <exception cref="SecretAccessDeniedException">The vault denied the read.</exception>
    /// <exception cref="SecretProviderUnavailableException">The vault timed out, errored or answered unusably.</exception>
    Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct);

    /// <summary>Lists the versions of a secret, newest first (empty when the vault keeps no history).</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Version metadata only.</returns>
    Task<IReadOnlyList<SecretVersionInfo>> ListVersionsAsync(SecretName name, CancellationToken ct);
}

/// <summary>The answer of an existence-only check (build-project-connections R3-B4, SE-R04): never a value, never an exception text.</summary>
public enum SecretExistence
{
    /// <summary>The entry exists and is usable (the vault says so by status or metadata only).</summary>
    Present,

    /// <summary>The vault answered "not found" for the entry (or its current version is deleted, destroyed, disabled or expired).</summary>
    Absent,

    /// <summary>The check could not be made: an error, a timeout, a permission problem or an answer that cannot be interpreted. NEVER reported as Absent.</summary>
    Unknown,
}

/// <summary>
/// Optional capability of a vault adapter: tells whether a named STATIC entry exists WITHOUT reading its value (HashiCorp KV metadata, Azure Key Vault versions listing,
/// Conjur resource, the Development file). Used only by the Credential Broker's presence check. Implementations never return, log or trace a value and never throw for a vault
/// failure: every failure is <see cref="SecretExistence.Unknown"/>.
/// </summary>
public interface ISecretExistenceStore
{
    /// <summary>Checks whether the named entry exists, without reading its value.</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Present, Absent or Unknown.</returns>
    Task<SecretExistence> ExistsAsync(SecretName name, CancellationToken ct);
}

/// <summary>
/// Optional capability of a store that issues dynamic credentials (HashiCorp database engine): tells whether the ROLE of a login exists, by status only (the response body is discarded
/// unread). Used by the Broker's presence check when its backend is dynamic (SE-R01).
/// </summary>
public interface ISecretRoleExistenceStore
{
    /// <summary>Checks whether a dynamic role exists.</summary>
    /// <param name="role">The role name (the tenant-bound name built by <see cref="CredentialSecretNaming.RoleName"/>).</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Present for a 200, Absent for a 404, Unknown for anything else.</returns>
    Task<SecretExistence> RoleExistsAsync(string role, CancellationToken ct);
}

/// <summary>A dynamic credential issued by a backend.</summary>
/// <param name="LeaseId">The backend's lease id (used to revoke).</param>
/// <param name="Lifetime">The lifetime the backend granted.</param>
/// <param name="Fields">
/// The generated credential (for example username and password) exactly as the backend returned it, for the Broker to hand to its caller once.
/// Null when the adapter did not read it. <see cref="SecretFields"/> prints as a redacted marker, so this record's own ToString never shows a value.
/// </param>
public sealed record SecretLeaseGrant(string LeaseId, TimeSpan Lifetime, SecretFields? Fields = null);

/// <summary>Optional capability of a store that can issue and revoke dynamic leases (HashiCorp database/cloud secret engines).</summary>
public interface ISecretLeaseStore
{
    /// <summary>Issues a dynamic credential for a role.</summary>
    /// <param name="target">The target type (selects the backend engine mount).</param>
    /// <param name="role">The role or scope name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The lease id, lifetime and the generated credential fields (never logged; <see cref="SecretFields"/> is redacted when printed).</returns>
    Task<SecretLeaseGrant> IssueLeaseAsync(string target, string role, CancellationToken ct);

    /// <summary>Revokes a lease immediately, only when the lease id belongs to the given role's lease path.</summary>
    /// <param name="role">The role the lease was issued for (taken from the lease's own scope, never from the caller's lease id).</param>
    /// <param name="leaseId">The backend lease id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <exception cref="SecretAccessDeniedException">The lease id does not match the role's lease path; no vault call is made.</exception>
    Task RevokeLeaseAsync(string role, string leaseId, CancellationToken ct);
}

/// <summary>Raised when a refresh observes a new version of a secret.</summary>
/// <param name="Name">The logical name that rotated.</param>
/// <param name="Version">The new version label.</param>
public sealed record SecretRotatedEventArgs(SecretName Name, string Version);

/// <summary>What platform code uses to read secrets.</summary>
public interface IPlatformSecretProvider
{
    /// <summary>Raised (on the refresh thread) when a refresh observes a new version. Consumers re-resolve rather than restart.</summary>
    event Action<SecretRotatedEventArgs>? Rotated;

    /// <summary>Gets the current value (cached; refreshed when older than the refresh interval).</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The value.</returns>
    Task<SecretValue> GetAsync(SecretName name, CancellationToken ct = default);

    /// <summary>Gets one specific (older) version, for example to decrypt old data.</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="version">The version label.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The value of that version.</returns>
    Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct = default);

    /// <summary>Gets a key ring stored under <paramref name="name"/> (all key versions plus the active id).</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The parsed, validated ring.</returns>
    Task<SecretKeyRing> GetKeyRingAsync(SecretName name, CancellationToken ct = default);

    /// <summary>Gets a symmetric signing key ring (the user-token key); a plain base64 key (the pre-ring value) is accepted as the one-key ring "legacy".</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The last accepted ring (a refused refresh keeps the previous one).</returns>
    Task<SecretKeyRing> GetSigningKeyRingAsync(SecretName name, CancellationToken ct = default);

    /// <summary>Gets a PEM key set (the Runner's key pairs or the Platform API's public keys); one plain PEM is accepted as the one-key set "legacy".</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The last accepted set (a refused refresh keeps the previous one).</returns>
    Task<SecretPemKeySet> GetPemKeySetAsync(SecretName name, CancellationToken ct = default);

    /// <summary>
    /// Registers the check a consumer makes on a key set before the provider accepts it (can the consumer actually load every key?). A set that fails
    /// is refused like any other bad refresh: the last good set stays in use and the health says so. Register before the first read of the name.
    /// </summary>
    /// <param name="name">The logical name the check applies to.</param>
    /// <param name="validator">Returns true when the consumer can use the set; an exception counts as false. It must not log the set.</param>
    void RegisterKeySetValidator(SecretName name, Func<IVersionedKeySet, bool> validator);

    /// <summary>Refreshes every cached secret now (a failed refresh keeps the last good value until the maximum staleness).</summary>
    /// <param name="ct">Cancellation.</param>
    Task RefreshAsync(CancellationToken ct = default);

    /// <summary>Reads the given secrets now and throws on the first failure (the host start-up warm-up).</summary>
    /// <param name="names">The logical names the host needs.</param>
    /// <param name="ct">Cancellation.</param>
    Task WarmUpAsync(IEnumerable<SecretName> names, CancellationToken ct = default);
}

/// <summary>A logical secret name a component needs at host start (the warm-up fails fast when it can not be read).</summary>
/// <param name="Name">The logical name.</param>
public sealed record SecretRequirement(SecretName Name);
