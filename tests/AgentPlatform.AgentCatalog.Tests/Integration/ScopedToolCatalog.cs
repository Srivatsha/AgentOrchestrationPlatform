// File: ScopedToolCatalog.cs
// A per-test VIEW of the shared tool catalog, for the agent template tests (queue step 16, owner decision 2026-11-29). The template service decides what to do from the tools it can
// SEE in the tenant: it reuses any visible read-only tool that runs the template's connector operation (and pins its published version), and otherwise creates a tool named after the
// template ("read_document"), whose name is unique per tenant and which a published version makes permanent. In the shared Test Main tenant that makes the outcome depend on whatever
// other tests (and earlier runs) left behind. This pair of decorators gives each test world a private view without touching the service under test: the writer stores every tool
// the world creates under a unique "tst-" prefix (so the name is free, the row carries the cleanup prefix, and the recorder removes drafts by id), and the reader shows the world only the
// tools it created, with the prefix removed again, so the service sees exactly the names it asked for. Every other call is forwarded unchanged to the REAL stores.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>The tools one test world created and the prefix they are stored under.</summary>
internal sealed class ToolScope
{
    private readonly object _gate = new();

    private readonly HashSet<Guid> _toolIds = new();

    /// <summary>Creates a scope with a new unique prefix ("tst-w-" plus 12 hex characters, then a dash).</summary>
    public ToolScope() => Prefix = FixedTestData.UniqueName("w") + "-";

    /// <summary>The prefix every stored tool name of this world starts with ("tst-w-xxxxxxxxxxxx-").</summary>
    public string Prefix { get; }

    /// <summary>The tool ids this world created.</summary>
    public IReadOnlyCollection<Guid> ToolIds
    {
        get
        {
            lock (_gate)
            {
                return _toolIds.ToArray();
            }
        }
    }

    /// <summary>Remembers a tool the world created.</summary>
    /// <param name="toolId">The tool id.</param>
    public void Add(Guid toolId)
    {
        lock (_gate)
        {
            _toolIds.Add(toolId);
        }
    }

    /// <summary>True when the world created the tool.</summary>
    /// <param name="toolId">The tool id.</param>
    /// <returns>Whether the tool belongs to the world.</returns>
    public bool Owns(Guid toolId)
    {
        lock (_gate)
        {
            return _toolIds.Contains(toolId);
        }
    }

    /// <summary>Removes the prefix from a stored name.</summary>
    /// <param name="stored">The stored name.</param>
    /// <returns>The name the service asked for.</returns>
    public string Strip(string stored) => stored.StartsWith(Prefix, StringComparison.Ordinal) ? stored[Prefix.Length..] : stored;
}

/// <summary>The real tool writer that stores the world's tools under its unique prefix and remembers them.</summary>
internal sealed class ScopedToolWriter : IToolCatalogWriter
{
    private readonly IToolCatalogWriter _inner;

    private readonly ToolScope _scope;

    /// <summary>Wraps the real writer.</summary>
    /// <param name="inner">The real (recording) writer.</param>
    /// <param name="scope">The world's scope.</param>
    public ScopedToolWriter(IToolCatalogWriter inner, ToolScope scope)
    {
        _inner = inner;
        _scope = scope;
    }

    /// <summary>Creates the tool under the prefixed name and remembers its id.</summary>
    /// <param name="request">The request as the service made it (unprefixed name).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The new tool id.</returns>
    public async Task<Guid> CreateToolAsync(CreateToolRequest request, CancellationToken cancellationToken)
    {
        var id = await _inner.CreateToolAsync(request with { Name = _scope.Prefix + request.Name }, cancellationToken);
        _scope.Add(id);
        return id;
    }

    /// <inheritdoc/>
    public Task<Guid> SaveDraftVersionAsync(Guid toolId, ToolDraft draft, CancellationToken cancellationToken) => _inner.SaveDraftVersionAsync(toolId, draft, cancellationToken);

    /// <inheritdoc/>
    public Task PublishVersionAsync(Guid toolVersionId, string? expectedRowVersion, CancellationToken cancellationToken) => _inner.PublishVersionAsync(toolVersionId, expectedRowVersion, cancellationToken);

    /// <inheritdoc/>
    public Task ArchiveToolAsync(Guid toolId, CancellationToken cancellationToken) => _inner.ArchiveToolAsync(toolId, cancellationToken);

    /// <inheritdoc/>
    public Task UnarchiveToolAsync(Guid toolId, CancellationToken cancellationToken) => _inner.UnarchiveToolAsync(toolId, cancellationToken);
}

/// <summary>The real tool reader that shows only the world's tools, with the prefix removed from names.</summary>
internal sealed class ScopedToolReader : IToolCatalogReader
{
    private readonly IToolCatalogReader _inner;

    private readonly ToolScope _scope;

