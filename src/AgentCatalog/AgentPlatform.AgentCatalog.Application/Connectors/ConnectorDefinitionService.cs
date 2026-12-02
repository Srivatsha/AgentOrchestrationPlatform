// File: ConnectorDefinitionService.cs
// IConnectorDefinitionService: the authoring rules for tenant-defined connector definitions (build-connector-framework, D1, D2, D12;
// controls C1 to C6, C14, C15, C17). Tenant and user come only from the validated caller (CatalogCallerGuard), never from a body or a
// manifest (C1). Every manifest that is saved, imported or published goes through the one shared ConnectorManifestValidator; a manifest
// that fails is never written and the errors (masked paths, codes, never values) are returned (C9). Publish is the maker-checker step:
// permission connectors.publish, If-Match compared after the row is locked, the validator re-run on the locked content, and the author
// of the version (the last saver, or the importer) is always refused (C4, C5). Deprecate and archive are single-person (connectors.manage).

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Connectors;

/// <summary>Create, edit, import, export, publish, deprecate and archive connector definitions.</summary>
public interface IConnectorDefinitionService
{
    /// <summary>Creates a definition with its first Draft (a starter manifest when none is given). Needs connectors.manage.</summary>
    Task<DefinitionCreated> CreateAsync(NewDefinition definition, string? manifestJson, CancellationToken cancellationToken);

    /// <summary>Lists the tenant's definitions. Needs agents.view; archived ones also need connectors.manage.</summary>
    Task<IReadOnlyList<DefinitionSummary>> ListAsync(bool includeArchived, CancellationToken cancellationToken);

    /// <summary>Reads one definition with its versions. Needs agents.view. Missing and foreign are the same not-found.</summary>
    Task<DefinitionDetail> GetAsync(Guid definitionId, CancellationToken cancellationToken);

    /// <summary>Reads one version with its manifest. Needs agents.view.</summary>
    Task<DefinitionVersionRecord> GetVersionAsync(Guid definitionVersionId, CancellationToken cancellationToken);

    /// <summary>Saves the manifest as the definition's one Draft (creating the next version after a published one). Needs connectors.manage.</summary>
    Task<Guid> SaveDraftAsync(Guid definitionId, string manifestJson, CancellationToken cancellationToken);

    /// <summary>Publishes a draft. Needs connectors.publish, an If-Match token, and a caller who is not the author.</summary>
    Task PublishAsync(Guid definitionVersionId, string? expectedRowVersion, CancellationToken cancellationToken);

    /// <summary>Moves a Published version to Deprecated. Needs connectors.manage.</summary>
    Task DeprecateAsync(Guid definitionVersionId, CancellationToken cancellationToken);

    /// <summary>Kill switch: archives the definition and all its versions. Needs connectors.manage.</summary>
    Task ArchiveAsync(Guid definitionId, CancellationToken cancellationToken);

    /// <summary>Kill switch: archives one version. Needs connectors.manage.</summary>
    Task ArchiveVersionAsync(Guid definitionVersionId, CancellationToken cancellationToken);

    /// <summary>Returns the stored manifest JSON of one version. Needs agents.view.</summary>
    Task<string> ExportAsync(Guid definitionVersionId, CancellationToken cancellationToken);

    /// <summary>Imports an OpenAPI 3 document (JSON or YAML) as a Draft. Needs connectors.manage.</summary>
    Task<ConnectorImportResult> ImportOpenApiAsync(string content, ImportTarget target, CancellationToken cancellationToken);

    /// <summary>Imports a Postman collection v2.1 as a Draft. Needs connectors.manage.</summary>
    Task<ConnectorImportResult> ImportPostmanAsync(string content, ImportTarget target, CancellationToken cancellationToken);

    /// <summary>Imports a platform manifest (JSON) as a Draft; ids, tenant, status and authors in the file are ignored. Needs connectors.manage.</summary>
    Task<ConnectorImportResult> ImportManifestAsync(string content, ImportTarget target, CancellationToken cancellationToken);

