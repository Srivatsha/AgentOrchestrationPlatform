// File: WorkflowRunService.cs
// The concrete implementation of IWorkflowRunService, holding the actual orchestration-triggering
// logic per component-technical-specification.md §3's own SOLID/SRP text ("controllers translate
// HTTP <-> application calls only; IWorkflowRunService holds the actual orchestration-triggering
// logic, independently testable without ASP.NET Core in the loop"). Composes five narrower ports
// (DIP) rather than reaching into any concrete Infrastructure type directly - this class can be,
// and is, unit tested with fakes for every one of them (see
// tests/AgentPlatform.WebApiGateway.Tests/Unit/WorkflowRunServiceTests.cs).

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Entities;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Application.Services;

/// <summary>The real <see cref="IWorkflowRunService"/> implementation.</summary>
public sealed class WorkflowRunService : IWorkflowRunService
{
    /// <summary>Resolves and validates the promoted version a requested workflow should run.</summary>
    private readonly IPromotedWorkflowVersionResolver _versionResolver;
    /// <summary>Enforces the calling tenant's active-run quota before a new run is accepted.</summary>
    private readonly IRunQuotaGuard _quotaGuard;
    /// <summary>Makes the quota check and the insert one step per tenant.</summary>
    private readonly IRunStartGate _startGate;
    /// <summary>Persists the run's thin pointer row (<c>execution.RunHistory</c>).</summary>
    private readonly IWorkflowRunRepository _repository;
    /// <summary>Schedules the Durable Task Framework orchestration instance for a new run.</summary>
    private readonly IWorkflowRunDispatcher _dispatcher;
    /// <summary>Reads a run's current, DTF-reconciled status.</summary>
    private readonly IWorkflowRunReader _reader;
    /// <summary>The environment (Dev/Staging/Prod) this API instance serves - configured once at startup.</summary>
    private readonly EnvironmentName _servedEnvironment;
    /// <summary>Structured logger for run lifecycle events.</summary>
    private readonly ILogger<WorkflowRunService> _logger;

