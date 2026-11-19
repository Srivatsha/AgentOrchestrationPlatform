// File: ConnectionWizardService.cs
// IConnectionWizardService: the wizard's authoring side (build-connection-wizard deliverable 2, threat model connection-wizard.md section 5.5 points 1 and 2, control W17).
// One "Add connection" save creates or updates, in ONE SQL transaction, the connection's OWNED definition (generated behind the scenes from the Discover choices), its Draft version
// and the connection's Draft revision. It uses the existing framework model: the type's registration builds the manifest, the shared ConnectorManifestValidator checks it (engines
// registered, read-only, path rules, secret rules), the shared revision rules check the content (base URL, parameters, credential pair, cap), and nothing is published or activated
// here: that is the ONE approval of ConnectionApprovalService (maker-checker, a second person with connectors.publish who is neither a contributor nor the submitter).
// Tenant and user come only from the validated caller (C1). A legacy definition (not owned by the connection) is never edited from here (409 DEFINITION_NOT_OWNED, decided in the
// store under the connection lock). A type whose engine is not registered cannot be saved (400 CONNECTION_TYPE_NOT_AVAILABLE).

using System.Security.Cryptography;
using System.Text;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>The connection wizard's list of types and its transactional save.</summary>
public interface IConnectionWizardService
{
    /// <summary>Lists the cards of the Type step (available and coming soon), with each available type's form, test and discover declaration. Needs agents.view.</summary>
    Task<IReadOnlyList<ConnectionTypeCard>> ListTypesAsync(CancellationToken cancellationToken);

    /// <summary>Creates or updates the owned definition, its Draft version and the Draft revision in one transaction. Needs connectors.manage.</summary>
    Task<WizardSaveResult> SaveDraftAsync(WizardSaveRequest request, CancellationToken cancellationToken);
}

