// File: ConnectionWizardService.cs
// IConnectionWizardService: the wizard's authoring side (build-connection-wizard deliverable 2, threat model connection-wizard.md section 5.5 points 1 and 2, control W17).
// One "Add connection" save creates or updates, in ONE SQL transaction, the connection's OWNED definition (generated behind the scenes from the Discover choices), its Draft version
// and the connection's Draft revision. It uses the existing framework model: the type's registration builds the manifest, the shared ConnectorManifestValidator checks it (engines
// registered, read-only, path rules, secret rules), the shared revision rules check the content (base URL, parameters, credential pair, cap), and nothing is published or activated
// here: that is the ONE approval of ConnectionApprovalService (maker-checker, a second person with connectors.publish who is neither a contributor nor the submitter).
// Tenant and user come only from the validated caller (C1). A legacy definition (not owned by the connection) is never edited from here (409 DEFINITION_NOT_OWNED, decided in the
// store under the connection lock). A type whose engine is not registered cannot be saved (400 CONNECTION_TYPE_NOT_AVAILABLE).
// Mailbox (build-email-intake): the details (protocol, server, port, security, Graph mailbox) are checked with the shared mailbox rules and written with the Draft revision in
// the same transaction; the chosen protocol is the definition's provider and must be one a Runner registered (graph only when the Runner enables it); the manifest declares
// no operations; the revision has no base URL or parameters and its credential target type is Mailbox.
// Browser (build-browser-connection-wizard): the typed details become the base URL (the start URL) and exactly the five declared parameters; the manifest is the fixed Browser
// manifest (auth none, no operations); the credential target type is Browser when a login is picked. There is no Discover step.

