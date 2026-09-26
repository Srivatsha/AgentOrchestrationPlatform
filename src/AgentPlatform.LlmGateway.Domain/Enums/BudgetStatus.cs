// File: BudgetStatus.cs
// The outcome of the token-budget check LlmGatewayService performs after every provider call, per
// component-technical-specification.md §9 Step 5 ("if the run's per-workflow token budget is now
// exceeded, mark the result accordingly so the caller can halt gracefully") and this chunk's own
// Definition of Done ("A run's token budget being exceeded produces a result the caller can halt
// gracefully on, not a raw exception"). Living in Domain/Enums (not Application) because it is a
// small, dependency-free vocabulary type any layer can reference without pulling in Application's
// interfaces.

namespace AgentPlatform.LlmGateway.Domain.Enums;

/// <summary>
/// Whether an <see cref="Application.Dtos.LlmResponse"/> reflects a token budget that is still
/// within limits, or one that has just been exceeded by the call this response describes.
/// </summary>
public enum BudgetStatus
{
    /// <summary>Both the tenant's daily budget and (if configured) the run's own budget still have headroom.</summary>
    Ok,

    /// <summary>
    /// The tenant's <c>tenancy.TenantQuotas.MaxTokensPerDay</c> ceiling has been reached or
    /// exceeded as of this call. The call itself still completed and its content is returned -
    /// this status is the caller's signal to halt further calls for this tenant, not a mid-call
    /// abort.
    /// </summary>
    TenantDailyBudgetExceeded,

    /// <summary>
    /// The caller-supplied per-run token ceiling (<see cref="Application.Dtos.LlmRequest.RunTokenBudgetTokens"/>)
    /// has been reached or exceeded as of this call, evaluated against this run's own accumulated
    /// <c>observability.CostLedger</c> rows. See that property's own doc comment for why this is a
    /// caller-supplied ceiling rather than a persisted column - no such column exists in
    /// data-model-specification.md for a per-run/per-workflow token budget.
    /// </summary>
    RunBudgetExceeded
}
