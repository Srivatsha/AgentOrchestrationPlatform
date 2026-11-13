// File: FakeApprovalProjectAccess.cs
// A configurable IApprovalProjectAccess double for tests that do not exercise project membership
// (the default scope is unrestricted) or that need a fixed member scope.

namespace AgentPlatform.ApprovalsHitl.Tests.Fakes;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>Returns a fixed <see cref="ApprovalProjectScope"/> (unrestricted by default).</summary>
public sealed class FakeApprovalProjectAccess : IApprovalProjectAccess
{
    /// <summary>The scope returned to every caller.</summary>
    public ApprovalProjectScope Scope { get; set; } = ApprovalProjectScope.All();

    /// <inheritdoc />
    public Task<ApprovalProjectScope> GetScopeAsync(Guid tenantId, Guid userId, CancellationToken ct) => Task.FromResult(Scope);
}
