// File: RunHistoryRecord.cs
// The EF Core read-mapped shape of the columns this component needs from execution.RunHistory
// (data-model-specification.md §4.3) - only the four columns the policy evaluator's first
// check reads, not the full row (StartedAt/CompletedAt/DtfInstanceId are irrelevant here and
// deliberately omitted so this component never tempts itself into reading beyond its own
// stated scope of that table).

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Entities;

/// <summary>Read-mapped shape of the columns this component needs from <c>execution.RunHistory</c>.</summary>
public sealed class RunHistoryRecord
{
    /// <summary>Primary key - the run's own identifier.</summary>
    public Guid RunId { get; set; }

    /// <summary>Which tenant owns this run.</summary>
    public Guid TenantId { get; set; }

    /// <summary>Which workflow version this run is executing.</summary>
    public Guid WorkflowVersionId { get; set; }

    /// <summary>The run's current status code (one of <c>ref.RunStatusCodes</c>'s values).</summary>
    public string Status { get; set; } = string.Empty;
}
