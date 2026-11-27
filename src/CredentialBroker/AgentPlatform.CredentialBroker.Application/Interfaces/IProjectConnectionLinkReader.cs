// File: IProjectConnectionLinkReader.cs
// The Broker's read-only port onto project connection links (build-project-connections D4, D9; tables connectors.ProjectConnectionLinks, ProjectConnectionLinkRevisions and
// ProjectConnectionLinkOperations, security.TenantCredentialScopes, assets.Assets). EVERY call is a fresh read: nothing here may be cached (SE-P13), because a removed link, a replaced
// login or a withdrawn approval must stop the very next lease. The tenant always comes from the validated token and the project from the run, never from a request.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;

/// <summary>Reads project connection links for the lease decision.</summary>
public interface IProjectConnectionLinkReader
{
    /// <summary>Finds the live link of (tenant, connection, project) and its Approved revision.</summary>
    /// <param name="tenantId">The token's tenant.</param>
    /// <param name="connectionId">The connection the lease names.</param>
    /// <param name="projectId">The run's project; null means "workflows outside a project" and matches ONLY the link whose ProjectId IS NULL (never "any link").</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The facts, or null when there is no live link or its ApprovedRevisionId revision is not Approved.</returns>
    Task<ProjectConnectionLinkFacts?> FindApprovedAsync(Guid tenantId, Guid connectionId, Guid? projectId, CancellationToken cancellationToken = default);

    /// <summary>Reads the registry and replaced-login facts of a pair.</summary>
    /// <param name="tenantId">The token's tenant.</param>
    /// <param name="connectionId">The connection (for the replaced-login check).</param>
    /// <param name="targetType">The frozen target type.</param>
    /// <param name="scopeName">The frozen scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The facts.</returns>
    Task<LinkPairFacts> ReadPairFactsAsync(Guid tenantId, Guid connectionId, string targetType, string scopeName, CancellationToken cancellationToken = default);
}
