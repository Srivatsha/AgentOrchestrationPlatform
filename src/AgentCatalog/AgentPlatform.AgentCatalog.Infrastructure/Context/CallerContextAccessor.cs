// File: CallerContextAccessor.cs
// Host-populated implementation of ICallerContextAccessor, modeled on the Projects, Queues, Assets and
// Identity services' accessors: a static AsyncLocal scoped to the logical request flow, set once by the
// Gateway's caller-context middleware from the validated "sub" claim. There is no default caller to fall
// back to: reading it before the host populated it throws, so a code path that forgot to authenticate
// fails closed instead of acting as nobody.

using AgentPlatform.AgentCatalog.Application.Interfaces;

namespace AgentPlatform.AgentCatalog.Infrastructure.Context;

/// <summary>Holds the authenticated caller's user id for the current request.</summary>
public sealed class CallerContextAccessor : ICallerContextAccessor
{
    private static readonly AsyncLocal<Guid?> AmbientCaller = new();

    /// <inheritdoc />
    public Guid CurrentUserId => AmbientCaller.Value
        ?? throw new InvalidOperationException("No caller has been resolved for this request. The host must call CallerContextAccessor.SetCurrent after authenticating the caller.");

    /// <summary>Sets the caller for the current request flow; called once by the host, after authentication.</summary>
    /// <param name="userId">The authenticated caller's user id.</param>
    /// <exception cref="ArgumentException">When <paramref name="userId"/> is empty.</exception>
    /// <exception cref="InvalidOperationException">When a caller was already set in this flow.</exception>
    public void SetCurrent(Guid userId)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("A caller identity cannot be Guid.Empty.", nameof(userId));
        }

        if (AmbientCaller.Value is not null)
        {
            throw new InvalidOperationException("The caller was already set for this request flow and must never change mid-request.");
        }

        AmbientCaller.Value = userId;
    }

    /// <summary>Clears the caller; for tests that simulate several requests in one async flow.</summary>
    public static void ResetForTesting() => AmbientCaller.Value = null;
}
