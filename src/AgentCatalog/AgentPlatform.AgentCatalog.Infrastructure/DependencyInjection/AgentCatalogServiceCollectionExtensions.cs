// File: AgentCatalogServiceCollectionExtensions.cs
// The composition-root entry point for the Agent Catalog (the only place Infrastructure is wired).
// NOT registered here, by design, because the host owns them: IPermissionChecker and IProjectValidator
// (bridged to the platform's canonical implementations in the Gateway) and ITenantContextAccessor (the
// Multi-Tenancy library). A host that forgets one fails at first resolution rather than skipping a check.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Infrastructure.Context;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Infrastructure.DependencyInjection;

/// <summary>Registers the Agent Catalog's services.</summary>
public static class AgentCatalogServiceCollectionExtensions
{
    /// <summary>Registers stores, services, the ambient caller accessor and the configured limits.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="connectionString">The catalog database connection string.</param>
    /// <param name="configuration">Source of the optional <c>AgentCatalog</c> section (model aliases and limits).</param>
    /// <returns>The same collection, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind AgentCatalogLimits from the "AgentCatalog" section (defaults apply to anything not configured).
    /// 2. Register the two SQL stores and the scoped caller accessor (also exposed as ICallerContextAccessor).
    /// 3. Register the guard, the validator, the four readers and writers under their spec interfaces, and the tenant tool-call
    ///    maximum store and service (amended 2026-11-12), which the agent writer reads on save and publish and the Runner reads per run.
    /// </remarks>
    public static IServiceCollection AddAgentCatalog(this IServiceCollection services, string connectionString, IConfiguration configuration)
    {
        var limits = new AgentCatalogLimits();
        var section = configuration.GetSection(AgentCatalogLimits.SectionName);
        section.Bind(limits);
        // The binder APPENDS configured array items to a property's default array; a configured alias list must REPLACE the default.
        if (section.GetSection(nameof(AgentCatalogLimits.ModelAliases)).Get<string[]>() is { Length: > 0 } aliases)
        {
            limits.ModelAliases = aliases;
        }
        services.AddSingleton(limits);
        // The JSON Schema validator behind the agent contract schemas (ADR 0002): one stateless BCL implementation.
        services.TryAddSingleton<AgentPlatform.AgentContracts.IJsonSchemaValidator>(AgentPlatform.AgentContracts.JsonSchemaValidator.Default);
        services.AddSingleton<CatalogValidation>();

        services.AddScoped<IAgentCatalogStore>(_ => new SqlAgentCatalogStore(connectionString));
        services.AddScoped<IToolCatalogStore>(_ => new SqlToolCatalogStore(connectionString));
        services.AddScoped<ITenantAgentSettingsStore>(_ => new SqlTenantAgentSettingsStore(connectionString));
        services.AddScoped<TenantAgentSettingsService>();
        services.AddScoped<ITenantAgentSettingsService>(sp => sp.GetRequiredService<TenantAgentSettingsService>());
        services.AddScoped<ITenantDelegationSettingsService>(sp => sp.GetRequiredService<TenantAgentSettingsService>());

        // build-agents-as-tools (migration 0086): agent kinds (data), the delegate pin graph reader, the pin rules, the picker and Agent Card reads, and the draft pin writer.
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Delegation.IAgentKindReader>(_ => new SqlAgentKindReader(connectionString));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Delegation.IDelegationGraphReader>(_ => new SqlDelegationGraphReader(connectionString));
        services.AddScoped<IDelegationValidator, DelegationValidator>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Delegation.IAgentDelegateCatalog, AgentDelegateCatalog>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Delegation.IAgentDelegateWriter, AgentDelegateWriter>();

        // build-simple-approvals: the tenant setting "Require a second person" (tenancy.TenantApprovalSettings), the one approval policy over it and the per-request self-approval note the host
        // reads to mark an audit record "self-approved". TryAdd, so a host that also registers the Workflow Registry shares one note per request.
        services.AddScoped<IApprovalSettingsStore>(_ => new SqlApprovalSettingsStore(connectionString));
        services.TryAddScoped<AgentPlatform.AgentCatalog.Domain.Rules.SelfApprovalNote>();
        services.AddScoped<IApprovalPolicy, ApprovalPolicy>();
        services.AddScoped<ITenantApprovalSettingsService, TenantApprovalSettingsService>();

        services.AddScoped<CallerContextAccessor>();
        services.AddScoped<ICallerContextAccessor>(sp => sp.GetRequiredService<CallerContextAccessor>());

        services.AddScoped<CatalogCallerGuard>();
        // build-capabilities-17a: capability declarations are judged by the service over the capability list in ref.CapabilityCodes/ref.CapabilityOperations (a cached singleton reader) and three more reads (connection facts in the caller's tenant, operation availability, the secure-text asset check registered below).
        services.TryAddSingleton<IConnectorAvailabilityReader>(_ => new SqlConnectorAvailabilityReader(connectionString));
        services.AddSingleton<ICapabilityCatalogReader>(_ => new SqlCapabilityCatalogReader(connectionString));
        services.AddScoped<ICapabilityConnectionReader>(_ => new SqlCapabilityConnectionReader(connectionString));
        services.AddScoped<ICapabilityDeclarationService, CapabilityDeclarationService>();
        services.AddSingleton<ICapabilityTypeReader, CapabilityTypeReader>();
        services.AddScoped<IAgentCatalogReader, AgentCatalogReader>();
        services.AddScoped<IAgentCatalogWriter, AgentCatalogWriter>();
        services.AddScoped<IToolCatalogReader, ToolCatalogReader>();
        services.AddScoped<IToolCatalogWriter, ToolCatalogWriter>();
        // Starter agent templates (build-starter-agents): shipped definitions are embedded; "use" copies one into the tenant through the writers above.
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Templates.IAgentTemplateService, AgentPlatform.AgentCatalog.Application.Templates.AgentTemplateService>();
        // Phase 2: the template service refuses an unknown Credential asset before creating anything, with the tool store's own asset check.
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Templates.ISecureTextAssetCheck>(_ => new SqlSecureTextAssetCheck(connectionString));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Templates.ITemplateConnectionToolService, AgentPlatform.AgentCatalog.Application.Templates.TemplateConnectionToolService>();

        // Connector authoring (build-connector-framework part 1). IConnectorImporter is registered by AddAgentToolkit (it needs a YAML parser).
        services.AddScoped<IConnectorDefinitionStore>(_ => new SqlConnectorDefinitionStore(connectionString));
        services.AddScoped<IConnectionStore>(_ => new SqlConnectionStore(connectionString));
        services.AddScoped<IRegisteredEngineSource>(_ => new SqlRegisteredEngineSource(connectionString));
        services.AddSingleton<ConnectorManifestValidator>();
        // build-connection-wizard part B (W38): the manifest validator picks the relational validators for a Relational definition. Pure: no SqlServer adapter, no SQL driver, the Platform API never connects (R40).
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Connectors.EngineManifestValidator>(sp => new AgentPlatform.AgentCatalog.Application.Connectors.EngineManifestValidator(sp.GetRequiredService<ConnectorManifestValidator>()));
        services.AddSingleton(sp => BuildBaseUrlPolicy(configuration, HostEnvironmentName(sp), sp.GetService<ILoggerFactory>()?.CreateLogger("AgentCatalog")));
        // WA-F11: one in-memory per-user window for every file import route (10 per 10 minutes, like import by URL).
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Connectors.ImportRateLimiter>();
        services.AddScoped<IConnectorDefinitionService, ConnectorDefinitionService>();
        services.AddScoped<IConnectionService, ConnectionService>();

        // build-connection-wizard part A2: the engine plug-in registry (REST registers here; data engines add their own IConnectionTypeRegistration), the one-transaction save, the one
        // approval, import by URL (job rows only: the Runner fetches) and draft tool generation. The audit seam (IConnectionWizardAudit) is composed by the host.
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionTypeRegistration, AgentPlatform.AgentCatalog.Application.Connectors.Wizard.RestConnectionTypeRegistration>();
        // SQL Server (relational engine): the wizard card, the typed details, the Test and Discover job rows. The card is "coming soon" until a Runner reports the Relational engine into the connector catalog.
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionTypeRegistration, AgentPlatform.AgentCatalog.Application.Connectors.Wizard.SqlServerConnectionTypeRegistration>();
        // build-email-intake: the Mailbox type (IMAP over TLS, Graph off by default); "coming soon" until a Runner registers the Mailbox engine (EI-C01).
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionTypeRegistration, AgentPlatform.AgentCatalog.Application.Connectors.Wizard.MailboxConnectionTypeRegistration>();
        // build-browser-connection-wizard: the Browser type (start URL, session mode, evidence); "coming soon" until a Runner with the browser engine registers Browser/playwright.
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionTypeRegistration, AgentPlatform.AgentCatalog.Application.Connectors.Wizard.BrowserConnectionTypeRegistration>();
        services.AddSingleton(sp => new AgentPlatform.RelationalEngine.Application.Validation.DatabaseTargetPolicy(BuildRelationalOptions(configuration), HostEnvironmentName(sp)));
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.RelationalDetailsChecker>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IRelationalDetailsStore>(_ => new SqlRelationalDetailsStore(connectionString));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IRelationalJobStore>(_ => new SqlRelationalJobStore(connectionString));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IRelationalWizardService, AgentPlatform.AgentCatalog.Application.Connectors.Wizard.RelationalWizardService>();
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.ConnectionTypeCatalog>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionWizardStore>(_ => new SqlConnectionWizardStore(connectionString));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionApprovalStore>(_ => new SqlConnectionApprovalStore(connectionString));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.ISpecImportStore>(_ => new SqlSpecImportStore(connectionString));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionWizardService, AgentPlatform.AgentCatalog.Application.Connectors.Wizard.ConnectionWizardService>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionApprovalService, AgentPlatform.AgentCatalog.Application.Connectors.Wizard.ConnectionApprovalService>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.ISpecImportService, AgentPlatform.AgentCatalog.Application.Connectors.Wizard.SpecImportService>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionDraftToolService, AgentPlatform.AgentCatalog.Application.Connectors.Wizard.ConnectionDraftToolService>();

        // build-project-connections-b B3a: the Data tab's routes (list, check, query save, add tables, remove) and the query test request and read. The check limiter is one in-memory window per
        // process (60 per user per minute: a check reads no data). The query test audit seam (IQueryTestAudit) is composed by the host; without it a request is refused (fail closed).
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Data.IConnectionDataStore>(_ => new SqlConnectionDataStore(connectionString));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Data.IQueryTestJobStore>(_ => new SqlRelationalJobStore(connectionString));
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Connectors.Data.QueryCheckRateLimiter>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Data.IConnectionDataService, AgentPlatform.AgentCatalog.Application.Connectors.Data.ConnectionDataService>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Data.IQueryTestService, AgentPlatform.AgentCatalog.Application.Connectors.Data.QueryTestService>();

        // build-project-connections A3: project links (store, service, per-process rate limiter). The host adds IProjectLinkProjectAccess (over IProjectAccessPolicy), IProjectLinkAudit
        // (over the audited-endpoint pipeline) and IProjectLinkLoginStore (over the write-only login vault); a host that forgets one fails at first resolution.
        services.AddScoped<AgentPlatform.AgentCatalog.Application.ProjectLinks.IProjectConnectionLinkStore>(_ => new SqlProjectConnectionLinkStore(connectionString));
        services.TryAddSingleton<AgentPlatform.AgentCatalog.Application.ProjectLinks.IProjectLinkRateLimiter>(sp =>
            new AgentPlatform.AgentCatalog.Application.ProjectLinks.SlidingWindowProjectLinkRateLimiter(sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddScoped<AgentPlatform.AgentCatalog.Application.ProjectLinks.IProjectConnectionLinkService, AgentPlatform.AgentCatalog.Application.ProjectLinks.ProjectConnectionLinkService>();
        return services;
    }

    /// <summary>The host environment name: IHostEnvironment when registered, else Production (SE-D04: never a configuration key or a process variable, so no setting can make a host Development).</summary>
    /// <param name="sp">The service provider.</param>
    /// <returns>The name.</returns>
    private static string HostEnvironmentName(IServiceProvider sp) =>
        sp.GetService<IHostEnvironment>()?.EnvironmentName ?? "Production";

    /// <summary>Reads the relational options the details check needs (RelationalEngine:PlatformEndpoints and the platform database servers of ConnectionStrings); the Runner decides again at connect time.</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>The options (only the platform endpoints and the cost limit the policy reads).</returns>
    /// <remarks>Steps: bind the section; add the database servers of every connection string to PlatformEndpoints so the platform's own database is never a valid target. The retired AllowedServers and AllowedPorts keys are ignored (and logged once by the Runner).</remarks>
    internal static AgentPlatform.RelationalEngine.Domain.RelationalEngineOptions BuildRelationalOptions(IConfiguration configuration)
    {
        var options = new AgentPlatform.RelationalEngine.Domain.RelationalEngineOptions();
        configuration.GetSection(AgentPlatform.RelationalEngine.Domain.RelationalEngineOptions.SectionName).Bind(options);
        options.PlatformEndpoints = options.PlatformEndpoints
            .Concat(AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet.FromConnectionStrings(configuration.GetSection("ConnectionStrings").GetChildren().Select(c => c.Value)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return options;
    }

    /// <summary>Builds the base URL policy (C21): Connectors:AllowInsecureHttp (default false, only in Development and Test), loopback only in Development, and the platform's own endpoints. No host or port list.</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <param name="environmentName">The host environment name.</param>
    /// <param name="logger">Receives the one-time notice for retired keys; may be null.</param>
    /// <returns>The policy.</returns>
    /// <remarks>Steps: read the flag and force it false outside Development and Test (CC-F11); derive the platform endpoints from the host configuration; log retired keys once by name.</remarks>
    internal static BaseUrlPolicy BuildBaseUrlPolicy(IConfiguration configuration, string environmentName, ILogger? logger = null)
    {
        foreach (var key in new[] { "AgentToolkit:AllowedHosts", "Connectors:AllowedPorts", "RelationalEngine:AllowedServers", "RelationalEngine:AllowedPorts" }.Where(k => configuration.GetSection(k).Exists()))
        {
            logger?.LogWarning("Configuration key {Key} is no longer used: outbound reach is limited by the approved connection's destination and the fixed protections, not by a list.", key);
        }

        var allowHttp = configuration.GetValue<bool>("Connectors:AllowInsecureHttp") && BaseUrlPolicy.IsHttpTolerated(environmentName);
        return new BaseUrlPolicy(allowHttp, AgentPlatform.CredentialHosts.Domain.FixedDestinationProtections.IsDevelopment(environmentName), AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet.FromSettings(configuration.AsEnumerable()));
    }
}
