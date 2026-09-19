// File: LoadGraphActivity.cs
// The Durable Task Framework activity that fetches the graph document to execute.
// Per component-technical-specification.md §7 Step 1 ("Load the graph document (an
// activity call - fetched once from the Workflow Registry, then held in
// orchestration state)"), this MUST be an activity and not a direct call from the
// orchestrator body: a repository lookup is I/O, and DTF activities are the only
// place I/O is safe to perform, because their recorded result - not the call
// itself - is what gets replayed after a process restart.

using System.Threading;
using System.Threading.Tasks;
using AgentPlatform.Skeleton.Application.Dtos;
using AgentPlatform.Skeleton.Application.Interfaces;
using AgentPlatform.Skeleton.Application.Mapping;
using DurableTask.Core;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Skeleton.Infrastructure.Orchestration;

/// <summary>Activity that resolves a workflow id to its graph document via <see cref="IWorkflowGraphRepository"/>.</summary>
public sealed class LoadGraphActivity : AsyncTaskActivity<string, GraphDocumentDto>
{
    private readonly IWorkflowGraphRepository _graphRepository;
    private readonly ILogger<LoadGraphActivity> _logger;

    /// <summary>Creates the activity with the graph repository it delegates the actual lookup to.</summary>
    /// <param name="graphRepository">The (stub, in this chunk) Workflow Registry port.</param>
    /// <param name="logger">Structured logger for this activity's invocations.</param>
    public LoadGraphActivity(IWorkflowGraphRepository graphRepository, ILogger<LoadGraphActivity> logger)
    {
        _graphRepository = graphRepository;
        _logger = logger;
    }

    /// <summary>
    /// Fetches and maps the graph document for the given workflow id.
    /// </summary>
    /// <param name="context">The DTF task context for this activity invocation.</param>
    /// <param name="workflowId">The workflow id to load the graph for.</param>
    /// <returns>The wire-shaped graph document, ready for the orchestrator to convert back to a Domain entity.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Delegate the actual lookup to IWorkflowGraphRepository - this is the one
    ///    call in the whole run that reaches outside the process for the graph
    ///    definition itself.
    /// 2. Map the validated Domain WorkflowGraphDocument into its flat Dto shape,
    ///    since DTF's JSON-based activity result serialization needs a plain,
    ///    constructor-free-of-invariants shape to round-trip.
    /// </remarks>
    protected override async Task<GraphDocumentDto> ExecuteAsync(TaskContext context, string workflowId)
    {
        _logger.LogInformation("Loading graph document for workflow {WorkflowId}.", workflowId);
        var graph = await _graphRepository.GetGraphAsync(workflowId, CancellationToken.None).ConfigureAwait(false);
        return GraphDocumentMapper.ToDto(graph);
    }
}
