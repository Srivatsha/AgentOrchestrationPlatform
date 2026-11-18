// File: ITenantScopeRunner.cs
// The port for IN-PROCESS callers that act for one tenant without an HTTP request (build-platform-api-consolidation: the
// trigger scheduler starting a run). The ambient tenant is normally set once per request by the tenant-resolution
// middleware from a validated token claim; a background caller has no request, so it runs its work inside this scope
// with a tenant it DERIVED server-side (never one a client supplied). The scope is bounded: the previous ambient value
// is restored when the work ends, so nothing leaks into the surrounding flow.

using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Application.Interfaces;

/// <summary>Runs a unit of work with a given tenant as the ambient tenant.</summary>
public interface ITenantScopeRunner
{
    /// <summary>Runs <paramref name="work"/> with <paramref name="tenantId"/> as the ambient tenant, then restores the previous one.</summary>
    /// <typeparam name="T">The work's result type.</typeparam>
    /// <param name="tenantId">The tenant to act for, derived server-side.</param>
    /// <param name="work">The work to run.</param>
    /// <returns>The work's result.</returns>
    Task<T> RunAsync<T>(TenantId tenantId, Func<Task<T>> work);
}
