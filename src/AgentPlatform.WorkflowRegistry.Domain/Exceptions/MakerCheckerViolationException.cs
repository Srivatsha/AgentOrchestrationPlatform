// File: MakerCheckerViolationException.cs
// Enforces IPromotionService.PromoteAsync's Steps 1: "Confirm the requesting user is not the same
// user who authored the draft (maker-checker - configurable per tenant policy)." Thrown server
// side, never left to a UI to merely hide the button for.

namespace AgentPlatform.WorkflowRegistry.Domain.Exceptions;

/// <summary>Thrown when a promotion or rollback approver is the same user who authored the
/// version being acted on, in an environment that requires a separate approver for this tenant.</summary>
public sealed class MakerCheckerViolationException : Exception
{
    /// <summary>Creates the exception for a user who attempted to approve their own work.</summary>
    /// <param name="userId">The user who authored the version and also attempted to approve it.
    /// Kept as a property, not in the message: the message is shown to people, who should not see raw ids.</param>
    public MakerCheckerViolationException(ValueObjects.UserId userId)
        : base("You authored this version, so someone else must approve this change to this environment.")
    {
        UserId = userId;
    }

    /// <summary>The user who attempted to approve their own work.</summary>
    public ValueObjects.UserId UserId { get; }
}
