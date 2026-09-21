// File: TenantPromotionPolicyRecord.cs
// EF Core-mapped persistence shape for registry.TenantPromotionPolicy - see
// 0012_Registry_WorkflowRegistryExtensions.sql's header for the full rationale behind this
// component-added table. Implements IHasTenant (like WorkflowDefinitionRecord) since it genuinely
// carries a TenantId column - a tenant's own policy setting is tenant-scoped data like any other.

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>registry.TenantPromotionPolicy</c>.</summary>
public sealed class TenantPromotionPolicyRecord : IHasTenant
{
    /// <summary>Primary key, and the tenant this policy row belongs to.</summary>
    public TenantId TenantId { get; set; }

    /// <summary>Whether this tenant requires the promotion/rollback approver to differ from the
    /// version's author.</summary>
    public bool RequireMakerChecker { get; set; }

    /// <summary>When this policy row was last updated, UTC.</summary>
    public DateTime UpdatedAt { get; set; }
}