using System.Security.Cryptography;
using System.Text;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.CredentialHosts.Domain;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Domain;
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
    private readonly EngineManifestValidator _validator;
    private readonly ConnectionTypeCatalog _types;
    private readonly ConnectionContentChecker _checker;
    private readonly CatalogCallerGuard _guard;
    private readonly ILogger<ConnectionWizardService> _logger;
    private readonly RelationalDetailsChecker? _relationalChecker;
    private readonly IRelationalJobStore? _relationalJobs;
    private readonly ICredentialHostPolicy? _hostPolicy;

    /// <summary>Creates the service.</summary>
    /// <param name="store">The transactional save.</param>
    /// <param name="connections">Reads the platform's credential scope catalogue.</param>
    /// <param name="engines">The registered engines (C7).</param>
    /// <param name="validator">The shared manifest validator.</param>
    /// <param name="types">The registered connection types.</param>
    /// <param name="baseUrlPolicy">The platform's base URL policy (C21).</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="logger">Audit log (ids only, C17).</param>
    /// <param name="relationalChecker">The relational details rules (SQL Server); null on a host that composes no relational support (a SQL Server save is then refused).</param>
    /// <param name="relationalJobs">Reads the proposal of a completed Discover job (SQL Server); null refuses a save that names one.</param>
    /// <param name="hostPolicy">The shared destination binding rule, used only to tell the Console whether the saved Draft's credential is already approved for its destination; null reports false.</param>
    public ConnectionWizardService(
        IConnectionWizardStore store, IConnectionStore connections, IRegisteredEngineSource engines, EngineManifestValidator validator, ConnectionTypeCatalog types,
        BaseUrlPolicy baseUrlPolicy, CatalogCallerGuard guard, ILogger<ConnectionWizardService> logger,
        RelationalDetailsChecker? relationalChecker = null, IRelationalJobStore? relationalJobs = null, ICredentialHostPolicy? hostPolicy = null)
    {
        _hostPolicy = hostPolicy;
        _relationalChecker = relationalChecker;
        _relationalJobs = relationalJobs;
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
    /// <remarks>
    /// Steps: agents.view; list the cards; a type whose registration RequiresRegisteredEngine (SQL Server) is "comingSoon" until its engine and provider are in the platform's registered engines.
    /// </remarks>
    public async Task<IReadOnlyList<ConnectionTypeCard>> ListTypesAsync(CancellationToken cancellationToken)
    {
        await _guard.RequireAsync(CatalogCallerGuard.AgentsView).ConfigureAwait(false);
        var registered = await _engines.GetAsync(cancellationToken).ConfigureAwait(false);
        return _types.List().Select(card =>
            card.Status == "available" && _types.Find(card.TypeKey) is { RequiresRegisteredEngine: true } && !EngineRegistered(registered, card.Engine, card.Provider)
                ? new ConnectionTypeCard(card.TypeKey, card.DisplayName, card.Group, card.IconKey, "comingSoon", null, null, null, null, Array.Empty<ConnectionDiscoverOption>())
                : card).ToList();
    }

    /// <summary>Gets whether the engine and provider are in the platform's registered engines.</summary>
    private static bool EngineRegistered(RegisteredEngines registered, string? engine, string? provider) =>
        engine is not null && provider is not null && registered.ProvidersByEngine.TryGetValue(engine, out var providers) && providers.Contains(provider);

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
        var registered = await _engines.GetAsync(cancellationToken).ConfigureAwait(false);
        var relational = string.Equals(descriptor.Engine, RelationalConstants.EngineType, StringComparison.Ordinal);
        var mailbox = string.Equals(descriptor.Engine, MailboxConnectionTypeRegistration.EngineType, StringComparison.Ordinal);
        if (registration.RequiresRegisteredEngine && !EngineRegistered(registered, descriptor.Engine, descriptor.Provider))
        {
            throw new AgentCatalogValidationException("CONNECTION_TYPE_NOT_AVAILABLE", "That connection type is not available yet; choose one that is not marked 'coming soon'.");
        }

        RelationalDetailsRecord? relationalDetails = null;
        string? proposal = null;
        IReadOnlyList<string>? selected = null;
        if (relational)
        {
            // build-connection-wizard part B (W38, W39): the details are typed and policy-checked here (the Platform API never connects); a Discover tick generates the manifest from that job's proposal.
            if (_relationalChecker is null)
            {
                throw new AgentCatalogValidationException("CONNECTION_TYPE_NOT_AVAILABLE", "That connection type is not available yet; choose one that is not marked 'coming soon'.");
            }

            var (checkedDetails, detailProblems) = _relationalChecker.Check(request.Relational);
            if (checkedDetails is null)
            {
                throw new AgentCatalogValidationException("CONNECTION_INVALID", detailProblems);
            }

            relationalDetails = checkedDetails;
            if (request.DiscoverySelection is { } selection)
            {
                proposal = await ReadProposalAsync(tenantId, request.ConnectionId, selection, cancellationToken).ConfigureAwait(false);
                selected = selection.Keys;
            }
        }

        MailboxDetailsRecord? mailboxDetails = null;
        var provider = descriptor.Provider;
        if (mailbox)
        {
            // build-email-intake: typed details (shape here; the Runner applies the fixed protections and both the Runner and the Broker bind the login to this revision's server and port). The protocol is the provider.
            var (checkedMailbox, mailboxProblems) = MailboxDetailsChecker.Check(request.Mailbox);
            if (checkedMailbox is null)
            {
                throw new AgentCatalogValidationException("CONNECTION_INVALID", mailboxProblems);
            }

            if (!EngineRegistered(registered, descriptor.Engine, checkedMailbox.Protocol))
            {
                throw new AgentCatalogValidationException(
                    "CONNECTION_INVALID", new List<ValidationDetail> { new("PROTOCOL_NOT_AVAILABLE", "$.mailbox.protocol", "That mailbox protocol is not enabled on this platform.") });
            }

            mailboxDetails = checkedMailbox;
            provider = checkedMailbox.Protocol;
        }

        var browser = string.Equals(descriptor.Engine, BrowserDefinitionRules.EngineType, StringComparison.Ordinal);
        string? browserBaseUrl = null;
        string? browserParameters = null;
        if (browser)
        {
            // build-browser-connection-wizard: the typed details become the revision's base URL (the start URL) and its five declared parameters; the rest of the request is ignored.
            var (startUrl, parametersJson, browserProblems) = BrowserDetailsChecker.Check(request.Browser);
            if (startUrl is null)
            {
                throw new AgentCatalogValidationException("CONNECTION_INVALID", browserProblems);
            }

            browserBaseUrl = startUrl;
            browserParameters = parametersJson;
        }

        var manifest = string.IsNullOrWhiteSpace(request.ManifestJson) || browser
            ? registration.BuildManifest(new ConnectionManifestInput(
                request.Name.Trim(), request.Description, request.Auth, request.Operations ?? Array.Empty<WizardOperation>(), proposal, selected, mailbox ? provider : null))
            : request.ManifestJson;
        var result = _validator.Validate(manifest, registered, descriptor.Engine, provider);
        if (!result.IsValid)
        {
            throw new AgentCatalogValidationException("MANIFEST_INVALID", result.Errors.Take(100).Select(e => new ValidationDetail(e.Code, e.Path, e.Message)).ToList());
        }

        var defaultTarget = browser ? BrowserDefinitionRules.CredentialTargetType : mailbox ? MailboxConnectionTypeRegistration.EngineType : relational ? RelationalConstants.EngineType : CredentialPointerRule.HttpApiTargetType;
        var target = string.IsNullOrWhiteSpace(request.CredentialScopeName) ? null : (string.IsNullOrWhiteSpace(request.CredentialTargetType) ? defaultTarget : request.CredentialTargetType.Trim());
        var content = new ConnectionRevisionContent(
            browser ? browserBaseUrl! : mailbox ? "mailbox:details" : relational ? "relational:details" : (request.BaseUrl ?? string.Empty).Trim(),
            browser ? browserParameters! : relational || mailbox || string.IsNullOrWhiteSpace(request.ParametersJson) ? "{}" : request.ParametersJson,
            target,
            string.IsNullOrWhiteSpace(request.CredentialScopeName) ? null : request.CredentialScopeName.Trim(),
            request.MaxRecordsPerCall ?? ConnectorLimits.MaxRecordsPerCall);
        var scopeAllowed = content.CredentialScopeName is null || content.CredentialTargetType is null
            || await _connections.IsScopeAllowedAsync(tenantId, content.CredentialTargetType, content.CredentialScopeName, cancellationToken).ConfigureAwait(false);
        var problems = _checker.Check(manifest, content, scopeAllowed, descriptor.Engine);
        if (problems.Count > 0)
        {
            throw new AgentCatalogValidationException("CONNECTION_INVALID", problems);
        }

        var name = request.Name.Trim();
        var newDefinition = request.ConnectionId is null
            ? new NewDefinition(DefinitionKey(name), descriptor.Engine, provider, name, request.Description ?? string.Empty, mailbox ? "mail" : "http")
            : null;
        var saved = await _store.SaveDraftAsync(
            tenantId, userId, new WizardSaveCommand(request.ConnectionId, name, request.Description ?? string.Empty, newDefinition, descriptor.Engine, provider, manifest, content, relationalDetails, mailboxDetails), cancellationToken).ConfigureAwait(false);
        _logger.LogInformation(
            "Connection wizard: {Action} connection {ConnectionId} (revision {RevisionId}, definition {DefinitionId}) by {UserId} in tenant {TenantId}.",
            saved.Created ? "created" : "saved", saved.ConnectionId, saved.RevisionId, saved.DefinitionId, userId, tenantId);
        var approved = await CredentialApprovedForDestinationAsync(tenantId, saved.RevisionId, content, relationalDetails, mailboxDetails, cancellationToken).ConfigureAwait(false);
        return saved with { CredentialApprovedForDestination = approved };
    }

    /// <summary>Asks the shared binding rule whether a Test or Discover of the just-saved Draft may use its credential without an early submission (Option 2: the scope is already approved for exactly this destination).</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="revisionId">The saved Draft revision.</param>
    /// <param name="content">The saved revision content (credential pair, base URL).</param>
    /// <param name="relational">The saved relational details, if any.</param>
    /// <param name="mailbox">The saved mailbox details, if any (a mailbox probe is not covered by Option 2, so it is reported false).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True only when the rule answers Allow through ApprovedDestination; false for no credential, no policy, an unnormalisable destination or any failure (advice only: the Broker and the Runner decide again).</returns>
    /// <remarks>Steps: no credential pair, no policy or a mailbox revision is false; derive the destination from the saved details (relational server and port, else the base URL); ask the policy with the ConnectionTest purpose; true only when the decision is the ApprovedDestination allow. A failure is logged by type and reported false.</remarks>
    private async Task<bool> CredentialApprovedForDestinationAsync(
        Guid tenantId, Guid revisionId, ConnectionRevisionContent content, RelationalDetailsRecord? relational, MailboxDetailsRecord? mailbox, CancellationToken cancellationToken)
    {
        if (_hostPolicy is null || mailbox is not null || content.CredentialTargetType is null || content.CredentialScopeName is null)
        {
            return false;
        }

        try
        {
            var host = relational is not null
                ? CredentialHostNormalizer.FromServer(relational.Server, relational.Port).Value
                : Uri.TryCreate(content.BaseUrl, UriKind.Absolute, out var uri) ? CredentialHostNormalizer.FromUrl(uri).Value : null;
            if (host is null)
            {
                return false;
            }

            var decision = await _hostPolicy.EvaluateAsync(
                new CredentialHostQuery(tenantId, content.CredentialTargetType, content.CredentialScopeName, host, CredentialRevisionState.Draft, CredentialHostPurpose.ConnectionTest, revisionId),
                cancellationToken).ConfigureAwait(false);
            return decision.MayDeliver && decision.ViaApprovedDestination;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Connection wizard: the approved-destination check of revision {RevisionId} failed ({FailureType}); reported as not approved.", revisionId, ex.GetType().Name);
            return false;
        }
    }

    /// <summary>Reads the proposal of the Discover job a save names: it must be a Completed introspection of THIS connection in the caller's tenant (the same refusal as a missing job otherwise).</summary>
    /// <remarks>Steps: a save that names a job needs an existing connection; read the job by tenant, connection and id; the kind must be Introspection and the status Completed; at least one key must be ticked.</remarks>
    private async Task<string> ReadProposalAsync(Guid tenantId, Guid? connectionId, RelationalDiscoverySelection selection, CancellationToken cancellationToken)
    {
        if (_relationalJobs is null || connectionId is null || selection.Keys.Count == 0)
        {
            throw new AgentCatalogValidationException("DISCOVERY_SELECTION_INVALID", "Choose at least one table or view from a finished Discover.");
        }

        var row = await _relationalJobs.ReadAsync(tenantId, connectionId.Value, selection.JobId, cancellationToken).ConfigureAwait(false);
        if (row is null || row.Kind != RelationalJobKinds.Introspection || row.Status != "Completed" || row.ProposalJson is null)
        {
            throw new AgentCatalogValidationException("DISCOVERY_SELECTION_INVALID", "Choose at least one table or view from a finished Discover.");
        }

        return row.ProposalJson;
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
