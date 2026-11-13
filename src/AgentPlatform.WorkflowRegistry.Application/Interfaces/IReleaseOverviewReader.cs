// File: IReleaseOverviewReader.cs
// Tenant-wide read side for the Release console's Environments list. Separate from
// IWorkflowVersionCatalog (one workflow at a time) per ISP: the list needs a paged cross-workflow
// read and nothing else. Read-only; it never changes promotion state or rules.

using AgentPlatform.WorkflowRegistry.Application.Models;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Reads what is live in each environment, per workflow, for the current tenant.</summary>
public interface IReleaseOverviewReader
{
    /// <summary>The page size used when the caller gives none.</summary>
    const int DefaultPageSize = 25;

    /// <summary>The largest page size honoured; larger requests are clamped to this.</summary>
    const int MaxPageSize = 100;

    /// <summary>Returns one page of the release overview for the current tenant.</summary>
    /// <param name="projectId">Optional filter to one project's workflows.</param>
    /// <param name="pageSize">Requested page size; clamped to 1..<see cref="MaxPageSize"/>, defaulting to <see cref="DefaultPageSize"/> when null.</param>
    /// <param name="cursor">The <see cref="ReleaseOverviewPage.NextCursor"/> from the previous page, or null for the first page.</param>
    /// <exception cref="ArgumentException">The cursor is not one this reader issued.</exception>
    Task<ReleaseOverviewPage> GetPageAsync(Guid? projectId, int? pageSize, string? cursor, IReadOnlyCollection<Guid>? accessibleProjectIds = null);
}
