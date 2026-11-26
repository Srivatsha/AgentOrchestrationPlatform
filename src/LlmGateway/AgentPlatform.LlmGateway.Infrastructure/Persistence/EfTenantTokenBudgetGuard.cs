// File: EfTenantTokenBudgetGuard.cs
// The real ITenantTokenBudgetGuard - the one class in this component that touches both
// AgentPlatform.MultiTenancy's ITenantQuotaService (for tenancy.TenantQuotas.MaxTokensPerDay) and
// this component's own CostLedgerDbContext (for observability.CostLedger).
//
// TENANT ISOLATION DESIGN NOTE (read this before "fixing" the missing IHasTenant/ApplyTenantFilters):
// AgentPlatform.MultiTenancy.Infrastructure.Middleware.TenantContextAccessor.SetCurrent - the only
// method that ever populates the ambient AsyncLocal tenant the global query filter depends on - is
// `internal` to that assembly, reachable only via TenantResolutionMiddleware inside an ASP.NET
// Core HTTP pipeline (confirmed by reading TenantContextAccessor.cs/TenantResolutionMiddleware.cs
// directly). This component has no Api/Worker host of its own (per this chunk's own scope - it is
// consumed in-process by whichever host runs the Agent Harness, quite possibly a Durable Task
// Framework orchestration/activity with no HttpContext at all) and therefore has no legitimate way
// to populate that ambient value. Wiring IHasTenant + ApplyTenantFilters here without a working way
// to set the ambient tenant would either silently filter nothing (if never resolved) or throw
// TenantContextNotSetException on every call - neither is acceptable.
//
// This mirrors a real, already-shipped precedent in this exact codebase:
// AgentPlatform.MultiTenancy.Infrastructure.Persistence.TenantQuotaDbContext (built by the SAME
// chunk that defined ApplyTenantFilters) also does NOT use IHasTenant/the global filter for its own
// TenantQuotaRecord - its own file header states "No IHasTenant/query filter applies here
// deliberately." This class follows the same reasoning for the same underlying constraint: every
// caller already supplies an explicit, non-ambient TenantId (LlmRequest.TenantId, threaded through
// from LlmGatewayService), so every query and write below filters on that explicit value directly.
// CostLedgerIsolationTests (real-DB) proves this holds: seeding two tenants' rows and querying as
// tenant A returns zero tenant-B rows, the same property the library's own isolation tests prove
// for the ambient-filter mechanism, just enforced by an explicit predicate instead.
//
// SECURITY REVIEW FIX (blocking finding B4): the per-run token sum originally filtered by RunId
// alone ("RunId is unique to one tenant by construction"), which is true for a RunId this class
// itself ever wrote under - but LlmRequest.TenantId/RunId are a caller-supplied pair with no
// validation elsewhere in this component that they actually belong together. A caller passing a
// mismatched pair (TenantId=A with a RunId that is really tenant B's) would previously have summed
// and evaluated tenant B's own accumulated run spend against tenant A's request, and written a
// cross-tenant-mislabeled row into B's run history. Every query and write below now filters
// EVERY read by BOTH TenantId and RunId together (never RunId alone), so a mismatched pair can only
// ever see rows previously written under that exact (wrong) combination - never another tenant's
// real accumulated spend. Validating that a (TenantId, RunId) pair is authentic against
// execution.RunHistory is deliberately left to the trusted caller (the Agent Harness/Runtime, which
// is the layer that actually knows a run's real owning tenant) - the same trust boundary
// AgentPlatform.Observability's ITraceEnricher.EnrichCurrentTrace(RunId, TenantId, ...) already
// documents ("never re-derived"), not a gap unique to this component.

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Enums;

using MultiTenancyInterfaces = AgentPlatform.MultiTenancy.Application.Interfaces;
using MultiTenancyValueObjects = AgentPlatform.MultiTenancy.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.LlmGateway.Infrastructure.Persistence;

