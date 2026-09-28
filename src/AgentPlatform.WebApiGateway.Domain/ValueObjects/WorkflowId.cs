// File: WorkflowId.cs
// This chunk's own local WorkflowId, mirroring AgentPlatform.WorkflowRegistry.Domain.ValueObjects.
// WorkflowId's shape exactly (same rationale as TenantId.cs in this folder: Domain cannot
// reference another component's Domain project). The Api layer converts a caller-supplied
// workflow id string into this type at the HTTP boundary and again into the Registry's own
// WorkflowId type immediately before calling its real IWorkflowVersionReader/
// IWorkflowDefinitionStore - see Infrastructure/Persistence/EfPromotedWorkflowVersionResolver.cs.

namespace AgentPlatform.WebApiGateway.Domain.ValueObjects;

/// <summary>
/// Immutable, equality-by-value identifier for a workflow definition, as referenced from a
/// <see cref="Application.Dtos.StartRunRequest"/>.
/// </summary>
public readonly record struct WorkflowId
{
    /// <summary>The underlying GUID value. Never <see cref="Guid.Empty"/> for a validly
    /// constructed instance.</summary>
    public Guid Value { get; }

    /// <summary>
    /// Creates a <see cref="WorkflowId"/> wrapping the given GUID.
    /// </summary>
    /// <param name="value">The workflow's GUID primary key. Must not be <see cref="Guid.Empty"/>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="value"/> is
    /// <see cref="Guid.Empty"/>.</exception>
    public WorkflowId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("A workflow identifier cannot be Guid.Empty.", nameof(value));
        }

        Value = value;
    }

    /// <summary>
    /// Parses a caller-supplied string into a <see cref="WorkflowId"/>, rejecting a missing,
    /// malformed, or empty-GUID value by returning <c>false</c> rather than throwing - this is
    /// input validation at the request boundary, not an internal invariant violation.
    /// </summary>
    /// <param name="value">The candidate string from an HTTP request body.</param>
    /// <param name="workflowId">The parsed <see cref="WorkflowId"/> on success; <c>default</c> otherwise.</param>
    /// <returns><c>true</c> if <paramref name="value"/> was a well-formed, non-empty GUID.</returns>
    public static bool TryParse(string? value, out WorkflowId workflowId)
    {
        if (Guid.TryParse(value, out var guid) && guid != Guid.Empty)
        {
            workflowId = new WorkflowId(guid);
            return true;
        }

        workflowId = default;
        return false;
    }

    /// <summary>Returns the canonical GUID string form of this identifier.</summary>
    public override string ToString() => Value.ToString();
}
