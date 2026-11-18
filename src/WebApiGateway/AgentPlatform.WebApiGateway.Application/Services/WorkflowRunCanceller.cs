// File: WorkflowRunCanceller.cs
// The concrete IWorkflowRunCanceller and IWorkflowRunRerunner (component-technical-specification.md
// section 22). Composes only this component's own Application ports (repository, reader, dispatcher,
// run list store, run service), so it is unit-testable with fakes and carries no Durable Task type:
// that stays in Infrastructure behind IWorkflowRunDispatcher.TryRaiseCancelAsync.

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Entities;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>Cancels and re-runs runs; see <see cref="IWorkflowRunCanceller"/> and <see cref="IWorkflowRunRerunner"/>.</summary>
public sealed class WorkflowRunCanceller : IWorkflowRunCanceller, IWorkflowRunRerunner
{
    /// <summary>The longest cancellation reason stored (matches execution.RunCancellationRequests.Reason).</summary>
    public const int MaxReasonLength = 500;

    private readonly IWorkflowRunRepository _repository;
    private readonly IWorkflowRunReader _reader;
    private readonly IWorkflowRunDispatcher _dispatcher;
    private readonly IRunListStore _listStore;
    private readonly IWorkflowRunService _runService;
    private readonly ILogger<WorkflowRunCanceller> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="repository">Run rows and cancellation requests.</param>
    /// <param name="reader">Tenant-checked, reconciling read of a run.</param>
    /// <param name="dispatcher">Raises the cancel event.</param>
    /// <param name="listStore">Resolves the source run's workflow for a re-run.</param>
    /// <param name="runService">Starts the new run for a re-run.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public WorkflowRunCanceller(
        IWorkflowRunRepository repository,
        IWorkflowRunReader reader,
        IWorkflowRunDispatcher dispatcher,
        IRunListStore listStore,
        IWorkflowRunService runService,
        ILogger<WorkflowRunCanceller> logger)
    {
        _repository = repository;
        _reader = reader;
        _dispatcher = dispatcher;
        _listStore = listStore;
        _runService = runService;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// A repeat request records nothing new but still re-sends the signal. That is safe - the
    /// orchestration treats a second signal as already known - and it means a request whose first
    /// signal failed transiently is not stuck as "requested" forever.
    /// </remarks>
    public async Task RequestCancelAsync(RunId runId, TenantId tenantId, UserId requestedBy, string? reason, CancellationToken cancellationToken)
    {
        var run = await _reader.GetAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
        if (WorkflowRun.IsTerminalStatus(run.Status))
        {
            throw new RunAlreadyTerminalException(runId.ToString(), run.Status.ToString());
        }

        var trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmedReason is { Length: > MaxReasonLength })
        {
            trimmedReason = trimmedReason[..MaxReasonLength];
        }

        var recorded = await _repository.RecordCancellationRequestAsync(runId, requestedBy, trimmedReason, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation(
            "Cancellation of run {RunId} requested by {RequestedBy} (status {Status}, new request: {NewRequest}).",
            runId, requestedBy, run.Status, recorded);

        if (run.Status == Domain.Enums.RunStatus.Queued
            && await _repository.TryCancelQueuedAsync(runId, DateTime.UtcNow, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogInformation("Run {RunId} was still Queued with no orchestration instance; cancelled directly.", runId);
            return;
        }

        var raised = await _dispatcher.TryRaiseCancelAsync(runId, cancellationToken).ConfigureAwait(false);
        if (!raised)
        {
            _logger.LogInformation(
                "Run {RunId} has no orchestration instance yet; the starter's post-dispatch check will deliver the cancel signal.", runId);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the source run (tenant-checked: another tenant's run is "not found").
    /// 2. Read its stored input from execution.RunInputs and its workflow from the run's version;
    ///    refuse when that workflow has been soft-deleted (the run row still shows its name).
    /// 3. Start a new run of that workflow through the same path a manual start takes, so quota, the
    ///    promoted-version lookup and dispatch behave identically; the request carries RerunOfRunId and the
    ///    re-running user as the new run's starter (usage attribution).
    /// The source run is never modified.
    /// </remarks>
    public async Task<RunId> RerunAsync(RunId sourceRunId, TenantId tenantId, CancellationToken cancellationToken, Guid? startedByUserId = null)
    {
        _ = await _reader.GetAsync(sourceRunId, tenantId, cancellationToken).ConfigureAwait(false);

        var details = await _listStore.GetDetailsAsync(sourceRunId, tenantId, cancellationToken).ConfigureAwait(false)
            ?? throw new RunNotFoundException(sourceRunId.ToString());
        var input = await _repository.GetInputPayloadAsync(sourceRunId, tenantId, cancellationToken).ConfigureAwait(false)
            ?? throw new RunRerunSourceUnavailableException(sourceRunId.ToString());

        if (details.WorkflowDeleted)
        {
            // Soft delete (migration 0027): the history keeps its name, but nothing new may start.
            throw new RunRerunWorkflowDeletedException(sourceRunId.ToString(), details.WorkflowName);
        }

        if (details.WorkflowId is not { } workflowId)
        {
            throw new RunRerunSourceUnavailableException(sourceRunId.ToString());
        }

        return await _runService
            .StartRunAsync(new StartRunRequest(new WorkflowId(workflowId), input, sourceRunId.Value, startedByUserId), tenantId)
            .ConfigureAwait(false);
    }
}
