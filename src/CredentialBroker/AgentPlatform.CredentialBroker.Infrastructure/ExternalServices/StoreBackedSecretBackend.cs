// File: StoreBackedSecretBackend.cs
// The Broker's ISecretBackend over the shared secrets seam (build-vault-secrets): the same adapters that serve platform secrets (HashiCorp,
// Azure Key Vault, CyberArk Conjur) serve customer credentials, chosen by the same configuration, but on a SEPARATE logical path (the Broker
// builds its store with the Secrets:Broker overrides, so it has its own path prefix and identity). Lease rules, scoping, TTL clamping and
// audit are unchanged: CredentialBrokerService still applies the policy, and this class only issues and revokes.
//
// build-connector-credentials (E1, E2, VS-11): every secret and every dynamic role is resolved from (TENANT, target type, scope name).
//   * A store that has the dynamic lease capability (ISecretLeaseStore; the HashiCorp adapter) issues a real dynamic credential lease through it
//     for the role  t<tenant id, 32 hex digits>_<target>_<scope>  and revokes it there with the SAME role (so a lease id is only ever accepted
//     under the role of the tenant, target and scope it was issued for; VS-11 item (a): the role now includes the target type).
//   * A store without it (static vaults) holds the credential as a secret named  credentials/<tenant id, lower-case GUID>/<target>/<scope>
//     (VS-11 item (b): static names carry the tenant). Issuing reads it (fail closed when missing) and creates a lease expiring after the requested TTL;
//     revoking has nothing to do at the vault because a static secret is not leased.
//   * ROLE-NAME INJECTIVITY. Target and scope are lower-cased and must each be ONE SecretName segment: letters, digits and inner hyphens, at most
//     40 characters (anything else is refused with no vault call). The characters '_' and '.' can therefore never occur inside a target or a scope,
//     so '_' is a safe separator: the role is  "t" + 32 hex digits (fixed width) + "_" + target + "_" + scope, and (tenant, target, scope) is
//     recovered uniquely by splitting at the first two '_' after the fixed-width prefix. Two different triples can never yield the same role, and a
//     role never collides with a static secret name (different namespace). The result matches Vault's role-name pattern (starts with a letter, ends
//     with a letter or digit, only letters, digits, '-' and '_'). Case is not significant (the registry compares scopes case-insensitively too), so
//     "Read-Only" and "read-only" are the same scope.
//   * The issued value travels in the lease as a LeaseSecret: for a static secret a JSON object of string, number or boolean members becomes the
//     named fields, and any other text becomes {"value": text}; for a dynamic lease it is the vault's generated credential (the lease's data object).
//     A secret that is an empty or nested JSON object, or a dynamic grant with no deliverable fields, fails closed (an already-issued dynamic lease is
//     revoked first). The value is never logged, stored, or put in an exception.
//   * The granted life is min(vault grant, requested TTL), and the Broker has already clamped the request to its maximum: both paths honour the
//     shortest. A grant of zero life is refused (and revoked), because a lease that is already expired would be an orphan.
//   * build-project-connections R3-B4/R3-B5 (SE-R01, SE-R04, SE-R05): the SAME member (UsesDynamicLeases) decides which branch IssueAsync takes AND which existence check the presence worker makes, so
//     "is it in the vault?" always follows the real branch. A dynamic backend checks the ROLE (ISecretRoleExistenceStore, status only); a static one checks the named secret's existence through
//     ISecretExistenceStore (metadata, versions listing or resource endpoint, never the value). The vault's own "not found" answer during issuance (SecretNotFoundException) becomes
//     LoginNotInVaultException, which the Broker turns into the LoginNotInVault denial AFTER every policy check; every other failure still propagates as before. No value is read for a check.
// No credential value, vault path or token is logged here.

namespace AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;

using System.Text.Json;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.Exceptions;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

using Microsoft.Extensions.Logging;

/// <summary>Issues and revokes Broker leases through the shared secret store adapters, bound to (tenant, target type, scope name).</summary>
public sealed class StoreBackedSecretBackend : ISecretBackend, ISecretPresenceChecker
{
    private readonly ISecretStore _store;
    private readonly ISecretLeaseStore? _leases;
    private readonly TimeProvider _time;
    private readonly ILogger? _logger;

    /// <summary>Creates the backend.</summary>
    /// <param name="store">The Broker's secret store (separate path prefix from the platform provider).</param>
    /// <param name="time">The clock.</param>
    /// <param name="leases">The store's dynamic lease capability, when it has one.</param>
    /// <param name="logger">Logs a failed cleanup revoke (lease and exception type only, never a value).</param>
    public StoreBackedSecretBackend(ISecretStore store, TimeProvider time, ISecretLeaseStore? leases = null, ILogger? logger = null)
    {
        _store = store;
        _time = time;
        _leases = leases ?? store as ISecretLeaseStore;
        _logger = logger;
        if (_leases is not null)
        {
            // SE-R01: names the Platform API and the Runner show people follow CredentialLogins:VaultEntryForm, which must match this backend. No name or path is logged.
            _logger?.LogWarning("The Credential Broker backend issues dynamic roles; CredentialLogins:VaultEntryForm must be DynamicRole on the Platform API and the Runner so the names shown to people match.");
        }
    }

