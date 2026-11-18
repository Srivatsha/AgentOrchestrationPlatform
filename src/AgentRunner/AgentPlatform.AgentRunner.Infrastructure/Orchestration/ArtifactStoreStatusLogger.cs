// File: ArtifactStoreStatusLogger.cs
// A startup notice for the artifact store (build-connector-framework S17). When Artifacts:Backend is not configured on the Runner, large tool results are NOT
// stored and the model gets a summary with artifactUnavailable ARTIFACT_STORE_NOT_CONFIGURED: working, but easy to miss. This hosted service writes one
// Warning line at start-up in that case, so an operator sees it in the Runner's log. It logs the fact only: no setting value, key or path.

using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Application.Services;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>Logs a Warning at start-up when no artifact backend is configured.</summary>
public sealed class ArtifactStoreStatusLogger : IHostedService
{
    /// <summary>The fixed text of the warning (a test and an operator can search for it).</summary>
    public const string DisabledMessage = "Artifacts:Backend is not set: large tool results will not be stored and the model will receive a summary marked ARTIFACT_STORE_NOT_CONFIGURED. Set Artifacts:Backend to Local or S3 to enable the artifact store.";

    private readonly IArtifactWriter _writer;
    private readonly ILogger<ArtifactStoreStatusLogger> _logger;

    /// <summary>Creates the logger service.</summary>
    /// <param name="writer">The registered writer; the disabled one means no backend.</param>
    /// <param name="logger">Logger.</param>
    public ArtifactStoreStatusLogger(IArtifactWriter writer, ILogger<ArtifactStoreStatusLogger> logger)
    {
        _writer = writer;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. If the registered writer is the disabled one, log the fixed Warning; otherwise log nothing.
    /// </remarks>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (_writer is DisabledArtifactWriter)
        {
            _logger.LogWarning(DisabledMessage);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}