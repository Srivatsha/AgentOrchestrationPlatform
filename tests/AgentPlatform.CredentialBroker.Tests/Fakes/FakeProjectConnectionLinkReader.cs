// File: FakeProjectConnectionLinkReader.cs
// An in-memory IProjectConnectionLinkReader for the unit tests of the Credential Broker's link decision (build-project-connections D4, D9): a test registers the approved link facts of a
// (tenant, connection, project) key and the pair facts of a pair, and reads back every query the policy made. The REAL reader over the real link tables is exercised by
// Integration/BrokerProjectLinkTests. By default no link exists, so a lease that names a connection is ProjectNotLinked (the fail-closed default).

namespace AgentPlatform.CredentialBroker.Tests.Fakes;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>A link reader whose answers a test sets.</summary>
public sealed class FakeProjectConnectionLinkReader : IProjectConnectionLinkReader
{
    private readonly Dictionary<(Guid Tenant, Guid Connection, Guid? Project), ProjectConnectionLinkFacts> _links = new();
    private readonly Dictionary<(Guid Tenant, Guid Connection, string Type, string Scope), LinkPairFacts> _pairs = new();

    /// <summary>Every project the policy asked about (null = no project), in order.</summary>
    public List<Guid?> ProjectsAsked { get; } = new();

    /// <summary>Registers the approved link of a (tenant, connection, project).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="projectId">The project, or null for no project.</param>
    /// <param name="facts">The facts to return.</param>
    public void Add(Guid tenantId, Guid connectionId, Guid? projectId, ProjectConnectionLinkFacts facts) => _links[(tenantId, connectionId, projectId)] = facts;

    /// <summary>Registers the registry and replaced-login facts of a pair.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="facts">The facts to return.</param>
    public void AddPair(Guid tenantId, Guid connectionId, string targetType, string scopeName, LinkPairFacts facts) => _pairs[(tenantId, connectionId, targetType, scopeName)] = facts;

    /// <inheritdoc/>
    public Task<ProjectConnectionLinkFacts?> FindApprovedAsync(Guid tenantId, Guid connectionId, Guid? projectId, CancellationToken cancellationToken = default)
    {
        ProjectsAsked.Add(projectId);
        return Task.FromResult(_links.TryGetValue((tenantId, connectionId, projectId), out var facts) ? facts : null);
    }

    /// <inheritdoc/>
    public Task<LinkPairFacts> ReadPairFactsAsync(Guid tenantId, Guid connectionId, string targetType, string scopeName, CancellationToken cancellationToken = default) =>
        Task.FromResult(_pairs.TryGetValue((tenantId, connectionId, targetType, scopeName), out var facts) ? facts : new LinkPairFacts(false, null, false));
}
