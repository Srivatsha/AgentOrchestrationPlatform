// File: ToolCatalogWriter.cs
// IToolCatalogWriter: the tool rules of spec section 21. Every method needs tools.manage, re-checked
// here. A tool holds a connector type (which must be registered), connector-specific operation config,
// an input schema, a side effect, and at most a credential TARGET TYPE and SCOPE NAME - never a secret;
// the content rules refuse a secret-looking OperationConfigJson. Section 21 gives tools no maker-checker
// (condition C7), so publishing a tool version needs only tools.manage; that is flagged as an owner
// decision in the completion report.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Services;

/// <summary>Creates, edits and publishes tools.</summary>
public sealed class ToolCatalogWriter : IToolCatalogWriter
{
    private readonly IToolCatalogStore _store;
    private readonly IProjectValidator _projects;
    private readonly CatalogCallerGuard _guard;
    private readonly CatalogValidation _validation;
    private readonly ILogger<ToolCatalogWriter> _logger;

    /// <summary>Creates the writer.</summary>
    /// <param name="store">The persistence port.</param>
    /// <param name="projects">Tenant-scoped project existence.</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="validation">Content rules.</param>
    /// <param name="logger">Records publishes.</param>
    public ToolCatalogWriter(
        IToolCatalogStore store,
        IProjectValidator projects,
        CatalogCallerGuard guard,
        CatalogValidation validation,
        ILogger<ToolCatalogWriter> logger)
    {
        _store = store;
        _projects = projects;
        _guard = guard;
        _validation = validation;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require tools.manage; take the tenant from the caller.
    /// 2. Validate the name (the name the model sees) and description.
    /// 3. When a project is named, require it to exist in the caller's tenant.
    /// 4. Insert; a name already used in the tenant is a conflict.
    /// </remarks>
    public async Task<Guid> CreateToolAsync(CreateToolRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.ToolsManage).ConfigureAwait(false);
        _validation.ValidateCreateTool(request);
        if (request.ProjectId is { } projectId && !await _projects.ProjectExistsAsync(projectId).ConfigureAwait(false))
        {
            throw new AgentCatalogNotFoundException();
        }

        return await _store.InsertToolAsync(tenantId, request, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require tools.manage; take tenant and author from the caller.
    /// 2. Validate the content: JSON shape, no secret-looking operation config, credential pointer pair.
    /// 3. The store, in one transaction under a per-tool lock, requires the connector type to exist in
    ///    connectors.ConnectorRegistry, then updates the existing draft or inserts the next version number.
    /// </remarks>
    public async Task<Guid> SaveDraftVersionAsync(Guid toolId, ToolDraft draft, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ToolsManage).ConfigureAwait(false);
        _validation.ValidateToolDraft(draft);
        var normalized = draft with
        {
            ConnectorType = draft.ConnectorType.Trim(),
            CredentialTargetType = string.IsNullOrWhiteSpace(draft.CredentialTargetType) ? null : draft.CredentialTargetType.Trim(),
            CredentialScopeName = string.IsNullOrWhiteSpace(draft.CredentialScopeName) ? null : draft.CredentialScopeName.Trim(),
        };
        return await _store.SaveDraftAsync(tenantId, toolId, userId, normalized, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require tools.manage.
    /// 2. The store locks the draft in the caller's tenant and re-validates its content inside the transaction.
    /// 3. The store sets Published, PublishedBy and PublishedAt; the content is immutable from here.
    /// </remarks>
    public async Task PublishVersionAsync(Guid toolVersionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ToolsManage).ConfigureAwait(false);
        await _store.PublishAsync(tenantId, toolVersionId, userId, version =>
            _validation.ValidateToolDraft(new ToolDraft(
                version.ConnectorType, version.OperationConfigJson, version.InputSchemaJson,
                version.SideEffect, version.CredentialTargetType, version.CredentialScopeName)),
            cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Agent catalog: tool version {ToolVersionId} published by {UserId} in tenant {TenantId}.", toolVersionId, userId, tenantId);
    }
}
