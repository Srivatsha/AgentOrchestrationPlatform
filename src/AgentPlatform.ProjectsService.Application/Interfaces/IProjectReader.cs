// File: IProjectReader.cs
// The literal public contract from component-technical-specification.md §15's "Core contracts"
// block, reproduced signature-for-signature (including its exact XML doc text) - this is the fixed
// interface every other service depends on to validate a ProjectId belongs to the caller's tenant
// (§15's DIP note), and the one and only accepted way to do so (§15's Design & build checklist:
// "no service queries projects.Projects directly via its own EF model").

namespace AgentPlatform.ProjectsService.Application.Interfaces;

using AgentPlatform.ProjectsService.Application.Models;

/// <summary>Read-only project lookups — the seam every other scoped service depends on.</summary>
public interface IProjectReader
{
    /// <remarks>
    /// Steps:
    /// 1. Look up the project by id.
    /// 2. Return null if it doesn't exist OR belongs to a different
    ///    tenant than the caller's current TenantContext — the two
    ///    cases are indistinguishable to the caller, by design, so a
    ///    cross-tenant project id can never be used to probe existence.
    /// </remarks>
    Task<ProjectSummary?> FindAsync(Guid projectId);

    Task<IReadOnlyList<ProjectSummary>> ListForTenantAsync();
}
