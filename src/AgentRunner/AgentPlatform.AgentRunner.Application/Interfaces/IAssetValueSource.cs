// File: IAssetValueSource.cs
// The runner's narrow, read-only port onto the Assets service's data, used ONLY to resolve
// {{assets.Name}} bindings. Kept separate from the Assets service's IAssetReader on purpose: that
// reader is tenant-ambient (a request-scoped tenant accessor) and offers typed getters that throw,
// neither of which fits a DTF activity running outside any HTTP request that needs many names in
// one round trip. This port takes the tenant explicitly (OWASP A01: tenant comes from the loaded
// workflow, never from a request value) and, by its return type, CANNOT hand back a credential
// secret: a credential asset comes back as AssetBindingKind.Credential with no value at all.

using AgentPlatform.AgentRunner.Application.Bindings;

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>Looks up asset values for binding resolution.</summary>
public interface IAssetValueSource
{
    /// <summary>
    /// Resolves each name with project-overrides-tenant precedence: the workflow's project's asset if
    /// one exists, otherwise the tenant-level default. Names that exist at neither scope are returned
    /// as <see cref="AssetBindingKind.Missing"/> (never omitted, never defaulted).
    /// </summary>
    /// <param name="tenantId">The workflow's tenant.</param>
    /// <param name="workflowId">The running workflow; its project (if any) is the override scope. Null means tenant scope only.</param>
    /// <param name="names">Asset names to look up.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyDictionary<string, AssetBindingValue>> ResolveAsync(Guid tenantId, Guid? workflowId, IReadOnlyCollection<string> names, CancellationToken cancellationToken);

    /// <summary>
    /// Resolves the names for one run (build-platform-audit PA-F04): an implementation that hands out secret values audits each secret binding with this run
    /// id BEFORE returning it, and throws when it cannot. The default ignores the run id (sources that hold no secrets).
    /// </summary>
    /// <param name="tenantId">The workflow's tenant.</param>
    /// <param name="workflowId">The running workflow, or null.</param>
    /// <param name="runId">The run the values are bound into.</param>
    /// <param name="names">Asset names to look up.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The values by name.</returns>
    Task<IReadOnlyDictionary<string, AssetBindingValue>> ResolveForRunAsync(Guid tenantId, Guid? workflowId, Guid? runId, IReadOnlyCollection<string> names, CancellationToken cancellationToken) =>
        ResolveAsync(tenantId, workflowId, names, cancellationToken);
}
