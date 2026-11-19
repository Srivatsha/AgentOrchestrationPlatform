// File: FakeHostBinding.cs
// Test doubles for the host-binding ports of the Credential Broker (build-connection-wizard W8 and W9): a configurable ICredentialHostPolicy / ICredentialScopeBindingReader
// (so the decision table can be exercised without a database; the REAL policy over the REAL list tables is exercised by BrokerProbeHostBindingTests and
// BrokerRunLeaseHostBindingTests) and an in-memory IRunLeaseConnectionReader. The default fake is "unbound and Active": every scope behaves as it did before allowed hosts.

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialHosts.Domain;

/// <summary>A host policy whose answer a test sets; by default it applies the pure decision table to an unbound scope.</summary>
public sealed class FakeHostPolicy : ICredentialHostPolicy, ICredentialScopeBindingReader
{
    /// <summary>The list of the scope: null is unbound (the default), non-null is bound with those Active entries.</summary>
    public CredentialHostList? List { get; set; }

    /// <summary>Overrides the binding state answer (null: derived from <see cref="List"/>).</summary>
    public CredentialScopeBindingState? State { get; set; }

    /// <summary>Every query the policy was asked.</summary>
    public List<CredentialHostQuery> Queries { get; } = new();

    /// <inheritdoc/>
    public Task<CredentialHostDecision> EvaluateAsync(CredentialHostQuery query, CancellationToken cancellationToken)
    {
        Queries.Add(query);
        return Task.FromResult(CredentialHostRules.Decide(query, List));
    }

    /// <inheritdoc/>
    public Task<CredentialScopeBindingState> GetStateAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) =>
        Task.FromResult(State ?? (List is null ? CredentialScopeBindingState.Unbound : CredentialScopeBindingState.Bound));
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
