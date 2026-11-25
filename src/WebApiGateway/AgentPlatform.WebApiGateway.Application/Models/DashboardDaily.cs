// File: DashboardDaily.cs
// Response shapes of the Dashboard's daily-buckets read (GET /api/v1/dashboard/daily), added in the
// build-console-polish final round for the Dashboard charts. Additive: nothing in DashboardSummary changes.
// Completed, Failed and Cancelled use the same definition as the summary tiles (a terminal run counted by the
// day of its CompletedAt) and LlmCostUsd sums observability.CostLedger.CostUsd by the day of RecordedAt, the
// same source as the summary's cost tile. Days are UTC calendar days.

namespace AgentPlatform.WebApiGateway.Application.Models;

/// <summary>One UTC calendar day of run outcomes and LLM cost.</summary>
/// <param name="Date">The UTC day as yyyy-MM-dd.</param>
/// <param name="Completed">Runs that reached Completed on this day (CompletedAt).</param>
/// <param name="Failed">Runs that reached Failed on this day.</param>
/// <param name="Cancelled">Runs that reached Cancelled on this day.</param>
/// <param name="LlmCostUsd">Summed CostLedger.CostUsd recorded on this day.</param>
public sealed record DailyBucket(string Date, int Completed, int Failed, int Cancelled, decimal LlmCostUsd);

/// <summary>The daily buckets, one per day, oldest first, zero-filled.</summary>
/// <param name="Days">The buckets.</param>
public sealed record DashboardDaily(IReadOnlyList<DailyBucket> Days);
