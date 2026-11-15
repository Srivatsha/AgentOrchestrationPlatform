// File: FakeAssigneeResolutionService.cs
// An in-memory IAssigneeResolutionService double for Application-layer unit tests, backed by a
// simple registration list rather than the real tenancy.Users/Roles/TenantUserRoles schema -
// the real schema-backed behavior is exercised separately by
// Integration/AssigneeResolutionIntegrationTests.cs against the real database.

namespace AgentPlatform.ApprovalsHitl.Tests.Fakes;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>In-memory <see cref="IAssigneeResolutionService"/> double.</summary>
public sealed class FakeAssigneeResolutionService : IAssigneeResolutionService
{
    private readonly Dictionary<(AssigneeKind Kind, string Identifier, Guid TenantId), List<ResolvedAssignee>> _registrations = new();

    /// <summary>Registers <paramref name="assignees"/> as the resolution result for <paramref name="rule"/> within <paramref name="tenantId"/>.</summary>
    /// <param name="rule">The rule to register a result for.</param>
    /// <param name="tenantId">The tenant this registration applies within.</param>
    /// <param name="assignees">The users this rule should resolve to.</param>
    public void Register(AssigneeRule rule, Guid tenantId, params ResolvedAssignee[] assignees)
    {
        _registrations[(rule.Kind, rule.Identifier, tenantId)] = assignees.ToList();
    }

    private readonly Dictionary<Guid, List<ResolvedAssignee>> _administrators = new();

    /// <summary>Registers the tenant administrators (personas.manage holders) of a tenant.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="administrators">The administrators.</param>
    public void RegisterAdministrators(Guid tenantId, params ResolvedAssignee[] administrators)
    {
        _administrators[tenantId] = administrators.ToList();
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ResolvedAssignee>> ResolveTenantAdministratorsAsync(Guid tenantId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ResolvedAssignee>>(_administrators.TryGetValue(tenantId, out var found) ? found : new List<ResolvedAssignee>());

    /// <inheritdoc />
    public Task<IReadOnlyList<ResolvedAssignee>> ResolveAsync(AssigneeRule rule, Guid tenantId, CancellationToken cancellationToken)
    {
        var found = _registrations.TryGetValue((rule.Kind, rule.Identifier, tenantId), out var assignees) ? assignees : new List<ResolvedAssignee>();
        return Task.FromResult<IReadOnlyList<ResolvedAssignee>>(found);
    }

    /// <inheritdoc />
    public async Task<bool> IsMemberAsync(AssigneeRule rule, Guid tenantId, UserId candidate, CancellationToken cancellationToken)
    {
        var resolved = await ResolveAsync(rule, tenantId, cancellationToken).ConfigureAwait(false);
        return resolved.Any(a => a.UserId == candidate);
    }
}
