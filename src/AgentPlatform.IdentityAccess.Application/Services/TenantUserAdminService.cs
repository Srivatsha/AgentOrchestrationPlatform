// File: TenantUserAdminService.cs
// The concrete ITenantUserAdminService: a personas.manage gate in front of ITenantUserAdminReader. The gate
// uses the same database-persona IPermissionChecker as every other check, evaluated for the ambient caller in the
// tenant passed in (the validated token's tenant). A denied attempt is logged as a security event.

namespace AgentPlatform.IdentityAccess.Application.Services;

using Microsoft.Extensions.Logging;

using AgentPlatform.IdentityAccess.Application.Interfaces;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.IdentityAccess.Domain.Exceptions;

/// <summary>The concrete <see cref="ITenantUserAdminService"/>.</summary>
public sealed class TenantUserAdminService : ITenantUserAdminService
{
    private const string PersonasManagePermissionCode = "personas.manage";

    private readonly ITenantUserAdminReader _reader;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ICallerContextAccessor _callerContext;
    private readonly ILogger<TenantUserAdminService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="reader">Persistence port for the reads.</param>
    /// <param name="permissionChecker">The platform's database-persona authorization seam.</param>
    /// <param name="callerContext">Ambient caller accessor - the permission check's subject.</param>
    /// <param name="logger">Logger for denials.</param>
    public TenantUserAdminService(
        ITenantUserAdminReader reader,
        IPermissionChecker permissionChecker,
        ICallerContextAccessor callerContext,
        ILogger<TenantUserAdminService> logger)
    {
        _reader = reader;
        _permissionChecker = permissionChecker;
        _callerContext = callerContext;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require personas.manage for the ambient caller in this tenant.
    /// 2. Read the tenant's users (the reader filters on the explicit tenant).
    /// </remarks>
    public async Task<PagedResult<TenantUserAdminView>> ListUsersAsync(Guid tenantId, string? search, int page, int pageSize, CancellationToken cancellationToken = default)
    {
        await EnsureCallerCanManagePersonasAsync(tenantId).ConfigureAwait(false);
        return await _reader.ListUsersAsync(tenantId, search, page, pageSize, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require personas.manage for the ambient caller in this tenant.
    /// 2. Read every persona with this tenant's holders.
    /// </remarks>
    public async Task<IReadOnlyList<PersonaHolders>> ListPersonaHoldersAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await EnsureCallerCanManagePersonasAsync(tenantId).ConfigureAwait(false);
        return await _reader.ListPersonaHoldersAsync(tenantId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Throws <see cref="PersonaAuthorizationException"/> unless the ambient caller holds personas.manage in the tenant.</summary>
    /// <param name="tenantId">The tenant the caller is acting in.</param>
    private async Task EnsureCallerCanManagePersonasAsync(Guid tenantId)
    {
        var callerId = _callerContext.CurrentUserId;
        if (!await _permissionChecker.HasPermissionAsync(tenantId, callerId, PersonasManagePermissionCode).ConfigureAwait(false))
        {
            _logger.LogWarning("User {UserId} denied the personas.manage-gated user directory in tenant {TenantId}.", callerId, tenantId);
            throw new PersonaAuthorizationException(tenantId, callerId);
        }
    }
}