    /// <summary>Wraps the real reader.</summary>
    /// <param name="inner">The real reader.</param>
    /// <param name="scope">The world's scope.</param>
    public ScopedToolReader(IToolCatalogReader inner, ToolScope scope)
    {
        _inner = inner;
        _scope = scope;
    }

    /// <summary>Reads versions by id; names lose the world's prefix.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="toolVersionIds">The version ids.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The versions.</returns>
    public async Task<IReadOnlyList<ToolVersionDefinition>> GetVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken) =>
        (await _inner.GetVersionsAsync(tenantId, toolVersionIds, cancellationToken)).Select(Strip).ToList();

    /// <summary>Lists only the world's tools (names without the prefix).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="projectId">The project filter.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The world's tools.</returns>
    public Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, CancellationToken cancellationToken) => OwnedAsync(tenantId, projectId, false, cancellationToken);

    /// <summary>Reads one tool of the world (a tool the world did not create is not found).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="toolId">The tool id.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The detail, or null.</returns>
    public async Task<ToolDetail?> GetToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken)
    {
        if (!_scope.Owns(toolId))
        {
            return null;
        }

        var detail = await _inner.GetToolAsync(tenantId, toolId, cancellationToken);
        return detail is null ? null : new ToolDetail(Strip(detail.Tool), detail.Versions.Select(Strip).ToList());
    }

    /// <summary>Lists only the world's tools, archived ones included when asked.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="projectId">The project filter.</param>
    /// <param name="includeArchived">True to include archived tools.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The world's tools.</returns>
    public Task<IReadOnlyList<ToolSummary>> ListAsync(Guid tenantId, Guid? projectId, bool includeArchived, CancellationToken cancellationToken) => OwnedAsync(tenantId, projectId, includeArchived, cancellationToken);

    /// <summary>Builds the list from the world's own tools only: one read per tool of the world, never a scan of the whole (large) shared tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="projectId">The project filter: null keeps every project's tools; a project keeps tenant-wide tools and that project's.</param>
    /// <param name="includeArchived">True to include archived tools.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The world's tools in this tenant, with the prefix removed from names.</returns>
    /// <remarks>Steps: 1. For each tool id the world created, read the tool through the real reader (another tenant's tool reads as missing). 2. Keep it when the project and archive filters allow. 3. Order by name, as the real list does.</remarks>
    private async Task<IReadOnlyList<ToolSummary>> OwnedAsync(Guid tenantId, Guid? projectId, bool includeArchived, CancellationToken cancellationToken)
    {
        var list = new List<ToolSummary>();
        foreach (var toolId in _scope.ToolIds)
        {
            var detail = await _inner.GetToolAsync(tenantId, toolId, cancellationToken);
            if (detail is null)
            {
                continue;
            }

            var tool = detail.Tool;
            if ((projectId is not null && tool.ProjectId is not null && tool.ProjectId != projectId) || (!includeArchived && tool.ArchivedAt is not null))
            {
                continue;
            }

            list.Add(Strip(tool));
        }

        return list.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
    }

    /// <summary>A page of the whole tenant is not part of the template tests' view.</summary>
    /// <param name="tenantId">Ignored.</param>
    /// <param name="projectId">Ignored.</param>
    /// <param name="includeArchived">Ignored.</param>
    /// <param name="page">Ignored.</param>
    /// <param name="pageSize">Ignored.</param>
    /// <param name="cancellationToken">Ignored.</param>
    /// <returns>Never returns.</returns>
    public Task<CatalogPage<ToolSummary>> ListPageAsync(Guid tenantId, Guid? projectId, bool includeArchived, int page, int pageSize, CancellationToken cancellationToken) =>
        throw new NotSupportedException("A scoped tool view has no tenant-wide page; the paging tests read the real reader.");

    /// <summary>Forwards the where-used lookup unchanged.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="toolId">The tool.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The pins.</returns>
    public Task<IReadOnlyList<AgentToolPinUsage>> FindAgentVersionsPinningToolAsync(Guid tenantId, Guid toolId, CancellationToken cancellationToken) =>
        _inner.FindAgentVersionsPinningToolAsync(tenantId, toolId, cancellationToken);

    /// <summary>Returns the summary with the world's prefix removed from its name.</summary>
    /// <param name="tool">The stored summary.</param>
    /// <returns>The summary the service expects.</returns>
    private ToolSummary Strip(ToolSummary tool) => tool with { Name = _scope.Strip(tool.Name) };

    /// <summary>Returns the version with the world's prefix removed from its tool name.</summary>
    /// <param name="version">The stored version.</param>
    /// <returns>The version the service expects.</returns>
    private ToolVersionDefinition Strip(ToolVersionDefinition version) => version with { ToolName = _scope.Strip(version.ToolName) };
}
