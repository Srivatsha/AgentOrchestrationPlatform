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
    public Task<ApprovalProjectScope> GetScopeAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
        Task.FromResult(ScopesByUser.TryGetValue(userId, out var scope) ? scope : Scope);

    /// <summary>Per-user scope overrides (a user not listed gets <see cref="Scope"/>).</summary>
    public Dictionary<Guid, ApprovalProjectScope> ScopesByUser { get; } = new();

    /// <summary>The users this fake treats as tenant administrators (personas.manage).</summary>
    public HashSet<Guid> Administrators { get; } = new();

    /// <inheritdoc />
    public Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId, CancellationToken ct) => Task.FromResult(Administrators.Contains(userId));
}
