// File: FakePermissionChecker.cs
// Configurable IPermissionChecker test double for PersonaAssignmentService's own unit tests, so
// those tests can prove the authorization call-site behavior (check order, which permission code,
// which tenant/caller) without depending on the real EfPermissionChecker/database. The REAL
// implementation is proven for real against the live tenancy.RolePermissions table in
// Integration/EfPermissionCheckerIntegrationTests.cs (architect.md 6a).

namespace AgentPlatform.IdentityAccess.Tests.Fakes;

using AgentPlatform.IdentityAccess.Application.Interfaces;

public sealed class FakePermissionChecker : IPermissionChecker
{
    public bool GrantAll { get; set; }

    public List<(Guid TenantId, Guid UserId, string PermissionCode)> Checks { get; } = new();

    public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode)
    {
        Checks.Add((tenantId, userId, permissionCode));
        return Task.FromResult(GrantAll);
    }
}
