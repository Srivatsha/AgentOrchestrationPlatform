// File: WorkflowLayoutRecord.cs
// EF Core shape for studio.WorkflowLayouts (0021). Carries TenantId directly so it is subject to
// ApplyTenantFilters' global query filter, like ChatSessionRecord.

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>studio.WorkflowLayouts</c>.</summary>
public sealed class WorkflowLayoutRecord : IHasTenant
{
    /// <summary>Primary key and FK to registry.WorkflowDefinitions: one layout per workflow.</summary>
    public Guid WorkflowId { get; set; }

    /// <summary>The owning tenant (global query filter key).</summary>
    public TenantId TenantId { get; set; }

    /// <summary>JSON object <c>{nodeId:{x,y}}</c>, always read and written whole.</summary>
    public string LayoutJson { get; set; } = "{}";

    /// <summary>"horizontal" or "vertical".</summary>
    public string Direction { get; set; } = "horizontal";

    /// <summary>When last saved (UTC).</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>The user who last saved it.</summary>
    public Guid UpdatedBy { get; set; }
}
