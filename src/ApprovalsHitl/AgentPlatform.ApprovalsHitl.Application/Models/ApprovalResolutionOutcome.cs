// File: ApprovalResolutionOutcome.cs
// The structured result of IApprovalTaskStore.TryResolveAsync's single atomic conditional UPDATE
// statement - see that interface's own header for why this is a return value, not an exception
// thrown from the persistence layer itself.

namespace AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>The outcome of one atomic <c>TryResolveAsync</c> attempt.</summary>
public enum ApprovalResolutionOutcome
{
    /// <summary>This call's conditional UPDATE affected exactly one row - it won the race.</summary>
    Resolved = 0,

    /// <summary>The row exists, in the caller's tenant, but was already Resolved by another caller.</summary>
    AlreadyResolved = 1,

    /// <summary>No row visible to the caller's tenant matches the given id.</summary>
    NotFound = 2,
}
