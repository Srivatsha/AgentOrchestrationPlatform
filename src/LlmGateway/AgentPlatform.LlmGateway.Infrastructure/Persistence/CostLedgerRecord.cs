// File: CostLedgerRecord.cs
// The EF Core persistence-shape mirror of observability.CostLedger, exactly as defined in
// data-model-specification.md §4.8. This is this component's own table to both read and write
// (no other chunk writes to observability.CostLedger) - see this project's own header notes on
// why it is queried via explicit TenantId predicates rather than AgentPlatform.MultiTenancy's
// global IHasTenant/ApplyTenantFilters mechanism (EfTenantTokenBudgetGuard.cs's header has the
// full reasoning).

namespace AgentPlatform.LlmGateway.Infrastructure.Persistence;

/// <summary>
/// Read/write-mapped shape of one row in <c>observability.CostLedger</c>.
/// </summary>
public sealed class CostLedgerRecord
{
    /// <summary>Surrogate primary key.</summary>
    public Guid CostLedgerId { get; set; }

    /// <summary>The run this call was made for, or null for a call with no real run (e.g.
    /// Workflow Studio's authoring-time chat). Nullable FK to execution.RunHistory(RunId) since
    /// 0019_Observability_CostLedgerRunIdNullable.sql - see that script's own header for the real
    /// bug (an FK violation) this fixes.</summary>
    public Guid? RunId { get; set; }

    /// <summary>The tenant this call is billed against. FK to tenancy.Tenants(TenantId).</summary>
    public Guid TenantId { get; set; }

    /// <summary>The provider that served the call (e.g. "anthropic", "openai").</summary>
    public string Provider { get; set; } = string.Empty;

    /// <summary>The specific model identifier used.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Tokens consumed by the prompt.</summary>
    public int PromptTokens { get; set; }

    /// <summary>Tokens consumed by the completion.</summary>
    public int CompletionTokens { get; set; }

    /// <summary>The call's estimated cost in US dollars.</summary>
    public decimal CostUsd { get; set; }

    /// <summary>The workflow node that made the call: <c>NodeKey.FromNodeId</c> of its graph node id. Null for a call with no node, and for every row written before 0035_Observability_CostLedgerNodeKey.sql (never backfilled).</summary>
    public Guid? NodeKey { get; set; }

    /// <summary>The project the call is attributed to (denormalized projection; migration 0037), or null.</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>The user the call is attributed to (run starter or Studio author), or null for a trigger run.</summary>
    public Guid? UserId { get; set; }

    /// <summary>The opaque id of the provider key used (never the key); no foreign key so history survives key deletion.</summary>
    public Guid? ProviderKeyRef { get; set; }

    /// <summary>Prompt tokens served from the provider's prompt cache (a subset of <see cref="PromptTokens"/>); 0 when none (migration 0064).</summary>
    public int CacheReadTokens { get; set; }

    /// <summary>Prompt tokens written to the provider's prompt cache (a subset of <see cref="PromptTokens"/>); 0 when none (migration 0064).</summary>
    public int CacheWriteTokens { get; set; }

    /// <summary>When this row was recorded.</summary>
    public DateTime RecordedAt { get; set; }
}
