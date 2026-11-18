// File: IRunStepDetailsService.cs
// The ports behind GET /api/v1/runs/{runId}/steps/{nodeId}?visit=N. Split two ways (ISP / DIP) so the
// interpretation logic, the part worth testing, depends on no SQL:
//   IRunStepUsageReader      the LLM calls the cost ledger recorded for one run step
//   IRunStepDetailsService   composes the run reader, the engine history and the usage reader into a RunStepDetails

using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Reads the cost ledger rows of one run step.</summary>
public interface IRunStepUsageReader
{
    /// <summary>
    /// Reads the LLM calls recorded for a node of a run inside a time window. The tenant is part of the
    /// query, so another tenant's rows can never be returned even for a run id that exists.
    /// </summary>
    /// <param name="runId">The run (already tenant-checked by the caller).</param>
    /// <param name="tenantId">The calling tenant, from validated claims.</param>
    /// <param name="nodeId">The graph node id; the reader derives the ledger's node key from it with the shared function.</param>
    /// <param name="from">Inclusive lower bound of RecordedAt (the visit's start), UTC.</param>
    /// <param name="to">Inclusive upper bound (the visit's end), UTC; null for no upper bound (the visit is still running).</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The matching calls and totals, plus whether the run has ledger rows that carry no node.</returns>
    Task<StepUsageLedger> ReadAsync(RunId runId, TenantId tenantId, string nodeId, DateTime from, DateTime? to, CancellationToken cancellationToken = default);
}

/// <summary>Builds a run step's details.</summary>
public interface IRunStepDetailsService
{
    /// <summary>Builds the details of one step visit, tenant-scoped.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="tenantId">The calling tenant, from validated claims.</param>
    /// <param name="nodeId">The graph node id.</param>
    /// <param name="visit">Which visit of the node (1 = first).</param>
    /// <param name="cancellationToken">Cancels the build.</param>
    /// <returns>The details, or null when the run has no such step visit.</returns>
    /// <exception cref="Domain.Exceptions.RunNotFoundException">No such run for this tenant (identical for another tenant's run).</exception>
    Task<RunStepDetails?> GetStepDetailsAsync(RunId runId, TenantId tenantId, string nodeId, int visit, CancellationToken cancellationToken = default);
}
