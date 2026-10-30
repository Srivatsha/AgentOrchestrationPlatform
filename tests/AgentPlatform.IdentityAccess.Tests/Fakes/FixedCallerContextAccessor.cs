// File: FixedCallerContextAccessor.cs
// Minimal ICallerContextAccessor test double, fixed to a given value for its lifetime - matching
// build-projects-service's own Fakes/FixedAccessors.cs precedent.

namespace AgentPlatform.IdentityAccess.Tests.Fakes;

using AgentPlatform.IdentityAccess.Application.Interfaces;

public sealed class FixedCallerContextAccessor : ICallerContextAccessor
{
    public FixedCallerContextAccessor(Guid userId) => CurrentUserId = userId;

    public Guid CurrentUserId { get; }
}
