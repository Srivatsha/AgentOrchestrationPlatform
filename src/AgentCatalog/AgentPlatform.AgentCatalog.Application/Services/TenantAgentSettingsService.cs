// File: TenantAgentSettingsService.cs
// ITenantAgentSettingsService: the tenant-wide maximum for agent tool calls (spec section 21, amended
// 2026-11-12). No row means the configured platform defaults. The service never trusts a client: the tenant and
// the acting user are passed in by the host from the validated token, and the controller applies the same
// tenant-administrator rule as the LLM settings before calling it. Values are validated here against the same
// ranges the database CHECK constraints enforce, so a refusal is a clear 400 rather than a SQL error.
// build-agents-as-tools: the same row also holds the delegation depth limit (MaxDelegationDepth, 1 to the hard maximum 3, default 3 when no row); read with the other settings, set through
// ITenantDelegationSettingsService, which only ever updates that column.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Reads and writes the tenant's tool-call maximum.</summary>
public sealed class TenantAgentSettingsService : ITenantAgentSettingsService, ITenantDelegationSettingsService
{
    private readonly ITenantAgentSettingsStore _store;
    private readonly AgentCatalogLimits _limits;
    private readonly ILogger<TenantAgentSettingsService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persistence.</param>
    /// <param name="limits">The configured platform defaults.</param>
    /// <param name="logger">Records changes.</param>
    public TenantAgentSettingsService(ITenantAgentSettingsStore store, AgentCatalogLimits limits, ILogger<TenantAgentSettingsService> logger)
    {
        _store = store;
        _limits = limits;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the tenant's row (tenant-filtered in SQL).
    /// 2. With no row, the maximum is the platform default; otherwise the row's values, with who and when.
    /// </remarks>
    public async Task<AgentToolCallSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        var defaults = _limits.PlatformDefaults();
        var row = await _store.FindAsync(tenantId, cancellationToken).ConfigureAwait(false);
        return row is null
            ? new AgentToolCallSettings(
                defaults.MaxToolCallsPerResponse, defaults.MaxToolCallsPerNode, true,
                defaults.MaxToolCallsPerResponse, defaults.MaxToolCallsPerNode, null, null, null, DelegationLimits.DefaultMaxDepth)
            : new AgentToolCallSettings(
                row.Limits.MaxToolCallsPerResponse, row.Limits.MaxToolCallsPerNode, false,
                defaults.MaxToolCallsPerResponse, defaults.MaxToolCallsPerNode, row.UpdatedAt, row.UpdatedByUserId, row.ToolResultWindow, row.MaxDelegationDepth);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Refuse a depth outside 1 to the hard maximum 3 with code DELEGATION_DEPTH_SETTING_INVALID.
    /// </remarks>
    public void ValidateDepth(int maxDelegationDepth)
    {
        if (!DelegationLimits.IsValidSetting(maxDelegationDepth))
        {
            throw new AgentCatalogValidationException(
                DelegationCodes.DepthSettingInvalid, $"The delegation depth must be between 1 and {DelegationLimits.HardMaxDepth}; a tenant may lower the limit but never raise it above {DelegationLimits.HardMaxDepth}.");
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Validate the depth (1 to 3).
    /// 2. Upsert only the depth column; the tool-call maximums are untouched (a new row takes the platform defaults).
    /// 3. Log tenant, value and actor; no existing version is edited.
    /// 4. Return the stored settings.
    /// </remarks>
    public async Task<AgentToolCallSettings> SetMaxDelegationDepthAsync(Guid tenantId, int maxDelegationDepth, Guid actorUserId, CancellationToken cancellationToken)
    {
        ValidateDepth(maxDelegationDepth);
        await _store.UpsertDelegationDepthAsync(tenantId, maxDelegationDepth, _limits.PlatformDefaults(), actorUserId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Agent catalog: tenant {TenantId} delegation depth limit set to {Depth} by {UserId}.", tenantId, maxDelegationDepth, actorUserId);
        return await GetAsync(tenantId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Validate 1 to 64 per response, 1 to 1000 per node, per response not above per node, and a tool-result window of 0 to 50 or null (all problems reported together).
    /// 2. Upsert the tenant's row with the acting user.
    /// 3. Log tenant, values and actor; no existing version is edited.
    /// 4. Return the stored settings.
    /// </remarks>
    public async Task<AgentToolCallSettings> SetAsync(
        Guid tenantId, int maxToolCallsPerResponse, int maxToolCallsPerNode, Guid actorUserId, CancellationToken cancellationToken, int? toolResultWindow = null)
    {
        var errors = new List<string>();
        if (toolResultWindow is < 0 or > AgentToolCallLimits.AbsoluteToolResultWindow)
        {
            errors.Add($"ToolResultWindow must be between 0 and {AgentToolCallLimits.AbsoluteToolResultWindow}.");
        }

        if (maxToolCallsPerResponse < 1 || maxToolCallsPerResponse > AgentToolCallLimits.AbsolutePerResponse)
        {
            errors.Add($"MaxToolCallsPerResponse must be between 1 and {AgentToolCallLimits.AbsolutePerResponse}.");
        }

        if (maxToolCallsPerNode < 1 || maxToolCallsPerNode > AgentToolCallLimits.AbsolutePerNode)
        {
            errors.Add($"MaxToolCallsPerNode must be between 1 and {AgentToolCallLimits.AbsolutePerNode}.");
        }

        if (errors.Count == 0 && maxToolCallsPerResponse > maxToolCallsPerNode)
        {
            errors.Add("MaxToolCallsPerResponse must not be more than MaxToolCallsPerNode.");
        }

        if (errors.Count > 0)
        {
            throw new AgentCatalogValidationException(errors);
        }

        await _store.UpsertAsync(tenantId, new AgentToolCallLimits(maxToolCallsPerResponse, maxToolCallsPerNode), actorUserId, cancellationToken, toolResultWindow).ConfigureAwait(false);
        _logger.LogInformation(
            "Agent catalog: tenant {TenantId} tool-call maximum set to {PerResponse} per response and {PerNode} per node, tool-result window {Window}, by {UserId}.",
            tenantId, maxToolCallsPerResponse, maxToolCallsPerNode, toolResultWindow, actorUserId);
        return await GetAsync(tenantId, cancellationToken).ConfigureAwait(false);
    }
}
