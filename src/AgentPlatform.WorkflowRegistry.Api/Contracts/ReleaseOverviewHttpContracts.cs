// File: ReleaseOverviewHttpContracts.cs
// Wire DTOs for GET /api/v1/workflows/release-overview. Mapped from the Application read models at
// the Api boundary so the wire shape can evolve independently.

namespace AgentPlatform.WorkflowRegistry.Api.Contracts;

/// <summary>The workflow's newest version, when it is still a Draft.</summary>
public sealed record ReleaseDraftHttpDto(Guid VersionId, int VersionNumber, DateTime CreatedAtUtc, Guid AuthorId, string? AuthorDisplayName);

/// <summary>What is live in one environment; the version fields are null when nothing was promoted there.</summary>
public sealed record ReleaseEnvironmentHttpDto(
    string Environment,
    Guid? VersionId,
    int? VersionNumber,
    DateTime? PromotedAtUtc,
    Guid? PromotedBy,
    string? PromotedByDisplayName,
    bool DraftAheadOfLive);

/// <summary>One workflow's row. ProjectName (added by build-workflow-names-per-project) is the owning project's name, resolved server-side for a project the caller may reach; null for no project.</summary>
public sealed record ReleaseWorkflowHttpDto(
    Guid WorkflowId,
    string Name,
    Guid? ProjectId,
    ReleaseDraftHttpDto? LatestDraft,
    IReadOnlyList<ReleaseEnvironmentHttpDto> Environments,
    string? ProjectName = null);

/// <summary>One page of the overview.</summary>
public sealed record ReleaseOverviewHttpResponse(
    IReadOnlyList<string> Environments,
    IReadOnlyList<ReleaseWorkflowHttpDto> Items,
    string? NextCursor);
