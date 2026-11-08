// File: ProjectValidatorAdapters.cs
// Added 2026-11-06 (build-tenant-guards). Queues and Assets each declare a local IProjectValidator
// port (same documented seam style as their local IPermissionChecker mirrors) rather than taking a
// ProjectReference on the Projects service. This is where they meet the real implementation, next to
// PermissionCheckerAdapters.cs: each adapter delegates, unchanged, to ProjectsService's real
// IProjectReader.FindAsync - the ambient-tenant-filtered lookup that returns null for both a
// nonexistent id and another tenant's id (component-technical-specification.md §15). Archived
// projects are returned by FindAsync and so count as valid; no extra rule is added here.

namespace AgentPlatform.WebApiGateway.Infrastructure.DependencyInjection;

using AgentPlatform.ProjectsService.Application.Interfaces;

/// <summary>Bridges <see cref="AgentPlatform.QueuesService.Application.Interfaces.IProjectValidator"/>
/// to the real <see cref="IProjectReader"/>.</summary>
public sealed class QueuesProjectValidatorAdapter : AgentPlatform.QueuesService.Application.Interfaces.IProjectValidator
{
    private readonly IProjectReader _reader;

    /// <summary>Creates the adapter.</summary>
    /// <param name="reader">The real, tenant-filtered project reader this adapter delegates to.</param>
    public QueuesProjectValidatorAdapter(IProjectReader reader) => _reader = reader;

    /// <inheritdoc />
    public async Task<bool> ProjectExistsAsync(Guid projectId) =>
        await _reader.FindAsync(projectId).ConfigureAwait(false) is not null;
}

/// <summary>Bridges <see cref="AgentPlatform.AssetsService.Application.Interfaces.IProjectValidator"/>
/// to the real <see cref="IProjectReader"/>.</summary>
public sealed class AssetsProjectValidatorAdapter : AgentPlatform.AssetsService.Application.Interfaces.IProjectValidator
{
    private readonly IProjectReader _reader;

    /// <summary>Creates the adapter.</summary>
    /// <param name="reader">The real, tenant-filtered project reader this adapter delegates to.</param>
    public AssetsProjectValidatorAdapter(IProjectReader reader) => _reader = reader;

    /// <inheritdoc />
    public async Task<bool> ProjectExistsAsync(Guid projectId) =>
        await _reader.FindAsync(projectId).ConfigureAwait(false) is not null;
}

/// <summary>Bridges <see cref="AgentPlatform.AgentCatalog.Application.Interfaces.IProjectValidator"/>
/// (build-agent-catalog) to the real <see cref="IProjectReader"/>.</summary>
public sealed class AgentCatalogProjectValidatorAdapter : AgentPlatform.AgentCatalog.Application.Interfaces.IProjectValidator
{
    private readonly IProjectReader _reader;

    /// <summary>Creates the adapter.</summary>
    /// <param name="reader">The real, tenant-filtered project reader this adapter delegates to.</param>
    public AgentCatalogProjectValidatorAdapter(IProjectReader reader) => _reader = reader;

    /// <inheritdoc />
    public async Task<bool> ProjectExistsAsync(Guid projectId) =>
        await _reader.FindAsync(projectId).ConfigureAwait(false) is not null;
}
