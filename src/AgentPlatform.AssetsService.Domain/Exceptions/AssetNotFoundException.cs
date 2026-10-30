// File: AssetNotFoundException.cs
// Thrown by every IAssetReader typed getter when neither a project-level row (when a ProjectId was
// supplied) nor a tenant-level fallback row exists for the requested name -
// component-technical-specification.md §17's IAssetReader remarks, step 2: "If no row exists at
// either scope, throw AssetNotFoundException - never return a default value silently." Unlike
// build-projects-service's ProjectNotFoundException (which deliberately collapses "nonexistent"
// and "wrong tenant" since a project is looked up by a caller-supplied id a cross-tenant caller
// could otherwise probe), an asset is always looked up by (ambient TenantId, ProjectId, Name) - the
// ambient tenant already makes cross-tenant lookup structurally impossible, so this exception only
// ever means "genuinely does not exist at either scope in this tenant."

namespace AgentPlatform.AssetsService.Domain.Exceptions;

/// <summary>Thrown when an asset name does not resolve at either the project-level or
/// tenant-level fallback scope.</summary>
public sealed class AssetNotFoundException : Exception
{
    /// <summary>The tenant the lookup was scoped to.</summary>
    public Guid TenantId { get; }

    /// <summary>The project-level scope that was tried first, if any.</summary>
    public Guid? ProjectId { get; }

    /// <summary>The asset name that failed to resolve.</summary>
    public string Name { get; }

    /// <summary>Creates the exception for the given unresolved lookup.</summary>
    /// <param name="tenantId">The tenant the lookup was scoped to.</param>
    /// <param name="projectId">The project-level scope that was tried first, if any.</param>
    /// <param name="name">The asset name that failed to resolve.</param>
    public AssetNotFoundException(Guid tenantId, Guid? projectId, string name)
        : base(projectId is { } pid
            ? $"Asset '{name}' was not found at project '{pid}' or the tenant-level default, in tenant '{tenantId}'."
            : $"Asset '{name}' was not found in tenant '{tenantId}'.")
    {
        TenantId = tenantId;
        ProjectId = projectId;
        Name = name;
    }
}
