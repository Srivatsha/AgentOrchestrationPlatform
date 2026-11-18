// File: ToolCatalogReader.cs
// IToolCatalogReader over the store; see AgentCatalogReader for why this is a pass-through. A tool
// version returned here never contains a credential value, because none is ever stored: only the
// credential target type and scope name.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Read-only access to tool definitions.</summary>
public sealed class ToolCatalogReader : IToolCatalogReader
{
    private readonly IToolCatalogStore _store;

    /// <summary>Creates the reader.</summary>
    /// <param name="store">The tenant-filtering persistence port.</param>
    public ToolCatalogReader(IToolCatalogStore store) => _store = store;

    /// <summary>The most tool version ids one lookup accepts; an agent version pins at most this many tools by default.</summary>
    public const int MaxVersionIdsPerLookup = 256;

    /// <inheritdoc />
    /// <exception cref="ArgumentException">When more than <see cref="MaxVersionIdsPerLookup"/> ids are requested.</exception>
    public Task<IReadOnlyList<ToolVersionDefinition>> GetVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(toolVersionIds);
        if (toolVersionIds.Count > MaxVersionIdsPerLookup)
        {
            throw new ArgumentException($"At most {MaxVersionIdsPerLookup} tool version ids may be requested at once.", nameof(toolVersionIds));
        }

        return toolVersionIds.Count == 0
            ? Task.FromResult<IReadOnlyList<ToolVersionDefinition>>(Array.Empty<ToolVersionDefinition>())
            : _store.GetVersionsAsync(tenantId, toolVersionIds, cancellationToken);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken) =>
        _store.ListAsync(tenantId, projectId, false, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, bool includeArchived, CancellationToken cancellationToken) =>
        _store.ListAsync(tenantId, projectId, includeArchived, cancellationToken);

    /// <inheritdoc />
    public Task<CatalogPage<ToolSummary>> ListPageAsync(Guid tenantId, Guid? projectId, bool includeArchived, int page, int pageSize, CancellationToken cancellationToken) =>
        _store.ListPageAsync(tenantId, projectId, includeArchived, page, pageSize, cancellationToken);

    /// <inheritdoc />
    public Task<IReadOnlyList<AgentToolPinUsage>> FindAgentVersionsPinningToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken) =>
        _store.FindAgentVersionsPinningToolAsync(tenantId, toolId, cancellationToken);

    /// <inheritdoc />
    public Task<ToolDetail?> GetToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken) =>
        _store.FindToolAsync(tenantId, toolId, cancellationToken);
}