/// <summary>
/// Writes one <c>observability.CostLedger</c> row per completed LLM call and evaluates the
/// tenant's daily budget (via the real, shared <c>ITenantQuotaService</c>) and, if supplied, the
/// run's own caller-supplied budget (via this component's own accumulated CostLedger rows).
/// </summary>
public sealed class EfTenantTokenBudgetGuard : ITenantTokenBudgetGuard
{
    private readonly CostLedgerDbContext _dbContext;
    private readonly MultiTenancyInterfaces.ITenantQuotaService _tenantQuotaService;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the guard over the real CostLedger context and the real, shared tenant quota service.</summary>
    /// <param name="dbContext">This component's own narrow context over <c>observability.CostLedger</c>.</param>
    /// <param name="tenantQuotaService">
    /// The <c>ITenantQuotaService</c> registered by <c>AddMultiTenancy()</c> - this Gateway's own
    /// <c>AddLlmGateway</c> requires that call to have already run on the same service collection.
    /// </param>
    /// <param name="timeProvider">Injected clock, so "today" in the daily-budget check is testable without depending on wall-clock time.</param>
    public EfTenantTokenBudgetGuard(
        CostLedgerDbContext dbContext,
        MultiTenancyInterfaces.ITenantQuotaService tenantQuotaService,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext;
        _tenantQuotaService = tenantQuotaService;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Delegate straight to EvaluateAsync - this is the read-only half of RecordAndEvaluateAsync,
    ///    called BEFORE a provider call is even attempted so an already-exhausted tenant/run is
    ///    refused before incurring cost, per component-technical-specification.md §9's own Design
    ///    &amp; Build checklist ("enforced here, not left to after-the-fact billing review").
    /// </remarks>
    public Task<BudgetStatus> CheckBudgetAsync(Guid tenantId, Guid? runId, long? runTokenBudgetTokens, CancellationToken ct) =>
        EvaluateAsync(tenantId, runId, runTokenBudgetTokens, ct);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Insert the new observability.CostLedger row for this call - recording happens before
    ///    evaluation, so the row this very call produced is itself included in "tokens consumed
    ///    today" / "tokens consumed this run," matching real billing semantics (this call counts
    ///    against the budget it may have just exceeded).
    /// 2. Delegate the actual evaluation to the same EvaluateAsync helper CheckBudgetAsync uses, so
    ///    the pre-call and post-call checks can never drift apart into two different definitions of
    ///    "exceeded."
    /// </remarks>
    public async Task<BudgetStatus> RecordAndEvaluateAsync(
        Guid tenantId,
        Guid? runId,
        string provider,
        string model,
        int promptTokens,
        int completionTokens,
        decimal costUsd,
        long? runTokenBudgetTokens,
        Guid? nodeKey,
        CancellationToken ct,
        Guid? projectId = null,
        Guid? userId = null,
        Guid? providerKeyRef = null,
        int cacheReadTokens = 0,
        int cacheWriteTokens = 0)
    {
        var recordedAt = _timeProvider.GetUtcNow().UtcDateTime;

        _dbContext.CostLedgers.Add(new CostLedgerRecord
        {
            CostLedgerId = Guid.NewGuid(),
            RunId = runId,
            TenantId = tenantId,
            Provider = provider,
            Model = model,
            PromptTokens = promptTokens,
            CompletionTokens = completionTokens,
            CostUsd = costUsd,
            NodeKey = nodeKey is { } key && key != Guid.Empty ? key : null,
            ProjectId = projectId is { } project && project != Guid.Empty ? project : null,
            UserId = userId is { } user && user != Guid.Empty ? user : null,
            ProviderKeyRef = providerKeyRef,
            CacheReadTokens = Math.Max(0, cacheReadTokens),
            CacheWriteTokens = Math.Max(0, cacheWriteTokens),
            RecordedAt = recordedAt
        });
        await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);

        return await EvaluateAsync(tenantId, runId, runTokenBudgetTokens, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The shared evaluation logic behind both <see cref="CheckBudgetAsync"/> (no write) and
    /// <see cref="RecordAndEvaluateAsync"/> (write, then evaluate the now-updated sums).
    /// </summary>
    /// <param name="tenantId">The tenant to evaluate.</param>
    /// <param name="runId">The run to evaluate, if a run-level ceiling applies. Null when the call
    /// has no real run - the run-level check is then always skipped, regardless of
    /// <paramref name="runTokenBudgetTokens"/>.</param>
    /// <param name="runTokenBudgetTokens">The caller-supplied per-run ceiling, or <see langword="null"/>.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>The resolved <see cref="BudgetStatus"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Sum this tenant's PromptTokens+CompletionTokens for rows RecordedAt on the current UTC
    ///    date, filtered explicitly by TenantId (see this file's header for why no global filter
    ///    is used), and ask the real ITenantQuotaService whether that sum is still within
    ///    tenancy.TenantQuotas.MaxTokensPerDay.
    /// 2. If a per-run budget was supplied AND a real run id is present, separately sum this run's
    ///    own tokens, filtered by BOTH TenantId AND RunId together (see this file's header,
    ///    security review finding B4 - never RunId alone) and compare directly against it - no
    ///    shared service exists for a per-run ceiling since no such column exists in the schema
    ///    (see LlmRequest.RunTokenBudgetTokens's own doc comment). Skipped entirely when runId is
    ///    null (no run to scope a run-level ceiling to).
    /// 3. Return TenantDailyBudgetExceeded if the tenant check failed, else RunBudgetExceeded if
    ///    the run check failed, else Ok - tenant is checked first since a request that already
    ///    ignores tenant-level limits is the more severe condition to surface.
    /// </remarks>
    private async Task<BudgetStatus> EvaluateAsync(Guid tenantId, Guid? runId, long? runTokenBudgetTokens, CancellationToken ct)
    {
        var todayStart = _timeProvider.GetUtcNow().UtcDateTime.Date;
        var tokensConsumedToday = await _dbContext.CostLedgers
            .Where(r => r.TenantId == tenantId && r.RecordedAt >= todayStart)
            .SumAsync(r => (long)r.PromptTokens + r.CompletionTokens, ct)
            .ConfigureAwait(false);

        var strongTenantId = new MultiTenancyValueObjects.TenantId(tenantId);
        var hasDailyBudget = await _tenantQuotaService.HasDailyTokenBudgetAsync(strongTenantId, tokensConsumedToday, ct).ConfigureAwait(false);
        if (!hasDailyBudget)
        {
            return BudgetStatus.TenantDailyBudgetExceeded;
        }

        if (runTokenBudgetTokens is { } runBudget && runId is { } realRunId)
        {
            var tokensConsumedThisRun = await _dbContext.CostLedgers
                .Where(r => r.TenantId == tenantId && r.RunId == realRunId)
                .SumAsync(r => (long)r.PromptTokens + r.CompletionTokens, ct)
                .ConfigureAwait(false);

            if (tokensConsumedThisRun >= runBudget)
            {
                return BudgetStatus.RunBudgetExceeded;
            }
        }

        return BudgetStatus.Ok;
    }
}
