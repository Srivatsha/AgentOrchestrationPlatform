// File: FakePermissionChecker.cs
// Configurable IPermissionChecker test double - the real implementation is build-identity-access-
// service's to provide (see IPermissionChecker.cs's header, and this chunk's own brief: no
// ProjectReference is taken on that sibling's assembly); this fake is the only way this chunk's own
// tests can prove its own authorization call sites behave correctly, in either direction, without
// coupling to that concurrently-building chunk.

namespace AgentPlatform.AssetsService.Tests.Fakes;

using AgentPlatform.AssetsService.Application.Interfaces;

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
