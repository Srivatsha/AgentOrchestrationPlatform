// File: LoadGraphActivity.cs
// The DTF activity that fetches the graph document to execute, per §7 Step 1 ("Load the graph
// document (an activity call - fetched once from the Workflow Registry, then held in
// orchestration state)"). This MUST be an activity, never a direct call from the orchestrator
// body: a registry lookup is real I/O, and DTF activities are the only place I/O is safe to
// perform, because their recorded result - not the call itself - is what gets replayed after a
// process restart (the mechanism this chunk's replay proof depends on).

using AgentPlatform.AgentRunner.Application.Dtos;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Mapping;
using AgentPlatform.AgentRunner.Application.Models;
using DurableTask.Core;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>Activity that resolves a promoted workflow version id to its graph document via <see cref="IWorkflowGraphSource"/>.</summary>
public sealed class LoadGraphActivity : AsyncTaskActivity<Guid, LoadedGraphDto>
{
    private readonly IWorkflowGraphSource _graphSource;
    private readonly IRunStatusRecorder _runStatusRecorder;
    private readonly ILogger<LoadGraphActivity> _logger;

    /// <summary>Creates the activity with the graph source it delegates the actual lookup to.</summary>
    /// <param name="graphSource">The real Workflow Registry-backed port.</param>
    /// <param name="runStatusRecorder">Records the run as Running.</param>
    /// <param name="logger">Structured logger for this activity's invocations.</param>
    public LoadGraphActivity(IWorkflowGraphSource graphSource, IRunStatusRecorder runStatusRecorder, ILogger<LoadGraphActivity> logger)
    {
        _graphSource = graphSource;
        _runStatusRecorder = runStatusRecorder;
        _logger = logger;
    }

    /// <summary>
    /// Fetches and maps the graph document for the given promoted workflow version.
    /// </summary>
    /// <param name="context">The DTF task context for this activity invocation.</param>
    /// <param name="workflowVersionId">The promoted version id to load the graph for.</param>
    /// <returns>The wire-shaped graph document and owning TenantId, ready for the orchestrator to convert back to a Domain entity.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Delegate the actual lookup to IWorkflowGraphSource - the one call in the whole run that
    ///    reaches outside the process for the graph definition itself, always fetched fresh (never
    ///    trusting a stale copy the Gateway might have carried through its own dispatch payload).
    /// 2. Map the validated Domain WorkflowGraphDocument into its flat Dto shape, since DTF's
    ///    JSON-based activity result serialization needs a plain, constructor-free-of-invariants
    ///    shape to round-trip on replay.
    /// 3. Wrap it with the resolved TenantId (see LoadedGraphDto.cs's own header for why this
    ///    rides alongside the graph rather than through WorkflowRunInput).
    /// 4. Mark the run Running. Here rather than in a new activity because this one already runs
    ///    first on every run, so in-flight runs replay the same commands. A failed write is only
    ///    logged: it can't lose work, and a credentialed node then fails closed at the Broker.
    /// </remarks>
    protected override async Task<LoadedGraphDto> ExecuteAsync(TaskContext context, Guid workflowVersionId)
    {
        _logger.LogInformation("Loading graph document for workflow version {WorkflowVersionId}.", workflowVersionId);
        var lookup = await _graphSource.GetGraphAsync(workflowVersionId, CancellationToken.None).ConfigureAwait(false);
        var loaded = new LoadedGraphDto(lookup.TenantId, GraphDocumentMapper.ToDto(lookup.Graph), lookup.WorkflowId);

        try
        {
            await _runStatusRecorder.RecordAsync(context.OrchestrationInstance.InstanceId, RecordedRunStatus.Running, null, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not mark run {InstanceId} as Running; a credentialed node in it will be refused.", context.OrchestrationInstance.InstanceId);
        }

        return loaded;
    }
}
