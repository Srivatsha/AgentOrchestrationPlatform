// File: LoggingDomainEventPublisher.cs
// The documented stub IDomainEventPublisher implementation - see that interface's file header
// for why no real event bus/message bus is wired here: that platform-wide tooling decision has
// not been made yet, matching build-observability-library's own NullTelemetryExporter precedent
// for an identically-shaped open decision. Logs at Information level with every field a real
// subscriber would need, so the moment a real bus exists, replacing this class (not the interface,
// not any caller) is the only change required.

using Microsoft.Extensions.Logging;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.Events;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Events;

/// <summary>Logs <see cref="WorkflowPromotedEvent"/> instead of delivering them to a real event
/// bus - see this file's header for why.</summary>
public sealed class LoggingDomainEventPublisher : IDomainEventPublisher
{
    private readonly ILogger<LoggingDomainEventPublisher> _logger;

    /// <summary>Creates the publisher.</summary>
    /// <param name="logger">Where the event is logged.</param>
    public LoggingDomainEventPublisher(ILogger<LoggingDomainEventPublisher> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public Task PublishAsync(WorkflowPromotedEvent @event, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "WorkflowPromoted: workflow {WorkflowId} version {VersionId} is now live in {Environment} as of {PromotedAtUtc:o}. " +
            "No event bus is wired yet (open platform-wide tooling decision) - this is a logged stand-in, not a delivered event.",
            @event.WorkflowId, @event.PromotedVersionId, @event.Environment, @event.PromotedAtUtc);

        return Task.CompletedTask;
    }
}
