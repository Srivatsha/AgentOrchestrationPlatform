// File: DurableTaskSchemaEnsureHostedService.cs
// Ensures this component's Durable Task Framework task hub ("AgentPlatform", see
// DurableTaskDispatchOptions.cs) exists before this host starts accepting traffic. This Gateway
// is a DTF CLIENT only (it never runs a TaskHubWorker dequeue loop - that is
// build-agent-runner-executor's future job), but CreateIfNotExistsAsync is an idempotent schema/
// task-hub provisioning call on IOrchestrationService, safely callable by any process, not
// exclusively a worker concern - the same call build-walking-skeleton's own
// DurableTaskWorkerHostedService makes for its own, differently-named task hub. Without this,
// scheduling an instance against a brand-new task hub name that no worker has ever provisioned
// would fail, since this Gateway is the FIRST thing in the whole platform to reference the
// "AgentPlatform" task hub name - no Runner exists yet to have provisioned it first.

using DurableTask.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>Provisions the Durable Task Framework task hub this component dispatches into, on host startup.</summary>
public sealed class DurableTaskSchemaEnsureHostedService : IHostedService
{
    /// <summary>The SQL Server-backed orchestration service whose task hub this call provisions.</summary>
    private readonly IOrchestrationService _orchestrationService;
    /// <summary>Structured logger for provisioning outcome.</summary>
    private readonly ILogger<DurableTaskSchemaEnsureHostedService> _logger;

    /// <summary>Creates the hosted service over the orchestration service whose schema/task hub must exist first.</summary>
    /// <param name="orchestrationService">The SQL Server-backed orchestration service to provision.</param>
    /// <param name="logger">Structured logger for provisioning outcome.</param>
    public DurableTaskSchemaEnsureHostedService(IOrchestrationService orchestrationService, ILogger<DurableTaskSchemaEnsureHostedService> logger)
    {
        _orchestrationService = orchestrationService;
        _logger = logger;
    }

    /// <summary>
    /// Calls <see cref="IOrchestrationService.CreateIfNotExistsAsync"/> - idempotent, safe on
    /// every restart.
    /// </summary>
    /// <param name="cancellationToken">Signaled if host startup is aborted.</param>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Ensuring Durable Task Framework task hub 'AgentPlatform' exists.");
        await _orchestrationService.CreateIfNotExistsAsync().ConfigureAwait(false);
    }

    /// <summary>No-op: this host never starts a dequeue loop to stop.</summary>
    /// <param name="cancellationToken">Unused.</param>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
