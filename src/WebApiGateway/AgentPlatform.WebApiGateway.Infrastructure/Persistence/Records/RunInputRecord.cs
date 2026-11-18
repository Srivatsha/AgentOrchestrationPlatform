// File: RunInputRecord.cs
// EF Core-mapped persistence shape for execution.RunInputs - a 1:1 child of execution.RunHistory
// (shared primary key: RunId), split off per data-model-specification.md §4.3's own comment
// ("input payloads can be large and are written once, read rarely - keeping them off the
// frequently-scanned status row is a deliberate vertical partition"). Carries no TenantId of its
// own - reached only via WorkflowRunRecord.Input, never a direct query, per
// WorkflowRunRecord.cs's file header.

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;

/// <summary>EF Core entity mapped to <c>execution.RunInputs</c>.</summary>
public sealed class RunInputRecord
{
    /// <summary>Primary key, shared with the owning <see cref="WorkflowRunRecord.RunId"/>.</summary>
    public Guid RunId { get; set; }

    /// <summary>The run's input payload, opaque to this component.</summary>
    public string InputPayloadJson { get; set; } = string.Empty;
}
