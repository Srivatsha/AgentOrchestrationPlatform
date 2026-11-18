// File: IRunQuotaGuard.cs
// Backs StartRunAsync's Step 2 ("Check the tenant's active-run quota via IMultiTenancyQuota;
// reject with 429 if exceeded"). Its Infrastructure implementation composes this component's own
// IWorkflowRunRepository.CountActiveRunsAsync (this component owns execution.RunHistory, so it
// counts its own rows) with the real, already-Approved
// AgentPlatform.MultiTenancy.Application.ITenantQuotaService.HasActiveRunCapacityAsync (per that
// library's own Do-not list: "this library does not itself count rows in execution.RunHistory" -
// the caller supplies the count, exactly what this guard does).

using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Enforces a tenant's active-run quota before a new run is accepted.</summary>
public interface IRunQuotaGuard
{
    /// <summary>
    /// Confirms the given tenant has room for one more active run.
    /// </summary>
    /// <param name="tenantId">The tenant requesting a new run.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying reads.</param>
    /// <exception cref="Domain.Exceptions.RunQuotaExceededException">Thrown when the tenant's
    /// active-run quota is already exhausted.</exception>
    Task EnsureCapacityAsync(TenantId tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// If the tenant looks full, re-checks its active runs against the engine so finished ones stop
    /// counting. Separate from <see cref="EnsureCapacityAsync"/> because it does slow reads and writes
    /// of its own, which must happen before the run-start lock is taken, not inside it.
    /// </summary>
    /// <param name="tenantId">The tenant requesting a new run.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying reads.</param>
    Task ReconcileIfAtCapacityAsync(TenantId tenantId, CancellationToken cancellationToken = default);
}
