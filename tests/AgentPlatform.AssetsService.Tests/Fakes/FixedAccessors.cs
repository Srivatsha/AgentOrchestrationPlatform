// File: FixedAccessors.cs
// Minimal ITenantContextAccessor/ICallerContextAccessor test doubles, fixed to a given value for
// their lifetime - matching build-projects-service's own Fakes/FixedAccessors.cs precedent.

namespace AgentPlatform.AssetsService.Tests.Fakes;

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

public sealed class FixedTenantContextAccessor : ITenantContextAccessor
{
    public FixedTenantContextAccessor(Guid tenantId) => Current = new TenantId(tenantId);

    public TenantId Current { get; }
}

public sealed class FixedCallerContextAccessor : ICallerContextAccessor
{
    public FixedCallerContextAccessor(Guid userId) => CurrentUserId = userId;

    public Guid CurrentUserId { get; }
}