    /// <summary>Gets a value indicating whether the backend issues dynamic role credentials (true) or reads static secrets (false). The ONE decision both issuance and the presence check follow (SE-R01).</summary>
    public bool UsesDynamicLeases => _leases is not null;

    /// <summary>Builds the vault role name of a (tenant, target, scope) triple; see this file's header for why it is injective.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type (validated and lower-cased here).</param>
    /// <param name="scopeName">The scope name (validated and lower-cased here).</param>
    /// <returns>"t" + 32 hex digits + "_" + target + "_" + scope.</returns>
    /// <exception cref="ArgumentException">The target or scope is not one valid name segment (the message never echoes it).</exception>
    public static string RoleName(TenantId tenantId, string targetType, string scopeName) =>
        CredentialSecretNaming.RoleName(tenantId.Value, targetType, scopeName);

    /// <summary>Builds the logical name of a static credential: credentials/&lt;tenant GUID&gt;/&lt;target&gt;/&lt;scope&gt;.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type (validated and lower-cased here).</param>
    /// <param name="scopeName">The scope name (validated and lower-cased here).</param>
    /// <returns>The validated secret name.</returns>
    /// <exception cref="ArgumentException">The target or scope is not one valid name segment (the message never echoes it).</exception>
    public static SecretName StaticSecretName(TenantId tenantId, string targetType, string scopeName) =>
        CredentialSecretNaming.StaticName(tenantId.Value, targetType, scopeName);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Validate target and scope as single name segments (lower-cased); refuse otherwise before any vault call.
    /// 2. With the lease capability: issue a dynamic lease for the tenant-bound role. Refuse (and revoke) a grant with no deliverable fields or no life.
    ///    The lease lifetime is min(vault grant, requested TTL); the credential fields become the lease's secret.
    /// 3. Without it: read credentials/&lt;tenant&gt;/&lt;target&gt;/&lt;scope&gt; (fails closed when missing or the vault is down), turn its value into named
    ///    fields, and create a lease expiring after the requested TTL with the secret's version as the backend lease id.
    /// A vault failure propagates (the Broker fails closed); no fabricated lease is ever returned.
    /// </remarks>
    public async Task<CredentialLease> IssueAsync(TenantId tenantId, CredentialScope scope, TimeSpan ttl)
    {
        var target = Segment(scope.TargetType);
        var name = Segment(scope.ScopeName);
        var issuedAt = _time.GetUtcNow();
        CredentialLease lease;

        if (UsesDynamicLeases)
        {
            var role = RoleName(tenantId, target, name);
            SecretLeaseGrant grant;
            try
            {
                grant = await _leases!.IssueLeaseAsync(target, role, CancellationToken.None).ConfigureAwait(false);
            }
            catch (SecretNotFoundException ex)
            {
                throw new LoginNotInVaultException(ex); // the role does not exist: the vault team has not created it
            }

            var effective = grant.Lifetime < ttl ? grant.Lifetime : ttl;
            if (grant.Fields is null || grant.Fields.Count == 0 || effective <= TimeSpan.Zero)
            {
                await RevokeQuietlyAsync(role, grant.LeaseId).ConfigureAwait(false);
                throw new SecretProviderUnavailableException("The secret vault returned an unusable response.");
            }

            lease = new CredentialLease(Guid.NewGuid(), scope, grant.LeaseId, issuedAt, issuedAt + effective, new LeaseSecret(grant.Fields.Reveal()));
        }
        else
        {
            var secretName = StaticSecretName(tenantId, target, name);
            SecretValue value;
            try
            {
                value = await _store.GetAsync(secretName, CancellationToken.None).ConfigureAwait(false);
            }
            catch (SecretNotFoundException ex)
            {
                throw new LoginNotInVaultException(ex); // the static secret does not exist yet
            }

            lease = new CredentialLease(Guid.NewGuid(), scope, $"static:{value.Version}", issuedAt, issuedAt + ttl, new LeaseSecret(ToFields(value.Reveal())));
        }

        lease.AssociateTenant(tenantId);
        return lease;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// build-project-connections R3-B4, SE-R01, SE-R04. Existence only, never a value; never throws for a vault failure.
    /// Steps:
    /// 1. Validate target and scope as single name segments; a bad one is Unknown with no vault call.
    /// 2. Dynamic branch (UsesDynamicLeases): ask the role's existence by status only. Static branch: ask the named secret's existence (metadata, versions listing or resource endpoint).
    /// 3. A store without the matching capability, or any exception, is Unknown (never Absent).
    /// </remarks>
    public async Task<PresenceResult> CheckAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        try
        {
            var target = Segment(targetType);
            var name = Segment(scopeName);
            SecretExistence existence;
            if (UsesDynamicLeases)
            {
                var roles = _leases as ISecretRoleExistenceStore ?? _store as ISecretRoleExistenceStore;
                existence = roles is null
                    ? SecretExistence.Unknown
                    : await roles.RoleExistsAsync(CredentialSecretNaming.RoleName(tenantId, target, name), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                existence = _store is ISecretExistenceStore statics
                    ? await statics.ExistsAsync(CredentialSecretNaming.StaticName(tenantId, target, name), cancellationToken).ConfigureAwait(false)
                    : SecretExistence.Unknown;
            }

            return existence switch
            {
                SecretExistence.Present => PresenceResult.Present,
                SecretExistence.Absent => PresenceResult.Absent,
                _ => PresenceResult.Unknown,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger?.LogWarning("A vault existence check failed ({FailureType}); the answer is unknown.", ex.GetType().Name);
            return PresenceResult.Unknown;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: with the lease capability rebuild the tenant-bound role from the lease's own tenant, target and scope and revoke the lease in the vault,
    /// so the store accepts only a lease id under that role's path (a foreign or malformed id is refused with no vault call); a static secret has
    /// nothing to revoke. A lease without its tenant is refused (the role cannot be rebuilt).
    /// </remarks>
    public async Task RevokeAsync(CredentialLease lease)
    {
        if (_leases is null || lease.BackendLeaseId.StartsWith("static:", StringComparison.Ordinal))
        {
            return;
        }

        var tenantId = lease.TenantId ?? throw new InvalidOperationException("A lease must carry its tenant to be revoked.");
        var role = RoleName(tenantId, lease.Scope.TargetType, lease.Scope.ScopeName);
        await _leases.RevokeLeaseAsync(role, lease.BackendLeaseId, CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>Lower-cases and validates one name segment (letters, digits, inner hyphens; at most 40 characters).</summary>
    /// <param name="value">The target type or scope name.</param>
    /// <returns>The lower-case segment.</returns>
    /// <exception cref="ArgumentException">The value is not one valid segment (the message never echoes it).</exception>
    /// <remarks>Steps: delegate to the one shared rule, <see cref="CredentialSecretNaming.Segment"/> (build-browser-connection-wizard A5: the write-only login writer uses the same function, CC-F10 included).</remarks>
    private static string Segment(string value) => CredentialSecretNaming.Segment(value);

    /// <summary>Turns a static secret's text into named fields.</summary>
    /// <param name="text">The secret text (never logged).</param>
    /// <returns>A JSON object's string, number and boolean members as fields; any other text as {"value": text}.</returns>
    /// <exception cref="SecretProviderUnavailableException">The text is a JSON object that is empty or holds nested values (cannot be delivered).</exception>
    private static Dictionary<string, string> ToFields(string text)
    {
        if (text.TrimStart().StartsWith('{'))
        {
            JsonDocument? doc = null;
            try
            {
                doc = JsonDocument.Parse(text);
            }
            catch (JsonException)
            {
                // Not JSON after all: a plain secret that happens to start with a brace.
            }

            if (doc is not null)
            {
                using (doc)
                {
                    var map = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var member in doc.RootElement.EnumerateObject())
                        {
                            switch (member.Value.ValueKind)
                            {
                                case JsonValueKind.String:
                                    map[member.Name] = member.Value.GetString() ?? string.Empty;
                                    break;
                                case JsonValueKind.Number:
                                case JsonValueKind.True:
                                case JsonValueKind.False:
                                    map[member.Name] = member.Value.GetRawText();
                                    break;
                                default:
                                    throw new SecretProviderUnavailableException("The secret vault returned an unusable response.");
                            }
                        }

                        if (map.Count == 0)
                        {
                            throw new SecretProviderUnavailableException("The secret vault returned an unusable response.");
                        }

                        return map;
                    }
                }
            }
        }

        return new Dictionary<string, string>(StringComparer.Ordinal) { ["value"] = text };
    }

    /// <summary>Revokes a vault lease the backend decided not to hand out; a failure is logged (type only) and not rethrown over the original failure.</summary>
    /// <param name="role">The role the lease was issued for.</param>
    /// <param name="leaseId">The vault lease id.</param>
    private async Task RevokeQuietlyAsync(string role, string leaseId)
    {
        try
        {
            await _leases!.RevokeLeaseAsync(role, leaseId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogError("Cleanup revoke of an unusable vault lease failed ({FailureType}); the lease lives until its own expiry.", ex.GetType().Name);
        }
    }
}
