// File: RunnerIdentityStartupLogger.cs
// Logs this Runner's identity once at start-up (build-run-origin): Runner ID, machine name and OS account. No secrets are involved.

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

using AgentPlatform.AgentRunner.Application.Models;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

/// <summary>Writes one NLog line with the Runner identity when the host starts.</summary>
public sealed class RunnerIdentityStartupLogger : IHostedService
{
    private readonly RunnerIdentity _identity;
    private readonly ILogger<RunnerIdentityStartupLogger> _logger;

    /// <summary>Creates the logger service.</summary>
    /// <param name="identity">This Runner's identity.</param>
    /// <param name="logger">The logger.</param>
    public RunnerIdentityStartupLogger(RunnerIdentity identity, ILogger<RunnerIdentityStartupLogger> logger)
    {
        _identity = identity;
        _logger = logger;
    }

    /// <summary>Logs the identity once.</summary>
    /// <param name="cancellationToken">Unused.</param>
    /// <returns>A completed task.</returns>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Runner identity: RunnerId {RunnerId}, machine {MachineName}, running as {RunAsAccount}.", _identity.RunnerId, _identity.MachineName, _identity.RunAsAccount);
        return Task.CompletedTask;
    }

    /// <summary>Nothing to stop.</summary>
    /// <param name="cancellationToken">Unused.</param>
    /// <returns>A completed task.</returns>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
