// File: IUsageQueryService.cs
// The usage report over observability.CostLedger: tokens, cost and call counts grouped by project, user,
// model and day, always scoped to one tenant. The caller computes which projects the requester may see
// and passes them in; this service applies them as a filter and never decides authorisation itself.

using AgentPlatform.LlmGateway.Application.Models;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Aggregates LLM usage for one tenant.</summary>
public interface IUsageQueryService
{
    /// <summary>Runs a usage query.</summary>
    /// <param name="query">The tenant, date range, filters and grouping.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Aggregated rows and totals.</returns>
    Task<UsageResult> QueryAsync(UsageQuery query, CancellationToken ct);
}
