// File: MultiTenancyRunQuotaGuard.cs
// The concrete IRunQuotaGuard, composing this component's own IWorkflowRunRepository.
// CountActiveRunsAsync (this component owns execution.RunHistory, so it counts its own rows) with
// the real, already-Approved AgentPlatform.MultiTenancy.Application.Interfaces.
// ITenantQuotaService.HasActiveRunCapacityAsync - per that library's own Do-not list ("this
// library does not itself count rows in execution.RunHistory... callers supply their own
// current-usage figure"), this is exactly the caller that library's design expects.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>The real <see cref="IRunQuotaGuard"/> implementation.</summary>
public sealed class MultiTenancyRunQuotaGuard : IRunQuotaGuard
{
    /// <summary>Used to count this tenant's currently active runs.</summary>
    private readonly IWorkflowRunRepository _repository;
    /// <summary>Most runs one check reconciles, which bounds how long a start can hold its tenant's lock.</summary>
    private const int MaxRunsReconciledPerCheck = 200;

    /// <summary>The real Multi-Tenancy library's quota-evaluation port.</summary>
    private readonly ITenantQuotaService _tenantQuotaService;
    /// <summary>Reads a run through engine reconciliation, which persists any status change.</summary>
    private readonly IWorkflowRunReader _runReader;
    /// <summary>Limits how often a tenant at quota pays for reconciling.</summary>
    private readonly RunReconcileThrottle _reconcileThrottle;
    /// <summary>Structured logger for quota-denial events (OWASP A09).</summary>
    private readonly ILogger<MultiTenancyRunQuotaGuard> _logger;

    /// <summary>Creates the guard over the given run repository and the real Multi-Tenancy quota service.</summary>
    /// <param name="repository">Used to count this tenant's currently active runs.</param>
    /// <param name="tenantQuotaService">The real Multi-Tenancy library's quota-evaluation port.</param>
    /// <param name="runReader">Reconciles a run against the engine, persisting any status change.</param>
    /// <param name="reconcileThrottle">Limits how often a tenant at quota pays for reconciling.</param>
    /// <param name="logger">Structured logger for quota-denial events (OWASP A09).</param>
    public MultiTenancyRunQuotaGuard(IWorkflowRunRepository repository, ITenantQuotaService tenantQuotaService, IWorkflowRunReader runReader, RunReconcileThrottle reconcileThrottle, ILogger<MultiTenancyRunQuotaGuard> logger)
    {
        _repository = repository;
        _tenantQuotaService = tenantQuotaService;
        _runReader = runReader;
        _reconcileThrottle = reconcileThrottle;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Evaluates the persisted count only, and throws RunQuotaExceededException if no capacity remains
    /// (mapped to HTTP 429 at the Api layer, per component-technical-specification.md section 3's
    /// StartRunAsync Step 2). Runs inside the run-start lock, so it stays one count and one policy read.
    /// </remarks>
    public async Task EnsureCapacityAsync(Domain.ValueObjects.TenantId tenantId, CancellationToken cancellationToken = default)
    {
        if (await HasCapacityAsync(tenantId, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        _logger.LogWarning("Tenant {TenantId} denied a new run: active-run quota exhausted.", tenantId);
        throw new RunQuotaExceededException(tenantId.ToString());
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Do nothing if the tenant has capacity, which keeps a normal start cheap.
    /// 2. Do nothing if this tenant reconciled moments ago, so a client retrying at quota doesn't
    ///    repeat the work on every attempt.
    /// 3. Reconcile: a persisted status only moves on read, so a finished run nobody read (a
    ///    scheduled or webhook firing) would otherwise hold its slot forever.
    /// </remarks>
    public async Task ReconcileIfAtCapacityAsync(Domain.ValueObjects.TenantId tenantId, CancellationToken cancellationToken = default)
    {
        if (await HasCapacityAsync(tenantId, cancellationToken).ConfigureAwait(false) || !_reconcileThrottle.TryAcquire(tenantId.Value))
        {
            return;
        }

        await ReconcileActiveRunsAsync(tenantId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Evaluates the tenant's current persisted active-run count against its quota.</summary>
    /// <param name="tenantId">The tenant requesting a new run.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying reads.</param>
    /// <returns><c>true</c> if the tenant has room for one more active run.</returns>
    private async Task<bool> HasCapacityAsync(Domain.ValueObjects.TenantId tenantId, CancellationToken cancellationToken)
    {
        var activeRunCount = await _repository.CountActiveRunsAsync(tenantId, cancellationToken).ConfigureAwait(false);

        return await _tenantQuotaService
            .HasActiveRunCapacityAsync(new TenantId(tenantId.Value), activeRunCount, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Reads each active run through the reconciling reader so finished ones stop counting. One
    /// unreadable run must not turn a quota decision into a 500, so a failure is logged and skipped;
    /// that run simply stays counted as active, which is the safe direction for a quota.
    /// </summary>
    /// <param name="tenantId">The tenant whose active runs to reconcile.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying reads.</param>
    private async Task ReconcileActiveRunsAsync(Domain.ValueObjects.TenantId tenantId, CancellationToken cancellationToken)
    {
        var activeRunIds = await _repository.ListActiveRunIdsAsync(tenantId, MaxRunsReconciledPerCheck, cancellationToken).ConfigureAwait(false);

        foreach (var runId in activeRunIds)
        {
            try
            {
                await _runReader.GetAsync(runId, tenantId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not reconcile run {RunId} during a quota check; it stays counted as active.", runId);
            }
        }
    }
}
