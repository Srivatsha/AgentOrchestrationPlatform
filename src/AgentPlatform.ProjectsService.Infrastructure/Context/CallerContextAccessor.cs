// File: CallerContextAccessor.cs
// The concrete, host-populated implementation of ICallerContextAccessor - see that interface's
// header for why this ambient port exists at all. Modeled directly on
// AgentPlatform.MultiTenancy.Infrastructure.Middleware.TenantContextAccessor, including its static
// AsyncLocal<Guid?> backing store: although nothing in this component bakes this accessor into an
// EF Core compiled-query closure the way TenantQueryFilterExtensions does for TenantId (so the
// specific model-cache hazard that file's header describes does not apply here), a static
// AsyncLocal is still the correct choice on its own merits - it scopes "who is calling" to the
// logical call flow (one ASP.NET Core request, or one orchestration step), exactly like the tenant
// slot, rather than to whichever DI-scoped instance happens to get injected where.
//
// Whichever host eventually exposes this component's services over HTTP (not part of this chunk's
// own scope - no Api/Worker project ships here, matching build-multitenancy-library's own
// library-only shape) is responsible for calling SetCurrent once per request, after authenticating
// the caller, mirroring TenantResolutionMiddleware's job for the tenant slot.

using AgentPlatform.ProjectsService.Application.Interfaces;

namespace AgentPlatform.ProjectsService.Infrastructure.Context;

/// <summary>Host-populated implementation of <see cref="ICallerContextAccessor"/>. See this file's
/// header for why a static <see cref="AsyncLocal{T}"/> backs it.</summary>
public sealed class CallerContextAccessor : ICallerContextAccessor
{
    private static readonly AsyncLocal<Guid?> AmbientCaller = new();

    /// <inheritdoc />
    public Guid CurrentUserId => AmbientCaller.Value
        ?? throw new InvalidOperationException("No caller has been resolved for this request/scope. The hosting layer must call CallerContextAccessor.SetCurrent after authenticating the caller.");

    /// <summary>
    /// Populates the ambient caller for the current request/scope's logical call flow. Called
    /// exactly once per request by the hosting layer, after authenticating the caller.
    /// </summary>
    /// <param name="userId">The authenticated caller's user id.</param>
    /// <exception cref="ArgumentException">Thrown if <paramref name="userId"/> is <see cref="Guid.Empty"/>.</exception>
    /// <exception cref="InvalidOperationException">Thrown if called more than once within the
    /// same logical call flow without an intervening reset - a scope's caller must never change
    /// mid-request.</exception>
    public void SetCurrent(Guid userId)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A caller identity cannot be Guid.Empty.", nameof(userId));
        }

        if (AmbientCaller.Value is not null)
        {
            throw new InvalidOperationException(
                "CallerContextAccessor.SetCurrent was called more than once for the same request " +
                "flow. The resolved caller for a request must never change mid-request.");
        }

        AmbientCaller.Value = userId;
    }

    /// <summary>
    /// Clears the ambient caller for the current logical call flow. Test-only: production code
    /// never needs to "un-resolve" a caller mid-request, but a test simulating multiple sequential
    /// requests within one physical async flow needs a clean slate per simulated request.
    /// </summary>
    public static void ResetForTesting() => AmbientCaller.Value = null;
}
