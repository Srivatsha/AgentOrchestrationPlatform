// File: AgentRunnerWorkerHostedService.cs
// The IHostedService that starts/stops this component's Durable Task Framework TaskHubWorker
// alongside the Worker host's own lifecycle - the same role
// AgentPlatform.Skeleton.Infrastructure.Orchestration.DurableTaskWorkerHostedService plays for the
// walking skeleton, ported rather than referenced (this component does not depend on
// AgentPlatform.Skeleton.* - see this chunk's own dispatch brief: "porting and extending the
// skeleton's interpreter rather than editing AgentPlatform.Skeleton.* in place, so Tier 0's
// approved artifact stays intact").
namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

using AgentPlatform.AgentRunner.Infrastructure.Options;
using DurableTask.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>Starts the DTF <see cref="TaskHubWorker"/> on host startup and stops it gracefully on shutdown.</summary>
public sealed class AgentRunnerWorkerHostedService : IHostedService
{
    private readonly IOrchestrationService _orchestrationService;
    private readonly TaskHubWorker _taskHubWorker;
    private readonly ILogger<AgentRunnerWorkerHostedService> _logger;
    private readonly EffectiveOrchestrationConcurrency _concurrency;

    /// <summary>Creates the hosted service over the worker and the orchestration service whose schema must exist before it can dequeue work.</summary>
    /// <param name="orchestrationService">The SQL Server-backed orchestration service.</param>
    /// <param name="taskHubWorker">The fully configured worker (orchestration and activities already registered).</param>
    /// <param name="logger">Structured logger for worker lifecycle events.</param>
    /// <param name="concurrency">The validated Durable Task concurrency limits, logged at start-up.</param>
    public AgentRunnerWorkerHostedService(IOrchestrationService orchestrationService, TaskHubWorker taskHubWorker, ILogger<AgentRunnerWorkerHostedService> logger, EffectiveOrchestrationConcurrency concurrency)
    {
        _orchestrationService = orchestrationService;
        _taskHubWorker = taskHubWorker;
        _logger = logger;
        _concurrency = concurrency;
    }

    /// <summary>Logs the effective concurrency, ensures the DTF SQL schema exists (idempotent - safe on every restart), then starts the worker's dequeue loop.</summary>
    /// <param name="cancellationToken">Signaled if host startup is aborted.</param>
    /// <remarks>
    /// Steps:
    /// 1. Log the effective orchestration and activity concurrency and whether each is a default.
    /// 2. Create the DTF schema if missing.
    /// 3. Start the worker.
    /// </remarks>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Agent Runner Durable Task concurrency: MaxConcurrentOrchestrations={Orchestrations} ({OrchestrationSource}), MaxConcurrentActivities={Activities} ({ActivitySource}), CPU count {Cpus}.",
            _concurrency.MaxConcurrentOrchestrations, _concurrency.OrchestrationsDefaulted ? "default" : "configured",
            _concurrency.MaxConcurrentActivities, _concurrency.ActivitiesDefaulted ? "default" : "configured",
            Environment.ProcessorCount);
        _logger.LogInformation("Ensuring Durable Task Framework SQL schema exists for task hub 'AgentPlatform'.");
        await _orchestrationService.CreateIfNotExistsAsync().ConfigureAwait(false);

        _logger.LogInformation("Starting Agent Runner's Durable Task Framework TaskHubWorker.");
        await _taskHubWorker.StartAsync().ConfigureAwait(false);
    }

    /// <summary>Stops the worker's dequeue loop gracefully, letting in-flight work items finish.</summary>
    /// <param name="cancellationToken">Signaled if shutdown should be expedited.</param>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Stopping Agent Runner's Durable Task Framework TaskHubWorker.");
        await _taskHubWorker.StopAsync(isForced: false).ConfigureAwait(false);
    }
}
