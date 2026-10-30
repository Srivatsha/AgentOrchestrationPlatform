// File: FixedAccessors.cs
// Minimal ITenantContextAccessor/ICallerContextAccessor test doubles, fixed to a given value for
// their lifetime - matching build-approvals-hitl's TestSupport.FixedTenantContextAccessor precedent.

namespace AgentPlatform.ProjectsService.Tests.Fakes;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.ProjectsService.Application.Interfaces;

/// <summary>Minimal <see cref="ITenantContextAccessor"/> double returning a fixed tenant for its lifetime.</summary>
public sealed class FixedTenantContextAccessor : ITenantContextAccessor
{
    /// <summary>Creates the double, fixing <see cref="Current"/> to <paramref name="tenantId"/>.</summary>
    /// <param name="tenantId">The tenant this accessor always reports as ambient.</param>
    public FixedTenantContextAccessor(Guid tenantId) => Current = new TenantId(tenantId);

    /// <inheritdoc />
    public TenantId Current { get; }
}

/// <summary>Minimal <see cref="ICallerContextAccessor"/> double returning a fixed caller for its lifetime.</summary>
public sealed class FixedCallerContextAccessor : ICallerContextAccessor
{
    /// <summary>Creates the double, fixing <see cref="CurrentUserId"/> to <paramref name="userId"/>.</summary>
    /// <param name="userId">The user this accessor always reports as the ambient caller.</param>
    public FixedCallerContextAccessor(Guid userId) => CurrentUserId = userId;

    /// <inheritdoc />
    public Guid CurrentUserId { get; }
}
