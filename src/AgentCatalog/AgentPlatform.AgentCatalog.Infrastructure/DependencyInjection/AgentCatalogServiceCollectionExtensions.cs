// File: AgentCatalogServiceCollectionExtensions.cs
// The composition-root entry point for the Agent Catalog (the only place Infrastructure is wired).
// NOT registered here, by design, because the host owns them: IPermissionChecker and IProjectValidator
// (bridged to the platform's canonical implementations in the Gateway) and ITenantContextAccessor (the
// Multi-Tenancy library). A host that forgets one fails at first resolution rather than skipping a check.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Infrastructure.Context;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Application.Manifests;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        services.AddScoped<ITenantAgentSettingsService, TenantAgentSettingsService>();

        services.AddScoped<CallerContextAccessor>();
        services.AddScoped<ICallerContextAccessor>(sp => sp.GetRequiredService<CallerContextAccessor>());

        services.AddScoped<CatalogCallerGuard>();
        services.AddScoped<IAgentCatalogReader, AgentCatalogReader>();
        services.AddScoped<IAgentCatalogWriter, AgentCatalogWriter>();
        services.AddScoped<IToolCatalogReader, ToolCatalogReader>();
        services.AddScoped<IToolCatalogWriter, ToolCatalogWriter>();
        // Starter agent templates (build-starter-agents): shipped definitions are embedded; "use" copies one into the tenant through the writers above.
        services.AddScoped<AgentPlatform.AgentCatalog.Application.Templates.IAgentTemplateService, AgentPlatform.AgentCatalog.Application.Templates.AgentTemplateService>();

        // Connector authoring (build-connector-framework part 1). IConnectorImporter is registered by AddAgentToolkit (it needs a YAML parser).
        services.AddScoped<IConnectorDefinitionStore>(_ => new SqlConnectorDefinitionStore(connectionString));
        services.AddScoped<IConnectionStore>(_ => new SqlConnectionStore(connectionString));
        services.AddScoped<IRegisteredEngineSource>(_ => new SqlRegisteredEngineSource(connectionString));
        services.AddSingleton<ConnectorManifestValidator>();
        // build-connection-wizard part B (W38): the manifest validator picks the relational validators for a Relational definition. Pure: no SqlServer adapter, no SQL driver, the Platform API never connects (R40).
        services.AddSingleton<AgentPlatform.AgentCatalog.Application.Connectors.EngineManifestValidator>(sp => new AgentPlatform.AgentCatalog.Application.Connectors.EngineManifestValidator(sp.GetRequiredService<ConnectorManifestValidator>()));
        services.AddSingleton(BuildBaseUrlPolicy(configuration));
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
        services.AddSingleton(sp => new AgentPlatform.RelationalEngine.Domain.DatabaseTargetPolicy(BuildRelationalOptions(configuration), Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Production"));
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
        return services;
    }

    /// <summary>Reads the operator's relational target settings (RelationalEngine:AllowedServers, AllowedPorts, PlatformEndpoints) for the details check; the Runner decides again at connect time.</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>The options (only the lists the policy reads).</returns>
    internal static AgentPlatform.RelationalEngine.Domain.RelationalEngineOptions BuildRelationalOptions(IConfiguration configuration)
    {
        var options = new AgentPlatform.RelationalEngine.Domain.RelationalEngineOptions();
        configuration.GetSection(AgentPlatform.RelationalEngine.Domain.RelationalEngineOptions.SectionName).Bind(options);
        return options;
    }

    /// <summary>Builds the base URL policy (C21) from configuration: Connectors:AllowInsecureHttp (default false, only in Development and Test),
    /// Connectors:AllowedPorts (default 443, plus 80 when http is allowed) and the platform host allow-list AgentToolkit:AllowedHosts.</summary>
    /// <param name="configuration">The host configuration.</param>
    /// <returns>The policy.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the flag; force it false in every environment except Development and Test (CC-F11).
    /// 2. Read the allowed ports, defaulting to 443 (and 80 when http is allowed).
    /// 3. Match hosts the way the outbound policy does: exact name, or a leading-dot entry as a subdomain suffix, case-insensitive.
    /// </remarks>
    internal static BaseUrlPolicy BuildBaseUrlPolicy(IConfiguration configuration)
    {
        var environment = Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Production";
        var allowHttp = configuration.GetValue<bool>("Connectors:AllowInsecureHttp")
            && BaseUrlPolicy.IsHttpTolerated(environment);
        var ports = configuration.GetSection("Connectors:AllowedPorts").Get<int[]>() is { Length: > 0 } configured
            ? configured.ToHashSet()
            : (allowHttp ? new HashSet<int> { 443, 80 } : new HashSet<int> { 443 });
        var hosts = configuration.GetSection("AgentToolkit:AllowedHosts").Get<string[]>() ?? Array.Empty<string>();
        return new BaseUrlPolicy(
            allowHttp,
            ports,
            host => hosts.Any(entry => entry.StartsWith('.')
                ? host.EndsWith(entry, StringComparison.OrdinalIgnoreCase)
                : string.Equals(entry, host, StringComparison.OrdinalIgnoreCase)));
    }
}
