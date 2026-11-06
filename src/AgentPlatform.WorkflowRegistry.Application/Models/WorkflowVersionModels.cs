// File: WorkflowVersionModels.cs
// Read models for the version-history and promotion panels in Studio. Kept separate from the
// Domain entities on purpose: they carry display-only joins (author display name, which
// environments a version is live in) that no write path needs.

using AgentPlatform.WorkflowRegistry.Domain.Entities;

namespace AgentPlatform.WorkflowRegistry.Application.Models;

/// <summary>One row of a workflow's version history.</summary>
/// <param name="VersionId">The version's identity.</param>
/// <param name="VersionNumber">1-based sequence within the workflow.</param>
/// <param name="Status">"Draft", "Promoted" or "Archived".</param>
/// <param name="AuthorId">The authoring user's id.</param>
/// <param name="AuthorDisplayName">The author's display name, or null if it could not be resolved.</param>
/// <param name="CreatedAtUtc">Creation time, UTC.</param>
/// <param name="Environments">Environments whose live pointer is currently this version.</param>
/// <param name="IsHead">True for the newest version - the one an editor opens and the base for conflict checks.</param>
public sealed record WorkflowVersionSummary(
    Guid VersionId,
    int VersionNumber,
    string Status,
    Guid AuthorId,
    string? AuthorDisplayName,
    DateTime CreatedAtUtc,
    IReadOnlyList<string> Environments,
    bool IsHead);

/// <summary>A version together with its full graph document.</summary>
/// <param name="Summary">The version's metadata.</param>
/// <param name="Graph">The graph this version froze.</param>
public sealed record WorkflowVersionDetail(WorkflowVersionSummary Summary, WorkflowGraphDocument Graph);

/// <summary>Which version is live in one environment.</summary>
/// <param name="Environment">"Dev", "Staging" or "Prod".</param>
/// <param name="VersionId">Live version id, or null if never promoted there.</param>
/// <param name="VersionNumber">Live version number, or null.</param>
/// <param name="PromotedAtUtc">When it went live, or null.</param>
/// <param name="RequiresSeparateApprover">Whether a change here must be approved by someone other than the version's author.</param>
public sealed record EnvironmentPromotionState(string Environment, Guid? VersionId, int? VersionNumber, DateTime? PromotedAtUtc, bool RequiresSeparateApprover);

/// <summary>One audit-trail entry (promote or rollback).</summary>
/// <param name="Action">"Promote" or "Rollback".</param>
/// <param name="Environment">The environment affected.</param>
/// <param name="FromVersionNumber">Version live before, or null for a first promotion.</param>
/// <param name="ToVersionNumber">Version live after.</param>
/// <param name="PerformedBy">The acting user's id.</param>
/// <param name="PerformedByDisplayName">The acting user's display name, or null if unresolved.</param>
/// <param name="PerformedAtUtc">When it happened, UTC.</param>
public sealed record PromotionHistoryItem(
    string Action,
    string Environment,
    int? FromVersionNumber,
    int ToVersionNumber,
    Guid PerformedBy,
    string? PerformedByDisplayName,
    DateTime PerformedAtUtc);

/// <summary>Everything the promotion panel renders, in one read.</summary>
/// <param name="Environments">One entry per environment, in Dev, Staging, Prod order.</param>
/// <param name="History">Most recent first, capped.</param>
public sealed record PromotionOverview(
    IReadOnlyList<EnvironmentPromotionState> Environments,
    IReadOnlyList<PromotionHistoryItem> History);

/// <summary>A credential scope a version would be granted when promoted.</summary>
/// <param name="TargetType">The connector, for example <c>HttpApi</c>.</param>
/// <param name="ScopeName">The scope, for example <c>invoke</c>.</param>
public sealed record CredentialScopeUse(string TargetType, string ScopeName);

/// <summary>Whether a version could be promoted, and what an approver should know before doing it.</summary>
/// <param name="Issues">Problems that block promotion; empty if there are none.</param>
/// <param name="CredentialScopes">The credential scopes promoting it would grant.</param>
public sealed record PromotionCheck(IReadOnlyList<AgentPlatform.WorkflowRegistry.Domain.Entities.PromotionIssue> Issues, IReadOnlyList<CredentialScopeUse> CredentialScopes);
