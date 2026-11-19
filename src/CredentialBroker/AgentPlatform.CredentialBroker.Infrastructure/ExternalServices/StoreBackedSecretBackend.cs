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
// No credential value, vault path or token is logged here.

namespace AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;

using System.Text.Json;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

using Microsoft.Extensions.Logging;

/// <summary>Issues and revokes Broker leases through the shared secret store adapters, bound to (tenant, target type, scope name).</summary>
public sealed class StoreBackedSecretBackend : ISecretBackend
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
    }

    /// <summary>Builds the vault role name of a (tenant, target, scope) triple; see this file's header for why it is injective.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type (validated and lower-cased here).</param>
    /// <param name="scopeName">The scope name (validated and lower-cased here).</param>
    /// <returns>"t" + 32 hex digits + "_" + target + "_" + scope.</returns>
    /// <exception cref="ArgumentException">The target or scope is not one valid name segment (the message never echoes it).</exception>
    public static string RoleName(TenantId tenantId, string targetType, string scopeName) =>
        $"t{tenantId.Value:N}_{Segment(targetType)}_{Segment(scopeName)}";

    /// <summary>Builds the logical name of a static credential: credentials/&lt;tenant GUID&gt;/&lt;target&gt;/&lt;scope&gt;.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="targetType">The target type (validated and lower-cased here).</param>
    /// <param name="scopeName">The scope name (validated and lower-cased here).</param>
    /// <returns>The validated secret name.</returns>
    /// <exception cref="ArgumentException">The target or scope is not one valid name segment (the message never echoes it).</exception>
    public static SecretName StaticSecretName(TenantId tenantId, string targetType, string scopeName) =>
        new($"credentials/{tenantId.Value:D}/{Segment(targetType)}/{Segment(scopeName)}");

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

        if (_leases is not null)
        {
            var role = RoleName(tenantId, target, name);
            var grant = await _leases.IssueLeaseAsync(target, role, CancellationToken.None).ConfigureAwait(false);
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
            var value = await _store.GetAsync(secretName, CancellationToken.None).ConfigureAwait(false);
            lease = new CredentialLease(Guid.NewGuid(), scope, $"static:{value.Version}", issuedAt, issuedAt + ttl, new LeaseSecret(ToFields(value.Reveal())));
        }

        lease.AssociateTenant(tenantId);
        return lease;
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
    private static string Segment(string value)
    {
        // CC-F10: the raw text is checked BEFORE lower-casing, so characters that fold onto ASCII letters (the Kelvin sign) are refused, not collided.
        var raw = value ?? string.Empty;
        var lower = raw.ToLowerInvariant();
        if (!raw.All(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-') || !SecretName.TryCreate(lower, out _))
        {
            throw new ArgumentException("A credential target type and scope name must each be one segment of letters, digits and hyphens (at most 40 characters).");
        }

        return lower;
    }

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
