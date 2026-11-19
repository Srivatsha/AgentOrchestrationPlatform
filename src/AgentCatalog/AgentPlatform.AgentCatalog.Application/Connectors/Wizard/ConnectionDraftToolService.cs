// File: ConnectionDraftToolService.cs
// IConnectionDraftToolService: the wizard's "Generate tools for these (drafts)" (build-connection-wizard deliverable 1, Review step). The starter-agents "Generate tools" is not built
// yet, so this creates DRAFT tool versions here, reusing the Agent Catalog's own writer and rules (IToolCatalogWriter: tool name rules, secret-free content, the definition pin
// guards and the store's derived input schema), never writing tool rows itself. Each chosen operation of the connection's PUBLISHED definition version becomes one tool pinned to
// (definition version, connection, operation): read-only, no credential in the tool (the pin copies the connection's pointer), and not usable until a person with tools.publish
// publishes it (tool maker-checker unchanged).
// A tool can pin only a PUBLISHED definition version of a connection that has an ACTIVE revision (the pin triggers of migration 0045), so a connection that has not been approved yet
// answers 409 CONNECTION_NOT_APPROVED: generate the tools after the approval. Project access (IProjectAccessPolicy, same 404) is checked by the caller of this service (the Gateway
// controller) before it runs, exactly as for every other project-scoped catalog route.

using System.Text;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>What the Review step asks for.</summary>
/// <param name="ProjectId">The project the tools belong to, or null for tenant-wide tools.</param>
/// <param name="OperationKeys">The operation keys to generate tools for; null or empty means every operation of the definition.</param>
public sealed record DraftToolsRequest(Guid? ProjectId, IReadOnlyList<string>? OperationKeys);

/// <summary>One generated draft tool.</summary>
/// <param name="ToolId">The tool.</param>
/// <param name="ToolVersionId">Its Draft version.</param>
/// <param name="Name">The tool name the model sees.</param>
/// <param name="OperationKey">The operation it runs.</param>
public sealed record DraftToolResult(Guid ToolId, Guid ToolVersionId, string Name, string OperationKey);

/// <summary>Generates draft tools from a connection's operations.</summary>
public interface IConnectionDraftToolService
{
    /// <summary>Creates a draft tool version for each chosen operation. Needs tools.manage.</summary>
    Task<IReadOnlyList<DraftToolResult>> GenerateAsync(Guid connectionId, DraftToolsRequest request, CancellationToken cancellationToken);
}

