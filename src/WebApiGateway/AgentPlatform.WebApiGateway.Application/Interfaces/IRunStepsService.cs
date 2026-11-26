// File: IRunStepsService.cs
// The ports behind the run readability routes (build-run-readability, phase A):
//   IRunLedgerReader    reads a run's whole cost ledger once (so a page does not ask the database once per step)
//   IRunStepsService    builds the paged Steps tab (steps, issues, totals) and serves full cleaned payloads

using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Reads the whole cost ledger of a run in one round trip.</summary>
public interface IRunLedgerReader
{
    /// <summary>
    /// Reads every ledger row of the run (capped), attributing each to one of the given node ids by node key.
    /// The tenant is part of the query, so another tenant's rows can never be returned.
    /// </summary>
    /// <param name="runId">The run (already tenant-checked by the caller).</param>
    /// <param name="tenantId">The calling tenant, from validated claims.</param>
    /// <param name="nodeIds">The node ids the run's history knows; rows whose key matches none stay unattributed.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The attributed rows plus whole-run totals.</returns>
    Task<RunLedger> ReadRunAsync(RunId runId, TenantId tenantId, IReadOnlyCollection<string> nodeIds, CancellationToken cancellationToken = default);
}

/// <summary>Builds the run readability read models.</summary>
public interface IRunStepsService
{
    /// <summary>Builds one page of the Steps tab with the run's issues and totals.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="tenantId">The calling tenant, from validated claims.</param>
    /// <param name="query">Paging and filters (already range-checked by the caller).</param>
    /// <param name="cancellationToken">Cancels the build.</param>
    /// <returns>The page.</returns>
    /// <exception cref="Domain.Exceptions.RunNotFoundException">No such run for this tenant.</exception>
    Task<RunStepsPage> GetStepsAsync(RunId runId, TenantId tenantId, RunStepsQuery query, CancellationToken cancellationToken = default);

    /// <summary>Returns a step's full cleaned input or output.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="tenantId">The calling tenant, from validated claims.</param>
    /// <param name="nodeId">The graph node id.</param>
    /// <param name="visit">Which visit (1 = first).</param>
    /// <param name="part">"input" or "output".</param>
    /// <param name="cancellationToken">Cancels the build.</param>
    /// <returns>The text, or null when the run has no such step visit or the part is unknown.</returns>
    Task<RunPayloadText?> GetStepPayloadAsync(RunId runId, TenantId tenantId, string nodeId, int visit, string part, CancellationToken cancellationToken = default);

    /// <summary>Returns an agent tool call's full cleaned arguments or result (as recorded, which the Runner capped at 2,000 characters).</summary>
    /// <param name="runId">The run.</param>
    /// <param name="tenantId">The calling tenant, from validated claims.</param>
    /// <param name="nodeId">The graph node id.</param>
    /// <param name="visit">Which visit (1 = first).</param>
    /// <param name="index">0-based recorded index of the call.</param>
    /// <param name="part">"arguments" or "result".</param>
    /// <param name="cancellationToken">Cancels the build.</param>
    /// <returns>The text, or null when the step, the call or the part is unknown.</returns>
    Task<RunPayloadText?> GetToolCallPayloadAsync(RunId runId, TenantId tenantId, string nodeId, int visit, int index, string part, CancellationToken cancellationToken = default);
}
