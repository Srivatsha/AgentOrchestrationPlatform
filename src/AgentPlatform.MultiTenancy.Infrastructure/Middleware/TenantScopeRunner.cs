// File: TenantScopeRunner.cs
// The ITenantScopeRunner implementation over the accessor's ambient slot. See ITenantScopeRunner for the purpose.
// It must be async all the way down: AsyncLocal changes made inside an async method do not flow back to the caller, and
// the explicit restore in the finally block makes the bound hold even for a synchronous completion.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Infrastructure.Middleware;

/// <summary>Runs work under a temporary ambient tenant.</summary>
public sealed class TenantScopeRunner : ITenantScopeRunner
{
    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Remember the current ambient tenant and set the given one.
    /// 2. Await the work.
    /// 3. Always restore the remembered tenant.
    /// </remarks>
    public async Task<T> RunAsync<T>(TenantId tenantId, Func<Task<T>> work)
    {
        var previous = TenantContextAccessor.Enter(tenantId);
        try
        {
            return await work().ConfigureAwait(false);
        }
        finally
        {
            TenantContextAccessor.Restore(previous);
        }
    }
}
