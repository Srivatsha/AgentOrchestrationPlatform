// File: AgentCatalogServiceCollectionExtensions.cs
// The composition-root entry point for the Agent Catalog (the only place Infrastructure is wired).
// NOT registered here, by design, because the host owns them: IPermissionChecker and IProjectValidator
// (bridged to the platform's canonical implementations in the Gateway) and ITenantContextAccessor (the
// Multi-Tenancy library). A host that forgets one fails at first resolution rather than skipping a check.

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Infrastructure.Context;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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
        return services;
    }
}
