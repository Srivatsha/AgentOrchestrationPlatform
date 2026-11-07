// File: ReleaseOverviewModels.cs
// Read models for the Release console's Environments list: one row per workflow showing its latest
// draft and, for every environment, the version currently live there. Display-only joins (author
// and promoter names) live here, not on the Domain entities. There is deliberately no "pending
// promotion" status: the Registry persists none, so the only forward-looking signal offered is the
// derived DraftAheadOfLive flag, computed from version numbers at read time.

namespace AgentPlatform.WorkflowRegistry.Application.Models;

/// <summary>The workflow's newest version, when it is still in Draft status (null once the newest version has been promoted).</summary>
/// <param name="VersionId">The version's identity.</param>
/// <param name="VersionNumber">1-based sequence within the workflow.</param>
/// <param name="CreatedAtUtc">Creation time, UTC.</param>
/// <param name="AuthorId">The authoring user's id.</param>
/// <param name="AuthorDisplayName">The author's display name, or null if it could not be resolved.</param>
public sealed record ReleaseDraftInfo(Guid VersionId, int VersionNumber, DateTime CreatedAtUtc, Guid AuthorId, string? AuthorDisplayName);

/// <summary>The version live in one environment for one workflow.</summary>
/// <param name="Environment">The environment code, as in <c>ref.EnvironmentCodes</c>.</param>
/// <param name="VersionId">The live version's id, or null when nothing was ever promoted there.</param>
/// <param name="VersionNumber">The live version's number, or null.</param>
/// <param name="PromotedAtUtc">When the pointer was last set, or null.</param>
/// <param name="PromotedBy">Who performed the promotion or rollback that set the pointer, or null if no history row matches.</param>
/// <param name="PromotedByDisplayName">That user's display name, or null.</param>
/// <param name="DraftAheadOfLive">True when a latest draft exists and is newer than the live version (or nothing is live). Derived, not stored.</param>
public sealed record ReleaseEnvironmentLive(
    string Environment,
    Guid? VersionId,
    int? VersionNumber,
    DateTime? PromotedAtUtc,
    Guid? PromotedBy,
    string? PromotedByDisplayName,
    bool DraftAheadOfLive);

/// <summary>One workflow's row in the release overview.</summary>
/// <param name="WorkflowId">The workflow's identity.</param>
/// <param name="Name">Display name.</param>
/// <param name="ProjectId">Owning project, or null if ungrouped.</param>
/// <param name="LatestDraft">The newest Draft version, or null when none exists.</param>
/// <param name="Environments">One entry per environment, in the same order as <see cref="ReleaseOverviewPage.Environments"/>.</param>
public sealed record ReleaseWorkflowRow(
    Guid WorkflowId,
    string Name,
    Guid? ProjectId,
    ReleaseDraftInfo? LatestDraft,
    IReadOnlyList<ReleaseEnvironmentLive> Environments);

/// <summary>One page of the release overview.</summary>
/// <param name="Environments">Every environment code from <c>ref.EnvironmentCodes</c>, in promotion order.</param>
/// <param name="Items">The workflows on this page, ordered by name then id.</param>
/// <param name="NextCursor">Opaque cursor for the next page, or null on the last page.</param>
public sealed record ReleaseOverviewPage(
    IReadOnlyList<string> Environments,
    IReadOnlyList<ReleaseWorkflowRow> Items,
    string? NextCursor);
