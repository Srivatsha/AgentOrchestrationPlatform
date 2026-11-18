// File: DurableTaskWorkerHostedService.cs
// The IHostedService that actually starts and stops the Durable Task Framework
// TaskHubWorker alongside the Runner's own host lifecycle. This is the one piece
// of "real DTF TaskHubWorker setup" that must run inside the Worker host and
// nowhere else - the WebApi composition root never registers this service, since
// it only ever needs the client side (DurableTaskRunService/TaskHubClient), not a
// dequeue loop.

using System.Threading;
using System.Threading.Tasks;
using DurableTask.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Skeleton.Infrastructure.Orchestration;

/// <summary>Starts the DTF <see cref="TaskHubWorker"/> on host startup and stops it gracefully on shutdown.</summary>
public sealed class DurableTaskWorkerHostedService : IHostedService
{
    private readonly IOrchestrationService _orchestrationService;
    private readonly TaskHubWorker _taskHubWorker;
    private readonly ILogger<DurableTaskWorkerHostedService> _logger;

    /// <summary>Creates the hosted service over the worker and the orchestration service it needs to provision first.</summary>
    /// <param name="orchestrationService">The SQL Server-backed orchestration service whose schema must exist before the worker can dequeue work.</param>
    /// <param name="taskHubWorker">The fully configured worker (orchestrations and activities already registered) to start/stop.</param>
    /// <param name="logger">Structured logger for worker lifecycle events.</param>
    public DurableTaskWorkerHostedService(IOrchestrationService orchestrationService, TaskHubWorker taskHubWorker, ILogger<DurableTaskWorkerHostedService> logger)
    {
        _orchestrationService = orchestrationService;
        _taskHubWorker = taskHubWorker;
        _logger = logger;
    }

    /// <summary>
    /// Ensures the DTF SQL schema exists, then starts the worker's dequeue loop.
    /// </summary>
    /// <param name="cancellationToken">Signaled if host startup is aborted.</param>
    /// <returns>A task that completes once the worker has started.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Call CreateIfNotExistsAsync so a fresh AgentPlatformDev database gets
    ///    the DTF SQL Server schema provisioned automatically on first run - this
    ///    is idempotent, so it is also safe to call every subsequent restart.
    /// 2. Start the TaskHubWorker, which begins polling the SQL-backed queues for
    ///    orchestration and activity work items.
    /// </remarks>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Ensuring Durable Task Framework SQL schema exists.");
        await _orchestrationService.CreateIfNotExistsAsync().ConfigureAwait(false);

        _logger.LogInformation("Starting Durable Task Framework TaskHubWorker.");
        await _taskHubWorker.StartAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Stops the worker's dequeue loop gracefully, letting in-flight work items finish.
    /// </summary>
    /// <param name="cancellationToken">Signaled if shutdown should be expedited.</param>
    /// <returns>A task that completes once the worker has stopped.</returns>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Stopping Durable Task Framework TaskHubWorker.");
        await _taskHubWorker.StopAsync(isForced: false).ConfigureAwait(false);
    }
}
