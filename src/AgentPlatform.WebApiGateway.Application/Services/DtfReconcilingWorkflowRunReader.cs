// File: DtfReconcilingWorkflowRunReader.cs
// The real IWorkflowRunReader implementation. Lives in Application, not Infrastructure, because
// it composes only two of this component's own Application-level ports (IWorkflowRunRepository,
// IWorkflowRunDispatcher) - no concrete SDK type crosses into this class, so it carries no
// Infrastructure dependency to isolate, unlike WorkflowRunService's sibling composition of the
// same shape (both classes follow the identical "compose narrow ports, let DI wire the concrete
// Infrastructure types behind them" pattern).

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>The real <see cref="IWorkflowRunReader"/>, reconciling a persisted run against live Durable Task Framework state.</summary>
public sealed class DtfReconcilingWorkflowRunReader : IWorkflowRunReader
{
    /// <summary>Persisted run storage.</summary>
    private readonly IWorkflowRunRepository _repository;
    /// <summary>Live Durable Task Framework status queries.</summary>
    private readonly IWorkflowRunDispatcher _dispatcher;
    /// <summary>Structured logger for reconciliation-write failures (best-effort, never fatal to the read).</summary>
    private readonly ILogger<DtfReconcilingWorkflowRunReader> _logger;

    /// <summary>Creates the reader over the run repository and dispatcher.</summary>
    /// <param name="repository">Persisted run storage.</param>
    /// <param name="dispatcher">Live Durable Task Framework status queries.</param>
    /// <param name="logger">Structured logger for reconciliation-write failures (best-effort, never fatal to the read).</param>
    public DtfReconcilingWorkflowRunReader(IWorkflowRunRepository repository, IWorkflowRunDispatcher dispatcher, ILogger<DtfReconcilingWorkflowRunReader> logger)
    {
        _repository = repository;
        _dispatcher = dispatcher;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<RunSummary> GetAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default)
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
            catch (Exception ex)
            {
                // Best-effort, per this interface's own Steps text: a failed reconciliation write
                // must not fail the read - the caller still gets the freshly observed status this
                // call just computed, even if persisting it for next time did not succeed.
                _logger.LogWarning(ex, "Failed to persist reconciled status for run {RunId}; returning the observed status anyway.", runId);
            }
        }

        return new RunSummary(run.RunId, run.Status, run.WorkflowVersionId, run.StartedAt, run.CompletedAt, outputPayloadJson);
    }

    /// <inheritdoc />
    /// <remarks>Maps each persisted row directly - see this interface's own remarks for why this
    /// list does not reconcile every row against live DTF state the way GetAsync does for one run.</remarks>
    public async Task<IReadOnlyList<RunSummary>> ListAsync(TenantId tenantId, int pageSize, int offset, Guid? projectId = null, CancellationToken cancellationToken = default)
    {
        var runs = await _repository.ListAsync(tenantId, pageSize, offset, projectId, cancellationToken).ConfigureAwait(false);
        return runs.Select(run => new RunSummary(run.RunId, run.Status, run.WorkflowVersionId, run.StartedAt, run.CompletedAt, null)).ToList();
    }
}
