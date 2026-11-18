// File: IDomainEventPublisher.cs
// The DIP seam IPromotionService.PromoteAsync's Step 4 ("Emit a WorkflowPromoted event so
// Runners can pre-warm caches") depends on. No platform-wide message bus/event bus decision has
// been made yet (component-technical-specification.md's own "Definition of overall done" lists
// this as an open tooling decision still to be made explicitly) - this component cannot make that
// choice unilaterally, so its Infrastructure implementation
// (Infrastructure/Events/LoggingDomainEventPublisher.cs) is a documented, honest stub that logs
// the event via ILogger rather than pretending to deliver it anywhere, exactly the same shape
// build-observability-library's NullTelemetryExporter took for its own open vendor decision. Any
// component that later needs to react to this event (a Runner's cache) integrates by replacing
// this implementation, not by this component reaching into another component's internals.

using AgentPlatform.WorkflowRegistry.Domain.Events;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Publishes domain events raised by this component.</summary>
public interface IDomainEventPublisher
{
    /// <summary>Publishes a <see cref="WorkflowPromotedEvent"/> after a promotion has committed.</summary>
    /// <param name="event">The event to publish.</param>
    /// <param name="cancellationToken">Propagates cancellation of the publish attempt.</param>
    Task PublishAsync(WorkflowPromotedEvent @event, CancellationToken cancellationToken = default);
}