/// <summary>Implements <see cref="IConnectionDraftToolService"/> over the tool catalog writer.</summary>
public sealed class ConnectionDraftToolService : IConnectionDraftToolService
{
    private readonly IConnectionStore _connections;
    private readonly IConnectorDefinitionStore _definitions;
    private readonly IToolCatalogWriter _writer;
    private readonly CatalogCallerGuard _guard;
    private readonly IConnectionWizardAudit? _audit;
    private readonly ILogger<ConnectionDraftToolService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="connections">Reads the connection.</param>
    /// <param name="definitions">Reads the definition and its published version.</param>
    /// <param name="writer">The tool catalog writer (its rules apply to every tool created here).</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="logger">Audit log (ids only).</param>
    /// <param name="audit">Records the generation in the platform audit (best effort). Null skips it.</param>
    public ConnectionDraftToolService(
        IConnectionStore connections, IConnectorDefinitionStore definitions, IToolCatalogWriter writer, CatalogCallerGuard guard, ILogger<ConnectionDraftToolService> logger, IConnectionWizardAudit? audit = null)
    {
        _connections = connections;
        _definitions = definitions;
        _writer = writer;
        _guard = guard;
        _logger = logger;
        _audit = audit;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Require tools.manage; the connection must be in the caller's tenant (same not-found) and have an Active revision with a Published definition version (409 CONNECTION_NOT_APPROVED).
    /// 2. Read the published manifest's operations; every requested key must exist (400 OPERATION_UNKNOWN); no key means all.
    /// 3. For each operation: create the tool under a provider-safe name (a taken name gets a numeric suffix) and save a Draft version pinned to (version, connection, operation) through
    ///    the writer, so every catalog rule applies. Nothing is published.
    /// 4. Record the generation in the platform audit (best effort).
    /// </remarks>
    public async Task<IReadOnlyList<DraftToolResult>> GenerateAsync(Guid connectionId, DraftToolsRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ToolsManage).ConfigureAwait(false);
        var detail = await _connections.FindAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var definition = await _definitions.FindAsync(tenantId, detail.Connection.DefinitionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        if (detail.Connection.ActiveRevisionId is null || definition.Definition.LatestPublishedVersionId is not { } versionId)
        {
            throw new AgentCatalogConflictException("CONNECTION_NOT_APPROVED", "Tools can be generated once the connection is approved: a second person must approve it first.");
        }

        var version = await _definitions.FindVersionAsync(tenantId, versionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        var operations = ReadOperations(version.ManifestJson);
        var wanted = request.OperationKeys is { Count: > 0 } keys ? keys : operations.Select(o => o.Key).ToList();
        var unknown = wanted.Where(k => operations.All(o => o.Key != k)).ToList();
        if (unknown.Count > 0)
        {
            throw new AgentCatalogValidationException("OPERATION_UNKNOWN", "One or more operations are not operations of this connection's definition.");
        }

        var results = new List<DraftToolResult>();
        foreach (var key in wanted.Distinct(StringComparer.Ordinal))
        {
            var operation = operations.First(o => o.Key == key);
            var toolId = Guid.Empty;
            var name = string.Empty;
            for (var attempt = 0; attempt < 5; attempt++)
            {
                name = ToolName(detail.Connection.Name, key, attempt);
                try
                {
                    toolId = await _writer.CreateToolAsync(new CreateToolRequest(request.ProjectId, name, Describe(operation)), cancellationToken).ConfigureAwait(false);
                    break;
                }
                catch (AgentCatalogConflictException) when (attempt < 4)
                {
                    // The name is taken in this tenant: try the next numbered one.
                }
            }

            var toolVersionId = await _writer.SaveDraftVersionAsync(
                toolId, new ToolDraft("HttpApi", "{}", "{}", ToolSideEffect.ReadOnly, null, null, null, new DefinitionPin(versionId, connectionId, key, null)), cancellationToken).ConfigureAwait(false);
            results.Add(new DraftToolResult(toolId, toolVersionId, name, key));
        }

        _logger.LogInformation("Connection wizard: {Count} draft tools generated for connection {ConnectionId} by {UserId} in tenant {TenantId}.", results.Count, connectionId, userId, tenantId);
        if (_audit is not null)
        {
            try
            {
                await _audit.RecordAsync(new WizardAuditEvent(WizardAuditAction.ToolsGenerated, WizardAuditOutcome.Granted, null, tenantId, connectionId, DefinitionVersionId: versionId, Count: results.Count), required: false, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError("Connection wizard: the tool generation audit record could not be written ({FailureType}).", ex.GetType().Name);
            }
        }

        return results;
    }

    /// <summary>The description of a generated tool: the operation's description, else its display name, else its key, at most 1,000 characters.</summary>
    private static string Describe(OperationInfo operation)
    {
        var text = string.IsNullOrWhiteSpace(operation.Description) ? operation.DisplayName : operation.Description;
        return string.IsNullOrWhiteSpace(text) ? operation.Key : text.Length > 1000 ? text[..1000] : text;
    }

    /// <summary>A provider-safe tool name: the connection name's letters and digits, an underscore and the operation key, at most 64 characters, with a numeric suffix after a clash.</summary>
    private static string ToolName(string connectionName, string operationKey, int attempt)
    {
        var slug = new StringBuilder();
        foreach (var c in connectionName.ToLowerInvariant())
        {
            if (slug.Length >= 24)
            {
                break;
            }

            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                slug.Append(c);
            }
            else if (slug.Length > 0 && slug[^1] != '_')
            {
                slug.Append('_');
            }
        }

        var suffix = attempt == 0 ? string.Empty : "_" + (attempt + 1);
        var name = (slug.ToString().Trim('_') + "_" + operationKey).Trim('_');
        name = name.Length > 64 - suffix.Length ? name[..(64 - suffix.Length)] : name;
        return name + suffix;
    }

    /// <summary>One operation of a manifest as the generator needs it.</summary>
    private sealed record OperationInfo(string Key, string DisplayName, string? Description);

    /// <summary>Reads the key, display name and description of every operation of a manifest.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Parse the manifest and walk "operations"; an entry without a key is skipped.
    /// 2. An unreadable manifest yields no operations (the generator then has nothing to create).
    /// </remarks>
    private static List<OperationInfo> ReadOperations(string manifestJson)
    {
        var list = new List<OperationInfo>();
        using var document = JsonDocument.Parse(manifestJson);
        if (document.RootElement.TryGetProperty("operations", out var operations) && operations.ValueKind == JsonValueKind.Array)
        {
            foreach (var operation in operations.EnumerateArray())
            {
                if (operation.TryGetProperty("key", out var key) && key.GetString() is { Length: > 0 } text)
                {
                    list.Add(new OperationInfo(
                        text,
                        operation.TryGetProperty("displayName", out var d) ? d.GetString() ?? text : text,
                        operation.TryGetProperty("description", out var ds) ? ds.GetString() : null));
                }
            }
        }

        return list;
    }
}
