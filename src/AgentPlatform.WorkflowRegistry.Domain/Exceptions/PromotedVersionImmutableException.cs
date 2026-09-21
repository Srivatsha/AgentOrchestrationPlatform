// File: PromotedVersionImmutableException.cs
// The application-layer half of this chunk's Definition of Done: "A promoted version's
// GraphDocument cannot be mutated through this service's API" must be refused by this service
// itself, first - the DB's own INSTEAD OF UPDATE trigger (build-data-model-migrations,
// 0010_Integrity_ImmutabilityTrigger.sql) is the backstop, never the primary guard. This
// exception is thrown by WorkflowRegistryDbContext.SaveChangesAsync's pre-commit guard (see its
// own file header) before a single round-trip to the database is made for the offending change.

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>Thrown when application code attempts to modify <c>GraphDocument</c> on a
/// non-Draft <see cref="Entities.WorkflowVersion"/>.</summary>
public sealed class PromotedVersionImmutableException : Exception
{
    /// <summary>Creates the exception naming the offending version and its current status.</summary>
    /// <param name="versionId">The version whose <c>GraphDocument</c> a caller attempted to change.</param>
    /// <param name="currentStatus">The version's actual status at the time of the attempt.</param>
    public PromotedVersionImmutableException(ValueObjects.WorkflowVersionId versionId, Enums.WorkflowVersionStatus currentStatus)
        : base($"Workflow version '{versionId}' is '{currentStatus}' and its GraphDocument is immutable. " +
               "Create a new draft version instead of editing this one.")
    {
    }
}
