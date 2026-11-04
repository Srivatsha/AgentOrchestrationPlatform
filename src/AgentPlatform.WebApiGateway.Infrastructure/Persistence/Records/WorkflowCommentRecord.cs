// File: WorkflowCommentRecord.cs
// EF Core shape for studio.WorkflowComments (0026). Carries TenantId so ApplyTenantFilters applies.

using AgentPlatform.MultiTenancy.Domain.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>studio.WorkflowComments</c>.</summary>
public sealed class WorkflowCommentRecord : IHasTenant
{
    /// <summary>Primary key.</summary>
    public Guid CommentId { get; set; }
    /// <summary>FK to registry.WorkflowDefinitions.</summary>
    public Guid WorkflowId { get; set; }
    /// <summary>Owning tenant (global query filter key).</summary>
    public TenantId TenantId { get; set; }
    /// <summary>Thread root this replies to, or null.</summary>
    public Guid? ParentCommentId { get; set; }
    /// <summary>Graph node id, or null for workflow-level.</summary>
    public string? NodeId { get; set; }
    /// <summary>Comment text.</summary>
    public string Body { get; set; } = "";
    /// <summary>Author.</summary>
    public Guid AuthorId { get; set; }
    /// <summary>Creation time (UTC).</summary>
    public DateTime CreatedAt { get; set; }
    /// <summary>Last edit time (UTC).</summary>
    public DateTime? EditedAt { get; set; }
    /// <summary>Resolution time (UTC), roots only.</summary>
    public DateTime? ResolvedAt { get; set; }
    /// <summary>Resolver.</summary>
    public Guid? ResolvedBy { get; set; }
}
