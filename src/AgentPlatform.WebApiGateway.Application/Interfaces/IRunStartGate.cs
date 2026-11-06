// File: IRunStartGate.cs
// Makes "count active runs, then insert one" a single step per tenant. Quota is a count compared to
// a limit, so without holding something across both, every concurrent start sees the same free slot
// and all of them insert: eight concurrent starts at a quota of one really did start eight runs.
// A port rather than a transaction in WorkflowRunService because Application holds no SQL.

using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Serializes the quota check and insert of concurrent run starts within one tenant.</summary>
public interface IRunStartGate
{
    /// <summary>Runs <paramref name="critical"/> while no other start for this tenant is inside the gate.</summary>
    /// <param name="tenantId">The tenant starting a run. Other tenants are never blocked.</param>
    /// <param name="critical">The quota check and insert. Keep dispatch out of it: other starts wait on this.</param>
    /// <param name="cancellationToken">Propagates cancellation.</param>
    /// <exception cref="Domain.Exceptions.RunQuotaExceededException">Thrown by <paramref name="critical"/>
    /// when the tenant is at quota, or by the gate when it cannot be entered in time, since both
    /// mean "try again shortly". Anything <paramref name="critical"/> wrote before throwing is rolled back.</exception>
    Task RunExclusiveAsync(TenantId tenantId, Func<Task> critical, CancellationToken cancellationToken = default);
}
