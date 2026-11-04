// File: DtfReconcilingWorkflowRunReader.cs
// The real IWorkflowRunReader implementation. Lives in Application, not Infrastructure, because
// it composes only this component's own Application-level ports (IWorkflowRunRepository,
// IWorkflowRunDispatcher, IRunListStore) - no concrete SDK type crosses into this class.
//
// Section 22 (C6): the list used to return last-persisted statuses without reconciling, so a status
// filter, a "Running" tab and live refresh would all have gone stale. ListAsync now reconciles the
// bounded set of non-final rows in the filter's scope first - see MaxReconcilePerList.

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>Reads runs, reconciling their stored status with the Durable Task engine first.</summary>
public sealed class DtfReconcilingWorkflowRunReader : IWorkflowRunReader
{
    /// <summary>
    /// The most non-final rows one list call reconciles. Bounds the cost of a list: each reconcile
    /// is a few indexed reads, and a tenant's active runs are capped by the quota guard, so the cap
    /// is not normally reached; it is the safety net that keeps a pathological backlog from turning
    /// one list request into thousands of engine reads.
    /// </summary>
    public const int MaxReconcilePerList = 50;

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

        return new RunSummary(run.RunId, run.Status, run.WorkflowVersionId, run.StartedAt, run.CompletedAt, outputPayloadJson, details);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RunSummary>> ListAsync(TenantId tenantId, RunListFilter filter, int pageSize, int offset, CancellationToken cancellationToken = default)
    {
        var stale = await _listStore.ListNonTerminalRunIdsAsync(tenantId, filter, MaxReconcilePerList, cancellationToken).ConfigureAwait(false);
        foreach (var runId in stale)
        {
            try
            {
                await ReconcileAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
            }
            catch (RunNotFoundException)
            {
                // Deleted between the two reads; nothing to reconcile.
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One unreadable engine instance must not fail the whole list.
                _logger.LogWarning(ex, "Could not reconcile run {RunId} while listing; its stored status is returned as is.", runId);
            }
        }

        var rows = await _listStore.ListAsync(tenantId, filter, pageSize, offset, cancellationToken).ConfigureAwait(false);
        return rows.Select(r => new RunSummary(r.RunId, r.Status, r.WorkflowVersionId, r.StartedAt, r.CompletedAt, null, r.Details)).ToList();
    }

    /// <summary>
    /// Reads the persisted row (tenant-scoped), observes the engine, and persists a changed status.
    /// </summary>
    private async Task<(Domain.Entities.WorkflowRun Run, string? OutputPayloadJson)> ReconcileAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken)
    {
        var run = await _repository.GetByIdAsync(runId, tenantId, cancellationToken).ConfigureAwait(false)
            ?? throw new RunNotFoundException(runId.ToString());

        var (observedStatus, outputPayloadJson) = await _dispatcher.GetStatusAsync(runId, cancellationToken).ConfigureAwait(false);

        if (observedStatus is { } status && run.ReconcileObservedStatus(status, DateTime.UtcNow))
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