    /// <summary>
    /// Creates the service over its six collaborating ports and this API instance's configured
    /// environment.
    /// </summary>
    /// <param name="versionResolver">Resolves and validates the promoted version to run.</param>
    /// <param name="quotaGuard">Enforces the tenant's active-run quota.</param>
    /// <param name="startGate">Makes the quota check and the insert one step per tenant.</param>
    /// <param name="repository">Persists the run's thin pointer row.</param>
    /// <param name="dispatcher">Schedules the Durable Task Framework orchestration instance.</param>
    /// <param name="reader">Reads a run's current, DTF-reconciled status.</param>
    /// <param name="servedEnvironment">The environment this API instance serves - configured once
    /// at startup, never accepted per-request.</param>
    /// <param name="logger">Structured logger for run lifecycle events (OWASP A09).</param>
    public WorkflowRunService(
        IPromotedWorkflowVersionResolver versionResolver,
        IRunQuotaGuard quotaGuard,
        IRunStartGate startGate,
        IWorkflowRunRepository repository,
        IWorkflowRunDispatcher dispatcher,
        IWorkflowRunReader reader,
        EnvironmentName servedEnvironment,
        ILogger<WorkflowRunService> logger)
    {
        _versionResolver = versionResolver;
        _quotaGuard = quotaGuard;
        _startGate = startGate;
        _repository = repository;
        _dispatcher = dispatcher;
        _reader = reader;
        _servedEnvironment = servedEnvironment;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps (see IWorkflowRunService.cs for the full contract-level documentation):
    /// 1. Resolve and validate the promoted version for this API instance's environment.
    /// 2. If the tenant looks full, re-check its active runs against the engine. Before the gate, so
    ///    the gate's transaction holds only a count and an insert, and a failed status write can't
    ///    abort it and silently release the lock.
    ///    Then, inside the tenant's run-start gate, so concurrent starts can't all see the same free
    ///    slot: enforce the active-run quota.
    /// 3. Still inside the gate: construct a new WorkflowRun in Queued status and persist it, along
    ///    with its input payload.
    /// 3b. When the caller supplied a pre-dispatch contributor (in-process callers only), run it now: the row exists and nothing is dispatched yet. If it throws, cancel the
    ///    still-Queued run (best effort) and rethrow, so a failed contributor means no run started.
    /// 4. Dispatch a Durable Task Framework orchestration instance for it, keyed by RunId.
    /// 5. Return the RunId - dispatch is fire-and-forget from the caller's perspective.
    /// </remarks>
    public async Task<RunId> StartRunAsync(StartRunRequest request, TenantId tenantId)
    {
        var workflowVersionId = await _versionResolver
            .ResolvePromotedVersionAsync(request.WorkflowId, _servedEnvironment)
            .ConfigureAwait(false);

        var runId = request.PresetRunId is { } preset && preset != Guid.Empty ? new RunId(preset) : RunId.New();
        var run = new WorkflowRun(runId, tenantId, workflowVersionId, request.TriggerId, request.RerunOfRunId, request.StartedByUserId) { IntakeMessageId = request.IntakeMessageId };

        await _quotaGuard.ReconcileIfAtCapacityAsync(tenantId).ConfigureAwait(false);

        await _startGate.RunExclusiveAsync(tenantId, async () =>
        {
            await _quotaGuard.EnsureCapacityAsync(tenantId).ConfigureAwait(false);
            await _repository.InsertAsync(run, request.InputPayloadJson).ConfigureAwait(false);
        }).ConfigureAwait(false);

        _logger.LogInformation(
            "Starting run {RunId} for tenant {TenantId}, workflow version {WorkflowVersionId}.",
            runId, tenantId, workflowVersionId);

        if (request.PreDispatch is { } contributor)
        {
            try
            {
                await contributor.BeforeDispatchAsync(new RunPreDispatchContext(tenantId.Value, runId.Value, request.WorkflowId.Value), CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                await CancelUnstartedAsync(runId).ConfigureAwait(false);
                throw;
            }
        }

        // Cancellation race (section 22): the claim is one conditional UPDATE (Queued -> Dispatched,
        // unless a cancel request exists). If a canceller got there first the run is already
        // Cancelled and nothing is dispatched.
        if (!await _repository.TryClaimForDispatchAsync(runId).ConfigureAwait(false))
        {
            _logger.LogInformation("Run {RunId} was cancelled before it was dispatched; not handing it to the task hub.", runId);
            return runId;
        }

        await _dispatcher
            .DispatchAsync(runId, workflowVersionId, request.InputPayloadJson)
            .ConfigureAwait(false);

        // A canceller that saw the claim but no orchestration instance yet (we had not finished
        // creating it) relies on this re-check: the instance now exists, so deliver the signal.
        if (await _repository.IsCancellationRequestedAsync(runId).ConfigureAwait(false))
        {
            _logger.LogInformation("Run {RunId} had a cancellation requested while it was being dispatched; signalling it now.", runId);
            await _dispatcher.TryRaiseCancelAsync(runId).ConfigureAwait(false);
        }

        return runId;
    }

    /// <summary>Cancels a run that was inserted but must not be dispatched (a pre-dispatch contributor failed). Best effort: a failure is logged and never hides the original error.</summary>
    /// <param name="runId">The Queued run.</param>
    /// <returns>A task that completes when the attempt was made.</returns>
    private async Task CancelUnstartedAsync(RunId runId)
    {
        try
        {
            await _repository.TryCancelQueuedAsync(runId, DateTime.UtcNow).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError("Run {RunId} could not be cancelled after its pre-dispatch step failed ({FailureType}); it stays Queued and is never dispatched.", runId, ex.GetType().Name);
        }
    }

    /// <inheritdoc />
    public Task<RunSummary> GetRunAsync(RunId runId, TenantId tenantId) =>
        _reader.GetAsync(runId, tenantId);
}
