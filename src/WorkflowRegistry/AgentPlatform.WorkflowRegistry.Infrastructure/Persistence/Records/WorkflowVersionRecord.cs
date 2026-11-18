// File: WorkflowVersionRecord.cs
// EF Core-mapped persistence shape for registry.WorkflowVersions. Carries no TenantId of its own
// (the real table doesn't have one - see data-model-specification.md §4.2); tenant isolation for
// this table is enforced by always resolving its WorkflowId through a tenant-filtered
// WorkflowDefinitionRecord query first, never by looking this table up standalone. See
// WorkflowRegistryDbContext.cs's file header for the full reasoning.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>registry.WorkflowVersions</c>.</summary>
public sealed class WorkflowVersionRecord
{
    /// <summary>Primary key.</summary>
    public Guid WorkflowVersionId { get; set; }

    /// <summary>The owning workflow.</summary>
    public Guid WorkflowId { get; set; }

    /// <summary>1-based sequence number within the owning workflow.</summary>
    public int VersionNumber { get; set; }

    /// <summary>The serialized graph document JSON.</summary>
    public string GraphDocument { get; set; } = string.Empty;

    /// <summary>The SHA-256 content hash of <see cref="GraphDocument"/>.</summary>
    public byte[] ContentHash { get; set; } = Array.Empty<byte>();

    /// <summary>The version's status code (<c>ref.WorkflowVersionStatusCodes</c>: <c>"Draft"</c>,
    /// <c>"Promoted"</c>, <c>"Archived"</c>).</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>The authoring user's id.</summary>
    public Guid AuthorId { get; set; }

    /// <summary>Creation timestamp, UTC.</summary>
    public DateTime CreatedAt { get; set; }
}
