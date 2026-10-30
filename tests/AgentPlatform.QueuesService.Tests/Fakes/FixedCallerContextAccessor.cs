// File: FixedCallerContextAccessor.cs
// Minimal ICallerContextAccessor double returning a fixed caller, matching build-projects-service's
// own FixedCallerContextAccessor precedent.

namespace AgentPlatform.QueuesService.Tests.Fakes;

using AgentPlatform.QueuesService.Application.Interfaces;

public sealed class FixedCallerContextAccessor : ICallerContextAccessor
{
    public FixedCallerContextAccessor(Guid userId) => CurrentUserId = userId;

    public Guid CurrentUserId { get; }
}
