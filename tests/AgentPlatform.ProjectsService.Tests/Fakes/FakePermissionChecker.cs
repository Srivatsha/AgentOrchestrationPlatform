// File: FakePermissionChecker.cs
// Configurable IPermissionChecker test double - the real implementation is build-identity-access-
// service's to provide (see IPermissionChecker.cs's header); this fake is the only way this
// chunk's own tests can prove its own authorization call sites behave correctly, in either
// direction, without that sibling chunk existing yet.

namespace AgentPlatform.ProjectsService.Tests.Fakes;

using AgentPlatform.ProjectsService.Application.Interfaces;

/// <summary>Configurable <see cref="IPermissionChecker"/> test double. See this file's header for why it exists.</summary>
public sealed class FakePermissionChecker : IPermissionChecker
{
    /// <summary>When true, every <see cref="HasPermissionAsync"/> call returns true; when false, every call returns false.</summary>
    public bool GrantAll { get; set; }

    /// <summary>Every (TenantId, UserId, PermissionCode) tuple passed to <see cref="HasPermissionAsync"/>, in call order.</summary>
    public List<(Guid TenantId, Guid UserId, string PermissionCode)> Checks { get; } = new();

    /// <inheritdoc />
    public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode)
    {
        Checks.Add((tenantId, userId, permissionCode));
        return Task.FromResult(GrantAll);
    }
}
