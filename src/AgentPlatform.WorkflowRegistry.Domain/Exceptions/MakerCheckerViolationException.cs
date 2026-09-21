// File: MakerCheckerViolationException.cs
// Enforces IPromotionService.PromoteAsync's Steps 1: "Confirm the requesting user is not the same
// user who authored the draft (maker-checker - configurable per tenant policy)." Thrown server
// side, never left to a UI to merely hide the button for.

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>Thrown when a promotion or rollback approver is the same user who authored the
/// version being acted on, under a tenant policy that requires maker-checker separation.</summary>
public sealed class MakerCheckerViolationException : Exception
{
    /// <summary>Creates the exception naming the user who attempted to approve their own work.</summary>
    /// <param name="userId">The user who authored the version and also attempted to approve it.</param>
    public MakerCheckerViolationException(ValueObjects.UserId userId)
        : base($"User '{userId}' authored this version and cannot also approve its promotion or rollback " +
               "(maker-checker is required by this tenant's policy).")
    {
    }
}
