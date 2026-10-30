// File: EfPermissionChecker.cs
// THE CANONICAL IMPLEMENTATION of component-technical-specification.md §18's IPermissionChecker -
// the platform's single authorization seam. This is a thin, request-scoped caching decorator over
// IPersonaDefinitionReader.HasPermissionAsync's real query against tenancy.TenantUserRoles/
// RolePermissions/Permissions (SRP: this class owns caching, the reader owns the query).
//
// PER-REQUEST CACHE, NEVER CROSS-REQUEST - HOW THIS IS GUARANTEED, NOT JUST DOCUMENTED. Component
// spec §18's checklist: "HasPermissionAsync is cacheable per (tenantId, userId) for the lifetime of
// a single request... but the cache is request-scoped only, never cross-request." The cache here is
// a plain, non-static Dictionary field on THIS INSTANCE - it carries no ambient/static state at all.
// Correctness therefore depends entirely on this class being registered Scoped (see
// IdentityAccessServiceCollectionExtensions.cs), which is the standard ASP.NET Core unit of
// "one instance per request": a new DI scope - and therefore a brand-new EfPermissionChecker with an
// empty cache - is created per HTTP request by the hosting framework. There is no way for a cached
// `true` to leak into a different request's scope, because there is no shared storage location for
// it to leak through; a stale cached `true` for a just-revoked permission within the SAME request is
// an accepted tradeoff the spec itself describes as the intended behavior ("cacheable... for the
// lifetime of a single request").

namespace AgentPlatform.IdentityAccess.Infrastructure.Persistence;

using AgentPlatform.IdentityAccess.Application.Interfaces;

/// <summary>The concrete, canonical <see cref="IPermissionChecker"/>. Must be registered
/// <c>Scoped</c> - see this file's header for why that registration lifetime IS the correctness
/// guarantee for its per-request cache, not an incidental detail.</summary>
public sealed class EfPermissionChecker : IPermissionChecker
{
    private readonly IPersonaDefinitionReader _reader;
    private readonly Dictionary<(Guid TenantId, Guid UserId, string PermissionCode), bool> _cache = new();

    /// <summary>Creates the checker.</summary>
    /// <param name="reader">The real query this checker caches answers from.</param>
    public EfPermissionChecker(IPersonaDefinitionReader reader)
    {
        _reader = reader;
    }

    /// <inheritdoc />
    public async Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode)
    {
        var key = (tenantId, userId, permissionCode);
        if (_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var result = await _reader.HasPermissionAsync(tenantId, userId, permissionCode).ConfigureAwait(false);
        _cache[key] = result;
        return result;
    }
}
