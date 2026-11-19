// File: FakeLeaseVault.cs
// An in-memory vault that is BOTH an ISecretStore (static secrets by logical name) and an ISecretLeaseStore (dynamic leases by role), so the Broker's
// StoreBackedSecretBackend can be driven down either path without HTTP. It enforces what the real HashiCorp adapter enforces for a revoke (a lease id is
// accepted only under the role it was issued for), records every role issued and revoked, and can be told what lifetime and fields a grant carries.
// The real HashiCorp adapter over recorded HTTP is exercised in the Secrets suite; this fake exists to test the BACKEND's own tenant, role and TTL rules.

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using System.Collections.Concurrent;

using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;

/// <summary>A static-and-dynamic fake vault.</summary>
public sealed class FakeLeaseVault : ISecretStore, ISecretLeaseStore
{
    private readonly ConcurrentDictionary<string, string> _secrets = new();
    private readonly ConcurrentDictionary<string, Dictionary<string, string>> _roleData = new();
    private readonly ConcurrentQueue<string> _issuedRoles = new();
    private readonly ConcurrentQueue<string> _revokedLeaseIds = new();
    private int _counter;

    /// <summary>The lifetime every grant carries.</summary>
    public TimeSpan GrantedLifetime { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>When true a grant carries no credential fields (a vault answer the Broker must refuse).</summary>
    public bool OmitFields { get; set; }

    /// <summary>The roles dynamic leases were issued for, in order.</summary>
    public IReadOnlyCollection<string> IssuedRoles => _issuedRoles.ToArray();

    /// <summary>The lease ids revoked at the vault, in order.</summary>
    public IReadOnlyCollection<string> RevokedLeaseIds => _revokedLeaseIds.ToArray();

    /// <summary>Stores a static secret under a logical name.</summary>
    /// <param name="name">The logical name.</param>
    /// <param name="value">The secret text.</param>
    public void PutSecret(string name, string value) => _secrets[name] = value;

    /// <summary>Sets the credential fields a dynamic lease for a role returns.</summary>
    /// <param name="role">The role.</param>
    /// <param name="data">The fields.</param>
    public void PutRole(string role, Dictionary<string, string> data) => _roleData[role] = data;

    /// <inheritdoc/>
    public Task<SecretValue> GetAsync(SecretName name, CancellationToken ct) =>
        _secrets.TryGetValue(name.Value, out var value)
            ? Task.FromResult(new SecretValue(value, "1", DateTimeOffset.UtcNow))
            : throw new SecretNotFoundException();

    /// <inheritdoc/>
    public Task<SecretValue> GetVersionAsync(SecretName name, string version, CancellationToken ct) => GetAsync(name, ct);

    /// <inheritdoc/>
    public Task<IReadOnlyList<SecretVersionInfo>> ListVersionsAsync(SecretName name, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SecretVersionInfo>>(Array.Empty<SecretVersionInfo>());

    /// <inheritdoc/>
    public Task<SecretLeaseGrant> IssueLeaseAsync(string target, string role, CancellationToken ct)
    {
        _issuedRoles.Enqueue(role);
        var leaseId = $"creds/{role}/lease{Interlocked.Increment(ref _counter)}";
        SecretFields? fields = OmitFields
            ? null
            : new SecretFields(_roleData.TryGetValue(role, out var data) ? data : new Dictionary<string, string> { ["username"] = "u-" + role, ["password"] = "p-" + role });
        return Task.FromResult(new SecretLeaseGrant(leaseId, GrantedLifetime, fields));
    }

    /// <inheritdoc/>
    public Task RevokeLeaseAsync(string role, string leaseId, CancellationToken ct)
    {
        if (!leaseId.StartsWith($"creds/{role}/", StringComparison.Ordinal))
        {
            throw new SecretAccessDeniedException();
        }

        _revokedLeaseIds.Enqueue(leaseId);
        return Task.CompletedTask;
    }
}
