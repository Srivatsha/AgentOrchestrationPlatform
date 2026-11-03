// File: WorkflowVersionHttpContracts.cs
// Wire DTOs for the version-history, restore and promotion-overview endpoints. Mapped from the
// Application read models at the Api boundary so the wire shape can evolve independently.

namespace AgentPlatform.WorkflowRegistry.Api.Contracts;

/// <summary>One version in a history listing.</summary>
public sealed record WorkflowVersionSummaryHttpDto(
    Guid VersionId,
    int VersionNumber,
    string Status,
    Guid AuthorId,
    string? AuthorDisplayName,
    DateTime CreatedAtUtc,
    IReadOnlyList<string> Environments,
    bool IsHead);

/// <summary>A version plus its graph document.</summary>
public sealed class WorkflowVersionDetailHttpResponse
{
    /// <summary>The version's metadata.</summary>
    public WorkflowVersionSummaryHttpDto Version { get; set; } = null!;

    /// <summary>The graph this version froze.</summary>
    public GraphDocumentHttpResponse Graph { get; set; } = new();
}

/// <summary>Live version for one environment.</summary>
public sealed record EnvironmentPromotionHttpDto(string Environment, Guid? VersionId, int? VersionNumber, DateTime? PromotedAtUtc);

/// <summary>One promotion/rollback audit entry.</summary>
public sealed record PromotionHistoryHttpDto(
    string Action,
    string Environment,
    int? FromVersionNumber,
    int ToVersionNumber,
    Guid PerformedBy,
    string? PerformedByDisplayName,
    DateTime PerformedAtUtc);

/// <summary>The promotion panel's whole read.</summary>
public sealed record PromotionOverviewHttpResponse(
    bool MakerCheckerRequired,
    IReadOnlyList<EnvironmentPromotionHttpDto> Environments,
    IReadOnlyList<PromotionHistoryHttpDto> History);