/// <summary>Implements <see cref="IConnectionWizardService"/>.</summary>
public sealed class ConnectionWizardService : IConnectionWizardService
{
    private readonly IConnectionWizardStore _store;
    private readonly IConnectionStore _connections;
    private readonly IRegisteredEngineSource _engines;
    private readonly ConnectorManifestValidator _validator;
    private readonly ConnectionTypeCatalog _types;
    private readonly ConnectionContentChecker _checker;
    private readonly CatalogCallerGuard _guard;
    private readonly ILogger<ConnectionWizardService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The transactional save.</param>
    /// <param name="connections">Reads the platform's credential scope catalogue.</param>
    /// <param name="engines">The registered engines (C7).</param>
    /// <param name="validator">The shared manifest validator.</param>
    /// <param name="types">The registered connection types.</param>
    /// <param name="baseUrlPolicy">The platform's base URL policy (C21).</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="logger">Audit log (ids only, C17).</param>
    public ConnectionWizardService(
        IConnectionWizardStore store, IConnectionStore connections, IRegisteredEngineSource engines, ConnectorManifestValidator validator, ConnectionTypeCatalog types,
        BaseUrlPolicy baseUrlPolicy, CatalogCallerGuard guard, ILogger<ConnectionWizardService> logger)
    {
        _store = store;
        _connections = connections;
        _engines = engines;
        _validator = validator;
        _types = types;
        _checker = new ConnectionContentChecker(baseUrlPolicy);
        _guard = guard;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ConnectionTypeCard>> ListTypesAsync(CancellationToken cancellationToken)
    {
        await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        return _types.List();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Require connectors.manage; tenant and user come from the caller. Check the name and description.
    /// 2. The type must be registered (400 CONNECTION_TYPE_NOT_AVAILABLE for "coming soon" or unknown types).
    /// 3. Use the explicit manifest or have the type's registration build one from the chosen operations; validate it with the shared validator for the type's engine and provider
    ///    (400 MANIFEST_INVALID with masked paths).
    /// 4. Normalise and validate the revision content against the manifest's connection-parameters schema and the credential scope catalogue (400 CONNECTION_INVALID).
    /// 5. The store saves definition, version and revision in one transaction (create: a generated definition key; update: the definition must be owned by this connection).
    /// </remarks>
    public async Task<WizardSaveResult> SaveDraftAsync(WizardSaveRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        CheckName(request.Name, request.Description);

        var registration = _types.Find(request.TypeKey)
            ?? throw new AgentCatalogValidationException("CONNECTION_TYPE_NOT_AVAILABLE", "That connection type is not available yet; choose one that is not marked 'coming soon'.");
        var descriptor = registration.Descriptor;

        var manifest = string.IsNullOrWhiteSpace(request.ManifestJson)
            ? registration.BuildManifest(new ConnectionManifestInput(request.Name.Trim(), request.Description, request.Auth, request.Operations ?? Array.Empty<WizardOperation>()))
            : request.ManifestJson;
        var registered = await _engines.GetAsync(cancellationToken).ConfigureAwait(false);
        var result = _validator.Validate(manifest, registered, descriptor.Engine, descriptor.Provider);
        if (!result.IsValid)
        {
            throw new AgentCatalogValidationException("MANIFEST_INVALID", result.Errors.Take(100).Select(e => new ValidationDetail(e.Code, e.Path, e.Message)).ToList());
        }

        var target = string.IsNullOrWhiteSpace(request.CredentialScopeName) ? null : (string.IsNullOrWhiteSpace(request.CredentialTargetType) ? CredentialPointerRule.HttpApiTargetType : request.CredentialTargetType.Trim());
        var content = new ConnectionRevisionContent(
            (request.BaseUrl ?? string.Empty).Trim(),
            string.IsNullOrWhiteSpace(request.ParametersJson) ? "{}" : request.ParametersJson,
            target,
            string.IsNullOrWhiteSpace(request.CredentialScopeName) ? null : request.CredentialScopeName.Trim(),
            request.MaxRecordsPerCall ?? ConnectorLimits.MaxRecordsPerCall);
        var scopeAllowed = content.CredentialScopeName is null || content.CredentialTargetType is null
            || await _connections.IsScopeAllowedAsync(content.CredentialTargetType, content.CredentialScopeName, cancellationToken).ConfigureAwait(false);
        var problems = _checker.Check(manifest, content, scopeAllowed);
        if (problems.Count > 0)
        {
            throw new AgentCatalogValidationException("CONNECTION_INVALID", problems);
        }

        var name = request.Name.Trim();
        var newDefinition = request.ConnectionId is null
            ? new NewDefinition(DefinitionKey(name), descriptor.Engine, descriptor.Provider, name, request.Description ?? string.Empty, "http")
            : null;
        var saved = await _store.SaveDraftAsync(
            tenantId, userId, new WizardSaveCommand(request.ConnectionId, name, request.Description ?? string.Empty, newDefinition, descriptor.Engine, descriptor.Provider, manifest, content), cancellationToken).ConfigureAwait(false);
        _logger.LogInformation(
            "Connection wizard: {Action} connection {ConnectionId} (revision {RevisionId}, definition {DefinitionId}) by {UserId} in tenant {TenantId}.",
            saved.Created ? "created" : "saved", saved.ConnectionId, saved.RevisionId, saved.DefinitionId, userId, tenantId);
        return saved;
    }

    /// <summary>The generated definition key: wiz-, a slug of the name and eight random hex characters (unique per tenant by construction; it matches ^[a-z][a-z0-9_.-]{1,63}$).</summary>
    private static string DefinitionKey(string name)
    {
        var slug = new StringBuilder();
        foreach (var c in name.ToLowerInvariant())
        {
            if (slug.Length >= 40)
            {
                break;
            }

            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                slug.Append(c);
            }
            else if (slug.Length > 0 && slug[^1] != '-')
            {
                slug.Append('-');
            }
        }

        var suffix = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
        return "wiz-" + slug.ToString().Trim('-') + (slug.Length > 0 ? "-" : string.Empty) + suffix;
    }

    /// <summary>Checks a connection's name and description.</summary>
    private static void CheckName(string? name, string? description)
    {
        var details = new List<ValidationDetail>();
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 200)
        {
            details.Add(new ValidationDetail("NAME_INVALID", "$.name", "The name must be 1 to 200 characters."));
        }

        if ((description ?? string.Empty).Length > ConnectorLimits.MaxDescription)
        {
            details.Add(new ValidationDetail("DESCRIPTION_INVALID", "$.description", "The description must be at most 2,000 characters."));
        }

        if (details.Count > 0)
        {
            throw new AgentCatalogValidationException("CONNECTION_INVALID", details);
        }
    }
}
