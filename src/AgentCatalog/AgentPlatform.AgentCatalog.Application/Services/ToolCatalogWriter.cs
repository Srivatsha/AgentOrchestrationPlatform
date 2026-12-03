// File: ToolCatalogWriter.cs
// IToolCatalogWriter: the tool rules of spec section 21. Create and edit need tools.manage, publish
// needs tools.publish, and archive and unarchive need tools.archive (Admin only), each re-checked here. A tool holds a connector type (which must be registered), connector-specific operation config,
// an input schema, a side effect, and at most a credential TARGET TYPE and SCOPE NAME - never a secret;
// the content rules refuse a secret-looking OperationConfigJson. Publishing a tool version needs
// tools.publish (not tools.manage), and the author of a version that writes or has a credential scope
// cannot publish it (tool maker-checker, build-agent-catalog-hardening). Publish also takes the row
// version token the reviewer saw, and the tool's name and description are captured onto the version.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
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
    private readonly IApprovalPolicy? _approvals;

    /// <summary>Creates the writer.</summary>
    /// <param name="store">The persistence port.</param>
    /// <param name="projects">Tenant-scoped project existence.</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="validation">Content rules.</param>
    /// <param name="logger">Records publishes.</param>
    /// <param name="approvals">The one approval policy (build-simple-approvals); null keeps the strict rule: a second person is required.</param>
    public ToolCatalogWriter(
        IToolCatalogStore store,
        IProjectValidator projects,
        CatalogCallerGuard guard,
        CatalogValidation validation,
        ILogger<ToolCatalogWriter> logger,
        IApprovalPolicy? approvals = null)
    {
        _approvals = approvals;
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
        if (ToolNameRule.IsReserved(request.Name))
        {
            throw new AgentCatalogValidationException("TOOL_NAME_RESERVED", "The name read_artifact is reserved for a built-in tool.");
        }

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
    ///    connectors.ConnectorRegistry and the operation key (or the connector's default) to exist in
    ///    connectors.ConnectorOperations and not be Planned (OPERATION_NOT_AVAILABLE), then updates the existing
    ///    draft or inserts the next version number.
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
            ConnectorOperationKey = string.IsNullOrWhiteSpace(draft.ConnectorOperationKey) ? null : draft.ConnectorOperationKey.Trim(),
        };
        return await _store.SaveDraftAsync(tenantId, toolId, userId, normalized, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require tools.publish; parse the expected row version (missing = precondition required, malformed = validation error).
    /// 2. The store locks the draft in the caller's tenant, compares the row version under that lock (stale = conflict,
    ///    nothing changed) and re-validates the content inside the transaction.
    /// 3. Inside that transaction, refuse a tool name that breaks the provider-safe pattern (letters, digits, underscore, hyphen,
    ///    1 to 64 characters), then refuse the author when the version writes or has a credential scope (maker-checker).
    /// 3b. Inside the same transaction, refuse a version whose effective operation is Planned (OPERATION_NOT_AVAILABLE),
    ///    resolved by the store's read of connectors.ConnectorOperations under the same lock.
    /// 4. The store captures the tool's name and description, then sets Published, PublishedBy and PublishedAt; the
    ///    content and the captured identity are immutable from here.
    /// </remarks>
    public async Task PublishVersionAsync(Guid toolVersionId, string? expectedRowVersion, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ToolsPublish).ConfigureAwait(false);
        var expected = RowVersionToken.Parse(expectedRowVersion);
        var requireSecondPerson = await _approvals.RequireSecondPersonOrStrictAsync(tenantId, cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.PublishAsync(tenantId, toolVersionId, userId, expected, version =>
            {
                _validation.ValidateToolDraft(new ToolDraft(
                    version.ConnectorType, version.OperationConfigJson, version.InputSchemaJson,
                    version.SideEffect, version.CredentialTargetType, version.CredentialScopeName, version.ConnectorOperationKey, version.Pin));

                if (ToolNameRule.IsReserved(version.ToolName))
                {
                    throw new AgentCatalogValidationException("TOOL_NAME_RESERVED", "The name read_artifact is reserved for a built-in tool; rename the tool, then publish.");
                }

                // C25, C26: a definition tool is published only while its definition version is usable and its connection is unchanged.
                var isBrowserTool = ConnectorOperationRule.IsBrowser(version.ConnectorType, version.ConnectorOperationKey);
                if (isBrowserTool && version.Pin is null)
                {
                    // BE-C01: no pinned connection is the same answer as a missing one.
                    throw new AgentCatalogValidationException("DEFINITION_PIN_INVALID", "The definition version, connection or operation was not found, or does not match each other.");
                }

                if (isBrowserTool && BrowserToolRules.SecureRefProblem(version.FixedParametersJson, version.CredentialScopeName) is { } secureProblem)
                {
                    // BE-C18 (asset model): a stored tool that still names a credential scope never publishes ("pick a Credential asset"); the asset itself is checked by the store.
                    throw new AgentCatalogValidationException(secureProblem, secureProblem switch
                    {
                        BrowserToolRules.AssetRequiredCode => BrowserToolRules.AssetRequiredMessage,
                        BrowserToolRules.ScopeMismatchCode => BrowserToolRules.ScopeMismatchMessage,
                        _ => "The fixed secure reference is not valid.",
                    });
                }

                if (isBrowserTool && version.SecureTextAssetRefusalCode is { } assetRefusal)
                {
                    // Deliverable 4: the Credential asset is re-checked under the publish lock (it may have been deleted, retyped or repointed since the draft was saved).
                    throw new AgentCatalogValidationException(assetRefusal, assetRefusal == BrowserToolRules.ScopeMismatchCode ? BrowserToolRules.ScopeMismatchMessage : BrowserToolRules.AssetNotFoundMessage);
                }

                if (version.IsDefinitionBacked && (version.Pin is null || (!isBrowserTool && !string.Equals(version.ConnectorOperationKey, ConnectorOperationRule.HttpApiDefinitionOperationKey, StringComparison.Ordinal))))
                {
                    throw new AgentCatalogValidationException("DEFINITION_PIN_REQUIRED", "A definition tool needs all three pin columns and the 'definition' operation.");
                }

                if (version.DefinitionRefusalCode is { } definitionRefusal)
                {
                    throw new AgentCatalogValidationException(definitionRefusal, "The tool cannot be published: its definition version or connection is not usable (" + definitionRefusal + ").");
                }

                if (version.AvailabilityRefusalCode is ConnectorOperationRule.ConnectorNotAvailableCode)
                {
                    throw new AgentCatalogValidationException(
                        ConnectorOperationRule.ConnectorNotAvailableCode,
                        $"The tool cannot be published: {version.AvailabilityRefusalMessage}");
                }

                if (version.EffectiveOperationKey is null || version.OperationStatus is null)
                {
                    throw new AgentCatalogValidationException(
                        $"The tool's operation is not an operation of connector '{version.ConnectorType}'. Choose one of its operations, then publish.");
                }

                if (version.AvailabilityRefusalCode is { } refusal)
                {
                    throw new AgentCatalogValidationException(
                        refusal,
                        $"The tool cannot be published: {version.AvailabilityRefusalMessage}");
                }

                if (!ToolNameRule.IsProviderSafe(version.ToolName))
                {
                    throw new AgentCatalogValidationException(
                        $"The tool's name must match {ToolNameRule.Pattern} (letters, digits, underscore and hyphen, up to 64 characters) so every model provider accepts it. Rename the tool, then publish.");
                }

                // The one approval rule (build-simple-approvals): only a tool that writes or has a credential scope needs a second person, and then only the author is refused.
                if (MakerCheckerRule.ToolRequiresChecker(version.SideEffect == ToolSideEffect.Write, version.CredentialScopeName)
                    && _approvals.JudgeOrStrict(requireSecondPerson, userId, new[] { version.AuthoredBy }) == ApprovalVerdict.Refused)
                {
                    throw new AgentCatalogMakerCheckerException(
                        "The author of this tool version cannot publish it: it writes or needs a credential scope, so a different person must publish it.");
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (AgentCatalogMakerCheckerException)
        {
            _logger.LogWarning(
                "Agent catalog: maker-checker refused publish of tool version {ToolVersionId} by its author {UserId} in tenant {TenantId}.",
                toolVersionId, userId, tenantId);
            throw;
        }
        catch (AgentCatalogConflictException ex)
        {
            _logger.LogWarning(
                "Agent catalog: publish of tool version {ToolVersionId} by {UserId} in tenant {TenantId} refused: {Reason}",
                toolVersionId, userId, tenantId, ex.Message);
            throw;
        }

        _logger.LogInformation("Agent catalog: tool version {ToolVersionId} published by {UserId} in tenant {TenantId}.", toolVersionId, userId, tenantId);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require tools.archive (Admin only; tools.manage no longer archives); take the tenant and the actor from the caller (never a request field).
    /// 2. The store sets ArchivedAt only for a tool of this tenant (missing or foreign = not found) and leaves an already archived tool unchanged.
    /// 3. Log the archive with tool, user and tenant (the catalog's audit trail is the structured log; there is no catalog audit table).
    /// </remarks>
    public async Task ArchiveToolAsync(Guid toolId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ToolsArchive).ConfigureAwait(false);
        await _store.ArchiveAsync(tenantId, toolId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Agent catalog: tool {ToolId} archived by {UserId} in tenant {TenantId}.", toolId, userId, tenantId);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require tools.archive; take the tenant and the actor from the caller.
    /// 2. The store clears ArchivedAt only for a tool of this tenant (missing or foreign = not found); an active tool is left unchanged.
    /// 3. Log the unarchive with tool, user and tenant.
    /// </remarks>
    public async Task UnarchiveToolAsync(Guid toolId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ToolsArchive).ConfigureAwait(false);
        await _store.UnarchiveAsync(tenantId, toolId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Agent catalog: tool {ToolId} unarchived by {UserId} in tenant {TenantId}.", toolId, userId, tenantId);
    }
}
