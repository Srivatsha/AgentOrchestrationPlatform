// File: DtfReconcilingWorkflowRunReader.cs
// The real IWorkflowRunReader implementation. Lives in Application, not Infrastructure, because
// it composes only this component's own Application-level ports (IWorkflowRunRepository,
// IWorkflowRunDispatcher, IRunListStore) - no concrete SDK type crosses into this class.
//
// build-run-status-sync (spec §23): the Runner now records Running, Paused, Retrying and the final
// status in execution.RunHistory as they happen, so the table is trustworthy without anyone opening a
// run. This reader therefore no longer reconciles the list (Section 22 C6 did, up to 50 engine reads
// per list call). It keeps one job: a single-run read still asks the engine and persists a FINAL
// status the Runner could not record - a run that began before the Runner recorded finals, a run the
// engine terminated, or an orchestration fault that never reached the Runner's last command. It never
// persists an unfinished status, which is the Runner's to write.

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>Reads runs, reconciling their stored status with the Durable Task engine first.</summary>
public sealed class DtfReconcilingWorkflowRunReader : IWorkflowRunReader
{
    private readonly IWorkflowRunRepository _repository;
    private readonly IWorkflowRunDispatcher _dispatcher;
    private readonly IRunListStore _listStore;
    private readonly ILogger<DtfReconcilingWorkflowRunReader> _logger;

    /// <summary>Creates the reader.</summary>
    /// <param name="repository">Persisted run rows.</param>
    /// <param name="dispatcher">Live engine state.</param>
    /// <param name="listStore">Names, filters and the cancellation-requested fact.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public DtfReconcilingWorkflowRunReader(
        IWorkflowRunRepository repository,
        IWorkflowRunDispatcher dispatcher,
        IRunListStore listStore,
        ILogger<DtfReconcilingWorkflowRunReader> logger)
    {
        _repository = repository;
        _dispatcher = dispatcher;
        _listStore = listStore;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<RunSummary> GetAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default)
    {
        var (run, outputPayloadJson) = await ReconcileAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
        var details = await _listStore.GetDetailsAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);

        // A run that ended Failed on a named step carries it in its output; surface it as its own fields (build-run-failure-status).
        var failure = run.Status == Domain.Enums.RunStatus.Failed ? RunFailureReader.FromOutput(outputPayloadJson) : null;

        return new RunSummary(run.RunId, run.Status, run.WorkflowVersionId, run.StartedAt, run.CompletedAt, outputPayloadJson, details, Failure: failure);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RunSummary>> ListAsync(TenantId tenantId, RunListFilter filter, int pageSize, int offset, CancellationToken cancellationToken = default)
    {
        var rows = await _listStore.ListAsync(tenantId, filter, pageSize, offset, cancellationToken).ConfigureAwait(false);
        return rows.Select(r => new RunSummary(r.RunId, r.Status, r.WorkflowVersionId, r.StartedAt, r.CompletedAt, null, r.Details)).ToList();
    }

    /// <summary>
    /// Reads the persisted row (tenant-scoped), observes the engine, and persists the observed status
    /// only when it is final (see this file's header for why never an unfinished one).
    /// </summary>
    private async Task<(Domain.Entities.WorkflowRun Run, string? OutputPayloadJson)> ReconcileAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken)
    {
        var run = await _repository.GetByIdAsync(runId, tenantId, cancellationToken).ConfigureAwait(false)
            ?? throw new RunNotFoundException(runId.ToString());

        var (observedStatus, outputPayloadJson) = await _dispatcher.GetStatusAsync(runId, cancellationToken).ConfigureAwait(false);

        if (observedStatus is { } status && run.ReconcileObservedStatus(status, DateTime.UtcNow) && Domain.Entities.WorkflowRun.IsTerminalStatus(status))
        {
            try
            {
                await _repository.UpdateStatusAsync(run, outputPayloadJson, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Best-effort, per this interface's own Steps text: a failed reconciliation write
                // must not fail the read - the caller still gets the freshly observed status.
                _logger.LogWarning(ex, "Failed to persist reconciled status for run {RunId}; returning the observed status anyway.", runId);
            }
        }

        return (run, outputPayloadJson);
    }
}
