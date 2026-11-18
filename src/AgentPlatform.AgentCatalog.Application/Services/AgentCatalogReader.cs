// File: AgentCatalogReader.cs
// IAgentCatalogReader over the store. A thin pass-through by design: the tenant is a parameter of every
// call (the Runner passes the run's tenant, the Gateway passes the validated caller's), and the store
// filters by it in SQL, so a missing record and another tenant's record both come back as null/absent.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Read-only access to agent definitions.</summary>
public sealed class AgentCatalogReader : IAgentCatalogReader
{
    private readonly IAgentCatalogStore _store;

    /// <summary>Creates the reader.</summary>
    /// <param name="store">The tenant-filtering persistence port.</param>
    public AgentCatalogReader(IAgentCatalogStore store) => _store = store;

    /// <inheritdoc />
    public Task<AgentVersionDefinition?> GetVersionAsync(Guid tenantId, Guid agentVersionId, CancellationToken cancellationToken) =>
        _store.FindVersionAsync(tenantId, agentVersionId, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<AgentSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken) =>
        _store.ListAsync(tenantId, projectId, cancellationToken);

    /// <inheritdoc />
    public Task<CatalogPage<AgentSummary>> ListPageAsync(Guid tenantId, Guid? projectId, int page, int pageSize, CancellationToken cancellationToken) =>
        _store.ListPageAsync(tenantId, projectId, page, pageSize, cancellationToken);

    /// <inheritdoc />
    public Task<AgentDetail?> GetAgentAsync(Guid tenantId, Guid agentId, CancellationToken cancellationToken) =>
        _store.FindAgentAsync(tenantId, agentId, cancellationToken);
}
