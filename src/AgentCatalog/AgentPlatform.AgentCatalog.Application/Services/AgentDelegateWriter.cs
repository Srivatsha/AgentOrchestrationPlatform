// File: AgentDelegateWriter.cs
// build-agents-as-tools (queue step 17.1b-1). Adds and removes a delegate pin on a DRAFT agent version ("Agents this agent may call"). Requires agents.manage, re-checked server-side; the tenant
// and user come only from the validated caller. The pin rules (published callee, same tenant, reach, schemas, self-pin, read-only, cycle, depth) are the ones DelegationValidator applies on
// a full draft save, so the two paths cannot disagree. Persistence is the store's: it locks the agent, requires a Draft, writes the pin and touches the version row so its row version (the ETag a
// publisher reviewed) changes. Pins of a Published version are frozen by a SQL trigger as well. Audit is on the route ([Audited]); this class logs ids only.

using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Adds and removes delegate pins on a draft.</summary>
public sealed class AgentDelegateWriter : IAgentDelegateWriter
{
    private readonly IAgentCatalogStore _store;
    private readonly CatalogCallerGuard _guard;
    private readonly IDelegationValidator _validator;
    private readonly IAgentDelegateCatalog _catalog;
    private readonly ILogger<AgentDelegateWriter> _logger;

    /// <summary>Creates the writer.</summary>
    /// <param name="store">The persistence port.</param>
    /// <param name="guard">Resolves the caller and checks agents.manage.</param>
    /// <param name="validator">The pin rules.</param>
    /// <param name="catalog">Reads the pins back as picker entries.</param>
    /// <param name="logger">Records changes (ids only).</param>
    public AgentDelegateWriter(
        IAgentCatalogStore store, CatalogCallerGuard guard, IDelegationValidator validator, IAgentDelegateCatalog catalog, ILogger<AgentDelegateWriter> logger)
    {
        _store = store;
        _guard = guard;
        _validator = validator;
        _catalog = catalog;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require agents.manage; take tenant and author from the caller.
    /// 2. Find the version in the tenant (missing or foreign is not found); it must be a Draft (a published version's pins are frozen: conflict).
    /// 3. Judge the draft's pins plus the new one with the full pin rules (throws coded problems).
    /// 4. The store pins it under the agent lock (idempotent) and touches the row.
    /// 5. Return the pins as picker entries.
    /// </remarks>
    public async Task<IReadOnlyList<AgentDelegateInfo>> AddDelegateAsync(Guid agentVersionId, Guid delegateVersionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.AgentsManage).ConfigureAwait(false);
        var version = await RequireDraftAsync(tenantId, agentVersionId, cancellationToken).ConfigureAwait(false);
        var pins = (version.DelegateVersionIds ?? Array.Empty<Guid>()).Append(delegateVersionId).Distinct().ToArray();
        await _validator.ValidatePinsAsync(tenantId, version.AgentId, version.ProjectId, pins, cancellationToken).ConfigureAwait(false);
        await _store.AddDelegateAsync(tenantId, agentVersionId, delegateVersionId, userId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation(
            "Agent catalog: delegate version {DelegateVersionId} pinned to draft {AgentVersionId} by {UserId} in tenant {TenantId}.", delegateVersionId, agentVersionId, userId, tenantId);
        return await _catalog.GetDelegatesAsync(tenantId, agentVersionId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require agents.manage; take tenant and author from the caller.
    /// 2. Find the version in the tenant; it must be a Draft.
    /// 3. The store removes the pin under the agent lock (idempotent) and touches the row.
    /// </remarks>
    public async Task RemoveDelegateAsync(Guid agentVersionId, Guid delegateVersionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.AgentsManage).ConfigureAwait(false);
        await RequireDraftAsync(tenantId, agentVersionId, cancellationToken).ConfigureAwait(false);
        await _store.RemoveDelegateAsync(tenantId, agentVersionId, delegateVersionId, userId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation(
            "Agent catalog: delegate version {DelegateVersionId} unpinned from draft {AgentVersionId} by {UserId} in tenant {TenantId}.", delegateVersionId, agentVersionId, userId, tenantId);
    }

    /// <summary>Loads the version and requires it to be an editable draft of a non-archived agent.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="agentVersionId">The version.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The draft version.</returns>
    /// <exception cref="AgentCatalogNotFoundException">Missing or another tenant's version.</exception>
    /// <exception cref="AgentCatalogConflictException">The version is Published, or its agent is archived.</exception>
    private async Task<Models.AgentVersionDefinition> RequireDraftAsync(Guid tenantId, Guid agentVersionId, CancellationToken cancellationToken)
    {
        var version = await _store.FindVersionAsync(tenantId, agentVersionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        if (version.IsArchived)
        {
            throw new AgentCatalogConflictException("The agent is archived.");
        }

        if (version.Status != DefinitionStatus.Draft)
        {
            throw new AgentCatalogConflictException("DELEGATES_FROZEN", "A published version's delegates cannot be changed. Save a new draft first.");
        }

        return version;
    }
}
