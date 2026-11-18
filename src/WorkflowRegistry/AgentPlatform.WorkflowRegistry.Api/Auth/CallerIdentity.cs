// File: CallerIdentity.cs
// Resolves the calling user's id from the validated bearer token's "sub" claim - the same claim
// the Gateway's controllers read (ApprovalsController.ResolveUserId). The author of a draft and the
// approver of a promotion are security-relevant facts (maker-checker compares them), so they must
// never be taken from a request body, where any caller could claim to be someone else.

using System.Security.Claims;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Api.Auth;

/// <summary>Reads the authenticated caller's identity from claims.</summary>
public static class CallerIdentity
{
    /// <summary>
    /// Tries to read the caller's user id from the validated "sub" (or NameIdentifier) claim.
    /// </summary>
    /// <param name="user">The request's authenticated principal.</param>
    /// <param name="userId">The caller's id when present and well-formed.</param>
    /// <returns>True when a well-formed user id claim exists; false means the endpoint should answer 401.</returns>
    public static bool TryGetUserId(ClaimsPrincipal user, out UserId userId)
    {
        var raw = user.FindFirst("sub")?.Value ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value;
        if (Guid.TryParse(raw, out var parsed) && parsed != Guid.Empty)
        {
            userId = new UserId(parsed);
            return true;
        }

        userId = default;
        return false;
    }
}
