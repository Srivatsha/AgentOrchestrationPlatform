// File: RunOutputRecord.cs
// EF Core-mapped persistence shape for execution.RunOutputs - a 1:1 child of execution.RunHistory
// (shared primary key: RunId), populated once a run reaches a terminal status. See
// RunInputRecord.cs's file header for the same vertical-partition rationale and the
// resolve-through-the-parent access pattern.

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>execution.RunOutputs</c>.</summary>
public sealed class RunOutputRecord
{
    /// <summary>Primary key, shared with the owning <see cref="WorkflowRunRecord.RunId"/>.</summary>
    public Guid RunId { get; set; }

    /// <summary>The run's output payload, populated once the run completes successfully.</summary>
    public string? OutputPayloadJson { get; set; }

    /// <summary>The failure category, populated once the run fails - matches
    /// <c>INodeExecutor</c>'s error-category taxonomy (component-technical-specification.md §7),
    /// owned by the future Agent Runner/Executor, not this component.</summary>
    public string? ErrorCategory { get; set; }

    /// <summary>Free-text failure detail, populated once the run fails.</summary>
    public string? ErrorDetail { get; set; }
}