    /// <summary>
    /// build-connection-wizard: parses and validates an OpenAPI, Postman or manifest file with the same importer and limits as the imports above and returns the proposal, storing NOTHING
    /// (no definition, no version). Needs connectors.manage.
    /// </summary>
    Task<ConnectorImportPreview> PreviewImportAsync(string format, string content, CancellationToken cancellationToken);
}

/// <summary>Implements <see cref="IConnectorDefinitionService"/> over the store, the shared validator and the importers.</summary>
public sealed class ConnectorDefinitionService : IConnectorDefinitionService
{
    private static readonly Regex KeyPattern = new("^[a-z][a-z0-9_.-]{1,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Top-level properties of an imported manifest file that are identity or lifecycle data and are dropped (C1, D12).</summary>
    private static readonly string[] IdentityProperties =
    {
        "tenantId", "definitionId", "definitionVersionId", "id", "key", "status", "authoredBy", "authoredAt", "publishedBy", "publishedAt",
        "createdBy", "createdAt", "statusChangedBy", "statusChangedAt", "rowVersion", "manifestSha256", "versionNumber",
    };

    private readonly IConnectorDefinitionStore _store;
    private readonly IRegisteredEngineSource _engines;
    private readonly EngineManifestValidator _validator;
    private readonly ImportRateLimiter? _importLimiter;
    private readonly IConnectorImporter _importer;
    private readonly CatalogCallerGuard _guard;
    private readonly ILogger<ConnectorDefinitionService> _logger;
    private readonly IApprovalPolicy? _approvals;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persistence.</param>
    /// <param name="engines">The registered engines (C7).</param>
    /// <param name="validator">The shared manifest validator.</param>
    /// <param name="importer">The offline OpenAPI and Postman parsers.</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="logger">Audit log (ids only, C17).</param>
    /// <param name="importLimiter">The per-user limit on file imports (WA-F11); null applies none (tests and hosts that do not compose it).</param>
    /// <param name="approvals">The one approval policy (build-simple-approvals); null keeps the strict rule: a second person is required.</param>
    public ConnectorDefinitionService(
        IConnectorDefinitionStore store, IRegisteredEngineSource engines, EngineManifestValidator validator, IConnectorImporter importer,
        CatalogCallerGuard guard, ILogger<ConnectorDefinitionService> logger, ImportRateLimiter? importLimiter = null, IApprovalPolicy? approvals = null)
    {
        _approvals = approvals;
        _importLimiter = importLimiter;
        _store = store;
        _engines = engines;
        _validator = validator;
        _importer = importer;
        _guard = guard;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage; tenant and user come from the caller.
    /// 2. Check the identity fields (key pattern, lengths, icon from the fixed list).
    /// 3. Use the given manifest or a starter one; validate it (engine and provider registered and equal to the definition's, all rules).
    /// 4. Insert the definition and its Draft in one transaction; a taken key is a conflict.
    /// </remarks>
    public async Task<DefinitionCreated> CreateAsync(NewDefinition definition, string? manifestJson, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        CheckIdentity(definition);
        var manifest = string.IsNullOrWhiteSpace(manifestJson) ? StarterManifest(definition) : manifestJson;
        await ValidateOrThrowAsync(manifest, definition.Engine, definition.Provider, cancellationToken).ConfigureAwait(false);
        var created = await _store.InsertAsync(tenantId, userId, definition, manifest, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connectors: definition {DefinitionId} created by {UserId} in tenant {TenantId}.", created.DefinitionId, userId, tenantId);
        return created;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DefinitionSummary>> ListAsync(bool includeArchived, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        if (includeArchived)
        {
            await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        }

        return await _store.ListAsync(tenantId, includeArchived, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<DefinitionDetail> GetAsync(Guid definitionId, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        return await _store.FindAsync(tenantId, definitionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
    }

    /// <inheritdoc />
    public async Task<DefinitionVersionRecord> GetVersionAsync(Guid definitionVersionId, CancellationToken cancellationToken)
    {
        var (tenantId, _) = await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        return await _store.FindVersionAsync(tenantId, definitionVersionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage. The definition must exist in the caller's tenant (same not-found otherwise).
    /// 2. Validate the manifest against the registry and the definition's own engine and provider; refuse with masked paths.
    /// 3. The store updates the one Draft (the caller becomes its author) or inserts the next version number as a Draft.
    /// </remarks>
    public async Task<Guid> SaveDraftAsync(Guid definitionId, string manifestJson, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var detail = await _store.FindAsync(tenantId, definitionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        RefuseOwned(detail.Definition);
        await ValidateOrThrowAsync(manifestJson, detail.Definition.Engine, detail.Definition.Provider, cancellationToken).ConfigureAwait(false);
        var versionId = await _store.SaveDraftAsync(tenantId, definitionId, userId, manifestJson, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connectors: draft {DefinitionVersionId} of definition {DefinitionId} saved by {UserId} in tenant {TenantId}.", versionId, definitionId, userId, tenantId);
        return versionId;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.publish; parse If-Match (missing 428, malformed 400).
    /// 2. The store locks the version (UPDLOCK), compares the token (stale 409, nothing changed) and calls back with the locked row.
    /// 3. In the callback: refuse an owned definition (409 USE_CONNECTION_APPROVAL), re-run the full validator on the locked content, then refuse the author (maker-checker, 403 MAKER_CHECKER).
    /// 4. The store sets Published, PublishedBy, PublishedAt and the SHA-256 of the manifest; the SQL trigger repeats the author rule.
    /// </remarks>
    public async Task PublishAsync(Guid definitionVersionId, string? expectedRowVersion, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsPublish).ConfigureAwait(false);
        var expected = RowVersionToken.Parse(expectedRowVersion);
        var engines = await _engines.GetAsync(cancellationToken).ConfigureAwait(false);
        var requireSecondPerson = await _approvals.RequireSecondPersonOrStrictAsync(tenantId, cancellationToken).ConfigureAwait(false);
        try
        {
            await _store.PublishAsync(tenantId, definitionVersionId, userId, expected, version =>
            {
                if (version.DefinitionArchived)
                {
                    throw new AgentCatalogConflictException("The definition is archived.");
                }

                // build-connection-wizard (5.5 point 7): the version of a definition the wizard generated is published ONLY by the approval of its connection.
                if (version.OwnerConnectionId is not null)
                {
                    throw new AgentCatalogConflictException("USE_CONNECTION_APPROVAL", "This definition belongs to a connection: its version is published when a second person approves the connection.");
                }

                var result = _validator.Validate(version.ManifestJson, engines, version.Engine, version.Provider);
                if (!result.IsValid)
                {
                    throw Invalid(result.Errors);
                }

                // The one approval rule (build-simple-approvals): the author is refused only while the tenant requires a second person.
                if (_approvals.JudgeOrStrict(requireSecondPerson, userId, new[] { version.AuthoredBy }) == ApprovalVerdict.Refused)
                {
                    throw new ConnectorMakerCheckerException("The author of this version cannot publish it: a different person with connectors.publish must review and publish it.");
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (ConnectorMakerCheckerException)
        {
            _logger.LogWarning("Connectors: maker-checker refused publish of definition version {DefinitionVersionId} by {UserId} in tenant {TenantId}.", definitionVersionId, userId, tenantId);
            throw;
        }

        _logger.LogInformation("Connectors: definition version {DefinitionVersionId} published by {UserId} in tenant {TenantId}.", definitionVersionId, userId, tenantId);
    }

    /// <inheritdoc />
    public async Task DeprecateAsync(Guid definitionVersionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        await _store.DeprecateAsync(tenantId, definitionVersionId, userId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connectors: definition version {DefinitionVersionId} deprecated by {UserId} in tenant {TenantId}.", definitionVersionId, userId, tenantId);
    }

    /// <inheritdoc />
    public async Task ArchiveAsync(Guid definitionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        await _store.ArchiveDefinitionAsync(tenantId, definitionId, userId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connectors: definition {DefinitionId} archived by {UserId} in tenant {TenantId}.", definitionId, userId, tenantId);
    }

    /// <inheritdoc />
    public async Task ArchiveVersionAsync(Guid definitionVersionId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        await _store.ArchiveVersionAsync(tenantId, definitionVersionId, userId, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Connectors: definition version {DefinitionVersionId} archived by {UserId} in tenant {TenantId}.", definitionVersionId, userId, tenantId);
    }

    /// <inheritdoc />
    public async Task<string> ExportAsync(Guid definitionVersionId, CancellationToken cancellationToken) =>
        (await GetVersionAsync(definitionVersionId, cancellationToken).ConfigureAwait(false)).ManifestJson;

    /// <inheritdoc />
    public Task<ConnectorImportResult> ImportOpenApiAsync(string content, ImportTarget target, CancellationToken cancellationToken) =>
        ImportAsync(content, target, _importer.FromOpenApi, cancellationToken);

    /// <inheritdoc />
    public Task<ConnectorImportResult> ImportPostmanAsync(string content, ImportTarget target, CancellationToken cancellationToken) =>
        ImportAsync(content, target, _importer.FromPostman, cancellationToken);

    /// <inheritdoc />
    public Task<ConnectorImportResult> ImportManifestAsync(string content, ImportTarget target, CancellationToken cancellationToken) =>
        ImportAsync(content, target, FromManifestFile, cancellationToken);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage; count the import against the caller's file-import limit (429 IMPORT_RATE_LIMITED, WA-F11); the format is openapi, postman or manifest (400 IMPORT_FORMAT_INVALID); refuse content above 2 MiB of text (400 IMPORT_TOO_LARGE).
    /// 2. Convert with the same offline parser an import uses (refusals become 400 with the parser's code).
    /// 3. Validate the converted manifest with the shared validator as a NEW definition would be (a failing proposal is refused with its masked errors).
    /// 4. Return the manifest, the connection hint, the skipped operations and the warnings. Nothing is written: no definition, no version, no job.
    /// </remarks>
    public async Task<ConnectorImportPreview> PreviewImportAsync(string format, string content, CancellationToken cancellationToken)
    {
        var (previewTenant, previewUser) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        _importLimiter?.Hit(previewTenant, previewUser);
        Func<string, ImportConversion> convert = (format ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "openapi" => _importer.FromOpenApi,
            "postman" => _importer.FromPostman,
            "manifest" => FromManifestFile,
            _ => throw new AgentCatalogValidationException("IMPORT_FORMAT_INVALID", "The format must be openapi, postman or manifest."),
        };
        if (string.IsNullOrWhiteSpace(content) || content.Length > IConnectorImporter.MaxContentCharacters)
        {
            throw new AgentCatalogValidationException("IMPORT_TOO_LARGE", "The import content must be present and at most 2 MiB.");
        }

        ImportConversion conversion;
        try
        {
            conversion = convert(content);
        }
        catch (ImportRefusedException ex)
        {
            throw new AgentCatalogValidationException(ex.Code, ex.Message);
        }

        await ValidateOrThrowAsync(conversion.ManifestJson, null, null, cancellationToken).ConfigureAwait(false);
        return new ConnectorImportPreview(
            conversion.ManifestJson, new ConnectionHint(conversion.ServerUrl, conversion.AuthType), conversion.Skipped.Select(s => new ImportSkipped(s.Name, s.Reason)).ToList(), conversion.Warnings);
    }

    /// <summary>Runs one import end to end: parse offline, validate, then save a Draft whose author is the importer.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage; count the import against the caller's file-import limit (429 IMPORT_RATE_LIMITED, WA-F11); refuse content above 2 MiB of text.
    /// 2. A target definition is looked up and a definition the wizard OWNS is refused before anything is parsed (409 USE_CONNECTION_WIZARD, WA-F01).
    /// 3. Convert with the offline parser (refusals become 400 with the parser's code); validate the converted manifest with the shared validator; a failing draft is not saved and its errors are returned.
    /// 4. Save into the existing definition (engine and provider must match) or create a new one (key required); the importer becomes the author.
    /// </remarks>
    private async Task<ConnectorImportResult> ImportAsync(string content, ImportTarget target, Func<string, ImportConversion> convert, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        _importLimiter?.Hit(tenantId, userId);
        if (string.IsNullOrWhiteSpace(content) || content.Length > IConnectorImporter.MaxContentCharacters)
        {
            throw new AgentCatalogValidationException("IMPORT_TOO_LARGE", "The import content must be present and at most 2 MiB.");
        }

        DefinitionSummary? existing = null;
        if (target.DefinitionId is { } definitionId)
        {
            existing = (await _store.FindAsync(tenantId, definitionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException()).Definition;
            RefuseOwned(existing);
        }

        ImportConversion conversion;
        try
        {
            conversion = convert(content);
        }
        catch (ImportRefusedException ex)
        {
            throw new AgentCatalogValidationException(ex.Code, ex.Message);
        }

        await ValidateOrThrowAsync(conversion.ManifestJson, existing?.Engine, existing?.Provider, cancellationToken).ConfigureAwait(false);

        Guid resultDefinitionId;
        Guid versionId;
        if (existing is not null)
        {
            resultDefinitionId = existing.DefinitionId;
            versionId = await _store.SaveDraftAsync(tenantId, existing.DefinitionId, userId, conversion.ManifestJson, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            using var doc = JsonDocument.Parse(conversion.ManifestJson);
            var display = doc.RootElement.GetProperty("display");
            var fresh = new NewDefinition(
                target.Key ?? string.Empty,
                doc.RootElement.GetProperty("engine").GetString()!,
                doc.RootElement.GetProperty("provider").GetString()!,
                string.IsNullOrWhiteSpace(target.DisplayName) ? (display.GetProperty("name").GetString() ?? string.Empty) : target.DisplayName,
                target.Description ?? (display.TryGetProperty("description", out var d) ? d.GetString() ?? string.Empty : string.Empty),
                string.IsNullOrWhiteSpace(target.IconKey) ? (display.TryGetProperty("iconKey", out var i) ? i.GetString() ?? "generic" : "generic") : target.IconKey);
            CheckIdentity(fresh);
            var created = await _store.InsertAsync(tenantId, userId, fresh, conversion.ManifestJson, cancellationToken).ConfigureAwait(false);
            resultDefinitionId = created.DefinitionId;
            versionId = created.DefinitionVersionId;
        }

        var version = await _store.FindVersionAsync(tenantId, versionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        _logger.LogInformation(
            "Connectors: import saved draft {DefinitionVersionId} of definition {DefinitionId} by {UserId} in tenant {TenantId} ({Skipped} operations skipped).",
            versionId, resultDefinitionId, userId, tenantId, conversion.Skipped.Count);
        return new ConnectorImportResult(
            resultDefinitionId, versionId, version.RowVersion, new ConnectionHint(conversion.ServerUrl, conversion.AuthType),
            conversion.Skipped.Select(s => new ImportSkipped(s.Name, s.Reason)).ToList(), conversion.Warnings);
    }

    /// <summary>Refuses a legacy draft write into a definition the connection wizard owns (WA-F01): the wizard save is the only writer of an owned definition's Draft.</summary>
    /// <param name="definition">The definition the legacy route targets.</param>
    /// <remarks>
    /// Steps:
    /// 1. A definition with an owner connection is generated by the wizard and approved together with its connection, so a legacy save, file import or import-by-URL accept into it would
    ///    let an author later approve their own content.
    /// 2. Throw 409 USE_CONNECTION_WIZARD with fixed text; nothing is written.
    /// </remarks>
    private static void RefuseOwned(DefinitionSummary definition)
    {
        if (definition.OwnerConnectionId is not null)
        {
            throw new AgentCatalogConflictException("USE_CONNECTION_WIZARD", "This definition belongs to a connection: change it in the connection wizard, not through the definition routes.");
        }
    }

    /// <summary>Reads a platform manifest file for import: JSON only, identity and lifecycle properties dropped (C1, D12).</summary>
    /// <param name="content">The file text.</param>
    /// <returns>The conversion carrying the cleaned manifest.</returns>
    private static ImportConversion FromManifestFile(string content)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            throw new ImportRefusedException("MANIFEST_NOT_JSON", "The manifest file is not valid JSON.");
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new ImportRefusedException("MANIFEST_NOT_OBJECT", "The manifest file must be a JSON object.");
            }

            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                foreach (var property in document.RootElement.EnumerateObject().Where(p => !IdentityProperties.Contains(p.Name, StringComparer.OrdinalIgnoreCase)))
                {
                    property.WriteTo(writer);
                }

                writer.WriteEndObject();
            }

            return new ImportConversion(Encoding.UTF8.GetString(stream.ToArray()), null, null, null, Array.Empty<(string, string)>(), Array.Empty<string>());
        }
    }

    /// <summary>Validates a manifest with the shared validator and throws a coded validation exception on any error.</summary>
    private async Task ValidateOrThrowAsync(string manifestJson, string? engine, string? provider, CancellationToken cancellationToken)
    {
        var engines = await _engines.GetAsync(cancellationToken).ConfigureAwait(false);
        var result = _validator.Validate(manifestJson, engines, engine, provider);
        if (!result.IsValid)
        {
            throw Invalid(result.Errors);
        }
    }

    /// <summary>Builds the coded exception for a failed validation (masked paths only).</summary>
    private static AgentCatalogValidationException Invalid(IReadOnlyList<ManifestError> errors) =>
        new("MANIFEST_INVALID", errors.Take(100).Select(e => new ValidationDetail(e.Code, e.Path, e.Message)).ToList());

    /// <summary>Checks the identity fields of a new definition.</summary>
    private static void CheckIdentity(NewDefinition d)
    {
        var details = new List<ValidationDetail>();
        if (!KeyPattern.IsMatch(d.Key ?? string.Empty))
        {
            details.Add(new ValidationDetail("KEY_INVALID", "$.key", "The key must match ^[a-z][a-z0-9_.-]{1,63}$."));
        }

        if (string.IsNullOrWhiteSpace(d.DisplayName) || d.DisplayName.Length > 200)
        {
            details.Add(new ValidationDetail("DISPLAY_NAME_INVALID", "$.displayName", "The display name must be 1 to 200 characters."));
        }

        if ((d.Description ?? string.Empty).Length > ConnectorLimits.MaxDescription)
        {
            details.Add(new ValidationDetail("DESCRIPTION_INVALID", "$.description", "The description must be at most 2,000 characters."));
        }

        if (!ConnectorLimits.IconKeys.Contains(d.IconKey ?? string.Empty))
        {
            details.Add(new ValidationDetail("ICON_KEY_INVALID", "$.iconKey", "The icon key must be one of the fixed icon keys."));
        }

        if (details.Count > 0)
        {
            throw new AgentCatalogValidationException("DEFINITION_INVALID", details);
        }
    }

    /// <summary>A valid starter manifest for a definition created without one (one example GET operation to edit).</summary>
    private static string StarterManifest(NewDefinition d) => JsonSerializer.Serialize(new
    {
        manifestVersion = 1,
        engine = d.Engine,
        provider = d.Provider,
        version = "1.0.0",
        display = new { name = d.DisplayName, description = d.Description ?? string.Empty, iconKey = d.IconKey },
        auth = new { type = "none" },
        operations = new[]
        {
            new
            {
                key = "get_items",
                displayName = "Get items",
                category = "General",
                description = "Replace this example with the operations of the API.",
                http = new { method = "GET", path = "/items", recordsPath = string.Empty },
            },
        },
    });

    /// <summary>The SHA-256 of a manifest as lower-case hex (what the store writes at publish).</summary>
    /// <param name="manifestJson">The manifest text.</param>
    /// <returns>64 hex characters.</returns>
    public static string Sha256Hex(string manifestJson) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifestJson))).ToLowerInvariant();
}
