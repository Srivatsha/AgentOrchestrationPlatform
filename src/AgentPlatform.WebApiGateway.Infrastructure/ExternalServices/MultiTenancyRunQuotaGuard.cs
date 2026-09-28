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
    /// <summary>The real Multi-Tenancy library's quota-evaluation port.</summary>
    private readonly ITenantQuotaService _tenantQuotaService;
    /// <summary>Structured logger for quota-denial events (OWASP A09).</summary>
    private readonly ILogger<MultiTenancyRunQuotaGuard> _logger;

    /// <summary>Creates the guard over the given run repository and the real Multi-Tenancy quota service.</summary>
    /// <param name="repository">Used to count this tenant's currently active runs.</param>
    /// <param name="tenantQuotaService">The real Multi-Tenancy library's quota-evaluation port.</param>
    /// <param name="logger">Structured logger for quota-denial events (OWASP A09).</param>
    public MultiTenancyRunQuotaGuard(IWorkflowRunRepository repository, ITenantQuotaService tenantQuotaService, ILogger<MultiTenancyRunQuotaGuard> logger)
    {
        _repository = repository;
        _tenantQuotaService = tenantQuotaService;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Count this tenant's currently active runs via IWorkflowRunRepository.CountActiveRunsAsync.
    /// 2. Evaluate that count against the tenant's configured MaxActiveRuns via the real
    ///    ITenantQuotaService.HasActiveRunCapacityAsync.
    /// 3. Throw RunQuotaExceededException if no capacity remains - mapped to HTTP 429 at the Api
    ///    layer, per component-technical-specification.md §3's StartRunAsync Step 2.
    /// </remarks>
    public async Task EnsureCapacityAsync(Domain.ValueObjects.TenantId tenantId, CancellationToken cancellationToken = default)
    {
        var activeRunCount = await _repository.CountActiveRunsAsync(tenantId, cancellationToken).ConfigureAwait(false);

        var hasCapacity = await _tenantQuotaService
            .HasActiveRunCapacityAsync(new TenantId(tenantId.Value), activeRunCount, cancellationToken)
            .ConfigureAwait(false);

        if (!hasCapacity)
        {
            _logger.LogWarning(
                "Tenant {TenantId} denied a new run: active-run quota exhausted ({ActiveRunCount} active).",
                tenantId, activeRunCount);
            throw new RunQuotaExceededException(tenantId.ToString());
        }
    }
}
