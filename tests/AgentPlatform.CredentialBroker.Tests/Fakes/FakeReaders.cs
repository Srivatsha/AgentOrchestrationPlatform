// File: FakeReaders.cs
// In-memory fakes for the three read ports PolicyEvaluatorService depends on - used so
// PolicyEvaluatorServiceTests can assert on every Deny reason from component-technical-
// specification.md §11's Testing checklist ("tested against fixtures for every Deny reason")
// without needing a real database. The real, EF-backed implementations (Ef*Reader classes in
// AgentPlatform.CredentialBroker.Infrastructure) are exercised separately by
// Integration/CredentialBrokerRealDbIntegrationTests against the actual shared database.

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>An <see cref="IRunHistoryReader"/> fixture backed by an in-memory dictionary.</summary>
public sealed class FakeRunHistoryReader : IRunHistoryReader
{
    private readonly Dictionary<Guid, RunSnapshot> _runs = new();

    /// <summary>Registers a run snapshot to be returned for its RunId.</summary>
    /// <param name="snapshot">The snapshot to register.</param>
    public void AddRun(RunSnapshot snapshot) => _runs[snapshot.RunId.Value] = snapshot;

    /// <inheritdoc/>
    public Task<RunSnapshot?> GetRunSnapshotAsync(RunId runId) =>
        Task.FromResult(_runs.TryGetValue(runId.Value, out var snapshot) ? snapshot : null);
}

/// <summary>An <see cref="ICredentialScopeAuthorizationReader"/> fixture backed by an in-memory set.</summary>
public sealed class FakeCredentialScopeAuthorizationReader : ICredentialScopeAuthorizationReader
{
    private readonly HashSet<(Guid WorkflowVersionId, string TargetType, string ScopeName)> _authorized = new();

    /// <summary>Registers a (workflow version, scope) pair as authorized.</summary>
    /// <param name="workflowVersionId">The workflow version.</param>
    /// <param name="scope">The authorized scope.</param>
    public void Authorize(WorkflowVersionId workflowVersionId, CredentialScope scope) =>
        _authorized.Add((workflowVersionId.Value, scope.TargetType, scope.ScopeName));

    /// <inheritdoc/>
    public Task<bool> IsScopeAuthorizedAsync(WorkflowVersionId workflowVersionId, CredentialScope scope) =>
        Task.FromResult(_authorized.Contains((workflowVersionId.Value, scope.TargetType, scope.ScopeName)));
}

/// <summary>An <see cref="ITenantCredentialQuotaReader"/> fixture backed by an in-memory dictionary.</summary>
public sealed class FakeTenantCredentialQuotaReader : ITenantCredentialQuotaReader
{
    private readonly Dictionary<Guid, TenantCredentialQuotaStatus> _statuses = new();

    /// <summary>Registers the quota status to return for a tenant, regardless of the requested window.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="status">The status to return.</param>
    public void SetStatus(TenantId tenantId, TenantCredentialQuotaStatus status) => _statuses[tenantId.Value] = status;

    /// <inheritdoc/>
    public Task<TenantCredentialQuotaStatus> GetQuotaStatusAsync(TenantId tenantId, DateTimeOffset windowStart) =>
        Task.FromResult(_statuses.TryGetValue(tenantId.Value, out var status) ? status : new TenantCredentialQuotaStatus(null, 0));
}
