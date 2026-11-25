// File: FakeHostBinding.cs
// Test doubles for the destination-binding ports of the Credential Broker (owner decision 2026-11-20; it replaces the allowed-hosts fakes of build-connection-wizard W8 and W9): a
// configurable ICredentialHostPolicy / ICredentialScopeBindingReader (so the Broker's own sequencing can be exercised without a database; the REAL policy over the REAL revision rows
// is exercised by BrokerHostBindingTests and CredentialHosts.Tests.RealBindingPolicyTests) and an in-memory IRunLeaseConnectionReader. The default fake allows the destination it is
// asked about and reports every scope as unreferenced.

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialHosts.Domain;

/// <summary>A host policy whose answer a test sets; by default it allows every question and reports every scope Unbound.</summary>
public sealed class FakeHostPolicy : ICredentialHostPolicy, ICredentialScopeBindingReader
{
    /// <summary>A fixed decision returned for every question; null (default) means: an Active revision is allowed and a Draft is allowed only when <see cref="DraftsAreSubmitted"/> is set (else NotSubmitted).</summary>
    public CredentialHostDecision? Decision { get; set; }

    /// <summary>True when a Draft counts as submitted for approval (default false, like a freshly saved Draft).</summary>
    public bool DraftsAreSubmitted { get; set; }

    /// <summary>The scope usage answer (default: Unbound).</summary>
    public CredentialScopeBindingState State { get; set; } = CredentialScopeBindingState.Unbound;

    /// <summary>Every query the policy was asked.</summary>
    public List<CredentialHostQuery> Queries { get; } = new();

    /// <inheritdoc/>
    public Task<CredentialHostDecision> EvaluateAsync(CredentialHostQuery query, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        return Task.FromResult(Decision ?? (query.RevisionState == CredentialRevisionState.Draft && !DraftsAreSubmitted ? CredentialHostDecision.Refuse(CredentialHostRefusal.NotSubmitted) : CredentialHostDecision.Allowed));
    }

    /// <inheritdoc/>
    public Task<CredentialScopeBindingState> GetStateAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) => Task.FromResult(State);
}

/// <summary>An <see cref="IRunLeaseConnectionReader"/> backed by an in-memory dictionary keyed by (tenant, connection).</summary>
public sealed class FakeRunLeaseConnectionReader : IRunLeaseConnectionReader
{
    /// <summary>The registered Active revisions, by tenant and connection.</summary>
    private readonly Dictionary<(Guid Tenant, Guid Connection), RunLeaseConnection> _connections = new();

    /// <summary>Registers a connection's Active revision for a tenant.</summary>
    /// <param name="tenantId">The tenant that owns it.</param>
    /// <param name="connection">The Active revision's pair and destination.</param>
    public void Add(Guid tenantId, RunLeaseConnection connection) => _connections[(tenantId, connection.ConnectionId)] = connection;

    /// <inheritdoc/>
    public Task<RunLeaseConnection?> FindActiveAsync(Guid tenantId, Guid connectionId) =>
        Task.FromResult(_connections.TryGetValue((tenantId, connectionId), out var c) ? c : null);
}
