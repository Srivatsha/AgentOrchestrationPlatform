// File: UsageModels.cs
// Input and output shapes of the usage report: the query (already authorised by the caller, so it carries
// the project ids the caller may see), one aggregated row, and the result with totals.

using AgentPlatform.LlmGateway.Domain.Enums;

namespace AgentPlatform.LlmGateway.Application.Models;

/// <summary>A usage query over observability.CostLedger for one tenant.</summary>
/// <param name="TenantId">The tenant (from the validated token).</param>
/// <param name="FromDate">First UTC day included.</param>
/// <param name="ToDate">Last UTC day included.</param>
/// <param name="ProjectId">Optional single-project filter.</param>
/// <param name="AllowedProjectIds">When not null, only rows of these projects are counted (a Project Owner's own projects); null means tenant-wide.</param>
/// <param name="GroupBy">The dimensions to group by.</param>
public sealed record UsageQuery(
    Guid TenantId,
    DateOnly FromDate,
    DateOnly ToDate,
    Guid? ProjectId,
    IReadOnlyCollection<Guid>? AllowedProjectIds,
    UsageGroupBy GroupBy);

/// <summary>One aggregated usage row. Dimensions that were not grouped by are null.</summary>
/// <param name="ProjectId">Project, when grouped by project (null also for unattributed calls).</param>
/// <param name="ProjectName">Project name, when available.</param>
/// <param name="UserId">User, when grouped by user (null also for unattributed calls).</param>
/// <param name="UserDisplayName">User display name, when available.</param>
/// <param name="Provider">Provider, when grouped by model.</param>
/// <param name="Model">Model, when grouped by model.</param>
/// <param name="Day">UTC day, when grouped by day.</param>
/// <param name="PromptTokens">Summed prompt tokens.</param>
/// <param name="CompletionTokens">Summed completion tokens.</param>
/// <param name="CostUsd">Summed cost in USD.</param>
/// <param name="CallCount">Number of calls.</param>
public sealed record UsageRow(
    Guid? ProjectId,
    string? ProjectName,
    Guid? UserId,
    string? UserDisplayName,
    string? Provider,
    string? Model,
    DateOnly? Day,
    long PromptTokens,
    long CompletionTokens,
    decimal CostUsd,
    int CallCount);

/// <summary>The usage report: rows plus totals over the same filter.</summary>
/// <param name="Rows">The aggregated rows.</param>
/// <param name="TotalPromptTokens">Sum of prompt tokens over all rows.</param>
/// <param name="TotalCompletionTokens">Sum of completion tokens over all rows.</param>
/// <param name="TotalCostUsd">Sum of cost over all rows.</param>
/// <param name="TotalCallCount">Sum of calls over all rows.</param>
public sealed record UsageResult(
    IReadOnlyList<UsageRow> Rows,
    long TotalPromptTokens,
    long TotalCompletionTokens,
    decimal TotalCostUsd,
    int TotalCallCount);
