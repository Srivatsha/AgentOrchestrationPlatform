// File: NotificationResult.cs
// The LSP-uniform result type component-technical-specification.md §5 requires: "every
// INotificationChannel must complete or fault via the same NotificationResult, so the dispatcher
// can fan out to all channels uniformly."

namespace AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>The outcome of one <see cref="Interfaces.INotificationChannel"/> delivery attempt.</summary>
/// <param name="Success">Whether delivery succeeded.</param>
/// <param name="FailureReason">A human-readable reason when <paramref name="Success"/> is <see langword="false"/>; otherwise <see langword="null"/>.</param>
public sealed record NotificationResult(bool Success, string? FailureReason)
{
    /// <summary>A successful delivery result.</summary>
    public static NotificationResult Delivered() => new(true, null);

    /// <summary>A failed delivery result carrying a human-readable reason.</summary>
    /// <param name="reason">Why delivery failed.</param>
    public static NotificationResult Failed(string reason) => new(false, reason);
}
