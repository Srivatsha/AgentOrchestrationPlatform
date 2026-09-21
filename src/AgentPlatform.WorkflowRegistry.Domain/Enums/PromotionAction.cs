// File: PromotionAction.cs
// Mirrors the CHECK (Action IN ('Promote', 'Rollback')) constraint on registry.PromotionHistory.

namespace AgentPlatform.WorkflowRegistry.Domain.Enums;

/// <summary>The kind of action recorded in one <c>registry.PromotionHistory</c> row.</summary>
public enum PromotionAction
{
    /// <summary>A draft or previously-promoted version was promoted to an environment.</summary>
    Promote,

    /// <summary>An environment was reverted to its immediately prior promoted version.</summary>
    Rollback
}

/// <summary>Two-way mapping between <see cref="PromotionAction"/> and
/// <c>registry.PromotionHistory.Action</c>'s persisted string values.</summary>
public static class PromotionActionExtensions
{
    /// <summary>Converts a <see cref="PromotionAction"/> to its persisted string form.</summary>
    /// <param name="action">The action to convert.</param>
    /// <returns><c>"Promote"</c> or <c>"Rollback"</c>, matching the table's CHECK constraint exactly.</returns>
    public static string ToCode(this PromotionAction action) => action switch
    {
        PromotionAction.Promote => "Promote",
        PromotionAction.Rollback => "Rollback",
        _ => throw new ArgumentOutOfRangeException(nameof(action), action, "Unhandled promotion action.")
    };
}
