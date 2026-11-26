// File: ITenantTokenBudgetGuard.cs
// The port backing §9 Step 5 ("Record token counts and cost against the run's budget; if the
// run's per-workflow token budget is now exceeded, mark the result accordingly") and this chunk's
// Deliverable ("Per-run and per-tenant token budget enforcement against tenancy.TenantQuotas,
// writing to observability.CostLedger after every call"). The concrete implementation
// (Infrastructure/Persistence/EfTenantTokenBudgetGuard) is the one place this component touches
// both AgentPlatform.MultiTenancy's ITenantQuotaService (for the tenant's configured
// MaxTokensPerDay) and this component's own CostLedgerDbContext (to record the call and to sum a
// tenant's/run's accumulated tokens) - kept behind this single Application-level port so
// LlmGatewayService's own orchestration code never references either dependency directly.

using AgentPlatform.LlmGateway.Domain.Enums;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>
/// Records one LLM call's cost/token accounting to <c>observability.CostLedger</c> and evaluates
/// whether that call pushed the tenant's daily budget, or the run's own caller-supplied budget,
/// past its ceiling.
/// </summary>
public interface ITenantTokenBudgetGuard
{
    /// <summary>
    /// Read-only pre-call check: evaluates whether the tenant and (if supplied) the run are
    /// ALREADY over budget from prior calls, without writing a new <c>observability.CostLedger</c>
    /// row. Added per a security review finding on this chunk: component-technical-specification.md
    /// §9's own Design &amp; Build checklist requires budgets be "enforced here, not left to
    /// after-the-fact billing review" - a Gateway that only records/evaluates AFTER every call (see
    /// <see cref="RecordAndEvaluateAsync"/>) still makes one more billable provider call after a
    /// tenant's quota is already exhausted. <see cref="Services.LlmGatewayService"/> calls this
    /// before resolving a route or spending a rate-limit token, so an already-exhausted tenant's
    /// calls are refused before any cost is incurred, not merely reported after the fact.
    /// </summary>
    /// <param name="tenantId">The tenant to check.</param>
    /// <param name="runId">The run to check, if a run-level ceiling applies. Null when the call has
    /// no real run (e.g. Workflow Studio's authoring-time chat) - the run-level check is then
    /// skipped entirely, regardless of <paramref name="runTokenBudgetTokens"/>, since there is no
    /// run to scope it to.</param>
    /// <param name="runTokenBudgetTokens">The caller-supplied per-run ceiling, or <see langword="null"/> if none is configured for this run.</param>
    /// <param name="ct">Propagates cancellation of the underlying database read.</param>
    /// <returns>
    /// <see cref="BudgetStatus.TenantDailyBudgetExceeded"/> or <see cref="BudgetStatus.RunBudgetExceeded"/>
    /// if prior calls already reached or passed the respective ceiling; otherwise <see cref="BudgetStatus.Ok"/>.
    /// </returns>
    Task<BudgetStatus> CheckBudgetAsync(Guid tenantId, Guid? runId, long? runTokenBudgetTokens, CancellationToken ct);

    /// <summary>
    /// Writes one <c>observability.CostLedger</c> row for a completed call, then evaluates the
    /// tenant's and (if supplied) the run's cumulative token usage against their ceilings.
    /// </summary>
    /// <param name="tenantId">The tenant to record and evaluate against.</param>
    /// <param name="runId">The run this call belongs to, or null when there is no real run (e.g.
    /// Workflow Studio's authoring-time chat) - the written CostLedger row's own RunId is then
    /// null too (nullable since 0019_Observability_CostLedgerRunIdNullable.sql), and the
    /// run-level budget check is skipped.</param>
    /// <param name="provider">The provider that served the call.</param>
    /// <param name="model">The model identifier used.</param>
    /// <param name="promptTokens">Tokens consumed by the prompt.</param>
    /// <param name="completionTokens">Tokens consumed by the completion.</param>
    /// <param name="costUsd">The call's estimated cost in US dollars.</param>
    /// <param name="runTokenBudgetTokens">
    /// The caller-supplied per-run ceiling, or <see langword="null"/> if none was configured for
    /// this run (only the tenant's daily budget is then evaluated).
    /// </param>
    /// <param name="nodeKey">
    /// The workflow node that made the call (<see cref="Domain.NodeKey"/> of its graph node id), written
    /// to the ledger row so a run step's details can show its own model, tokens and cost; null when the
    /// call has no node (<see cref="Guid.Empty"/> is treated as none).
    /// </param>
    /// <param name="ct">Propagates cancellation of the underlying database calls.</param>
    /// <param name="cacheReadTokens">Prompt tokens served from the provider cache (already included in <paramref name="promptTokens"/>); counts only.</param>
    /// <param name="cacheWriteTokens">Prompt tokens written to the provider cache (already included in <paramref name="promptTokens"/>); counts only.</param>
    /// <returns>
    /// <see cref="BudgetStatus.TenantDailyBudgetExceeded"/> or <see cref="BudgetStatus.RunBudgetExceeded"/>
    /// if this call's recording pushed the respective ceiling to or past its limit (tenant checked
    /// first); otherwise <see cref="BudgetStatus.Ok"/>.
    /// </returns>
    /// <remarks>
    /// <c>projectId</c>, <c>userId</c> and <c>providerKeyRef</c> are written to the cost ledger row for usage attribution
    /// (the opaque key id, never the key). They are optional so a caller with no project or user (a trigger run, an
    /// unattributed call) records nulls.
    /// </remarks>
    Task<BudgetStatus> RecordAndEvaluateAsync(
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
        int cacheWriteTokens = 0);
}
