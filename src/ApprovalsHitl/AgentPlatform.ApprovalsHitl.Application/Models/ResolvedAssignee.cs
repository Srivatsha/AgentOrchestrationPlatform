// File: ResolvedAssignee.cs
// One concrete user IAssigneeResolutionService.ResolveAsync resolves an AssigneeRule to, carrying
// exactly the contact fields a notification channel needs (real tenancy.Users columns - see
// data-model-specification.md's tenancy schema) so INotificationDispatcher never has to make a
// second round-trip per recipient.

namespace AgentPlatform.ApprovalsHitl.Application.Models;

using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>A concrete user an <see cref="Domain.ValueObjects.AssigneeRule"/> resolved to.</summary>
/// <param name="UserId">The user's identity.</param>
/// <param name="Email">The user's <c>tenancy.Users.Email</c> address, for the email channel.</param>
/// <param name="DisplayName">The user's <c>tenancy.Users.DisplayName</c>, for a human-readable notification body.</param>
public sealed record ResolvedAssignee(UserId UserId, string Email, string DisplayName);
