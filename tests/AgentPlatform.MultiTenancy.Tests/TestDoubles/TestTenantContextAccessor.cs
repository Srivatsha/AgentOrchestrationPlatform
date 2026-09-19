// File: TestTenantContextAccessor.cs
// A directly-settable ITenantContextAccessor used only by this test project, standing in for
// what TenantResolutionMiddleware would populate in production. This is a legitimate test
// double for "who is the current caller" (a scoped value middleware normally sets) - it does
// NOT fake the system under test, which is the real EF Core global query filter mechanism
// (TenantQueryFilterExtensions.ApplyTenantFilters) evaluated against a real SQL Server database
// in every isolation test that uses it.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.Exceptions;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Tests.TestDoubles;

/// <summary>
/// Test-only <see cref="ITenantContextAccessor"/> whose <see cref="Current"/> tenant is set
/// directly by the test, rather than by <c>TenantResolutionMiddleware</c>.
/// </summary>
public sealed class TestTenantContextAccessor : ITenantContextAccessor
{
    private TenantId? _current;

    /// <summary>
    /// Sets or reads the tenant this accessor currently reports. Reading before setting throws
    /// <see cref="TenantContextNotSetException"/>, matching the production accessor's fail-closed
    /// behavior.
    /// </summary>
    public TenantId Current
    {
        get => _current ?? throw new TenantContextNotSetException();
        set => _current = value;
    }
}
