// File: TenantContextNotSetException.cs
// Thrown by ITenantContextAccessor.Current when code reads the ambient tenant before the
// resolution middleware has populated it for the current request/scope. This is deliberately
// a loud failure rather than a fallback to "no tenant" or a default tenant - per this library's
// Definition of Done, no default-tenant fallback exists anywhere, and a caller that reads
// Current before resolution is a bug in that caller (wrong middleware order, or a background
// code path that never goes through tenant resolution at all) that must fail immediately and
// visibly, not silently leak cross-tenant data.

namespace AgentPlatform.MultiTenancy.Domain.Exceptions;

/// <summary>
/// Thrown when <c>ITenantContextAccessor.Current</c> is read before tenant resolution has
/// populated it for the current request or orchestration scope.
/// </summary>
public sealed class TenantContextNotSetException : Exception
{
    /// <summary>
    /// Creates the exception with a message pointing at the most likely root cause.
    /// </summary>
    public TenantContextNotSetException()
        : base(
            "ITenantContextAccessor.Current was read before tenant resolution populated it. " +
            "This usually means TenantResolutionMiddleware is missing or registered too late " +
            "in the pipeline, or this code is running on a path (a background job, a non-HTTP " +
            "entry point) that never goes through tenant resolution at all. There is no default " +
            "tenant to fall back to by design.")
    {
    }
}
