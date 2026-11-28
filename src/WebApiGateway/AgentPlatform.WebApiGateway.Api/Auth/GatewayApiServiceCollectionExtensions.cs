// File: GatewayApiServiceCollectionExtensions.cs
// The Api-layer DI registrations of the Gateway controllers (Application contracts only; no Infrastructure): the
// per-request project-access helper, request validators and the idempotency filter (trigger-fired runs start in process, not
// through the controllers). The Platform API host calls this once.

namespace AgentPlatform.WebApiGateway.Api.Auth;

using FluentValidation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Api.Filters;
using AgentPlatform.WebApiGateway.Api.Validation;

/// <summary>Registers the Gateway Api-layer services.</summary>
public static class GatewayApiServiceCollectionExtensions
{
    /// <summary>Registers the Gateway controllers' own services.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The per-request face of the single project-access policy (CallerProjectAccess) and the HTTP context accessor.
    /// 2. Input validators and the idempotency-key action filter.
    /// </remarks>
    public static IServiceCollection AddWebApiGatewayApi(this IServiceCollection services)
    {
        services.AddHttpContextAccessor();
        services.AddScoped<CallerProjectAccess>();
        services.AddScoped<AgentPlatform.CredentialHosts.Application.ICredentialLoginProjectAccess, PolicyBackedProjectAccess>(); // build-browser-connection-wizard A4
        services.AddScoped<AgentPlatform.CredentialHosts.Application.ICredentialLoginAssetCreator, AssetsBackedCredentialAssetCreator>();
        // build-project-connections A3: the project link service's three seams (project reach over IProjectAccessPolicy, the login store capability, the audited-endpoint pipeline).
        services.AddScoped<AgentPlatform.AgentCatalog.Application.ProjectLinks.IProjectLinkProjectAccess, PolicyBackedProjectLinkAccess>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.ProjectLinks.IProjectLinkLoginStore, LoginVaultBackedLinkLoginStore>();
        services.AddScoped<AgentPlatform.AgentCatalog.Application.ProjectLinks.IProjectLinkAudit, ProjectLinkAuditAdapter>();

        services.AddScoped<IValidator<StartRunHttpRequest>, StartRunHttpRequestValidator>();
        services.AddScoped<IValidator<ResolveApprovalHttpRequest>, ResolveApprovalHttpRequestValidator>();
        services.AddScoped<IdempotencyKeyActionFilter>();
        AddTablePreview(services);
        return services;
    }

    /// <summary>Registers the Studio table preview (build-tabular-file-reading T3b): the lower-only limits ("TablePreview" section), the shared pure reader, the limiter and the service.</summary>
    /// <param name="services">The service collection.</param>
    /// <remarks>
    /// Steps:
    /// 1. Bind TablePreviewOptions from the "TablePreview" section; every value can only LOWER a platform maximum.
    /// 2. Register ITabularFileReader (the ONLY tabular registration: no artifact port, so the read-only artifact store of this host stays read-only, control C49).
    /// 3. Register the limiter and the service as singletons (the service holds the one-at-a-time gate).
    /// </remarks>
    private static void AddTablePreview(IServiceCollection services)
    {
        services.AddOptions<AgentPlatform.WebApiGateway.Application.TablePreview.TablePreviewOptions>().BindConfiguration(AgentPlatform.WebApiGateway.Application.TablePreview.TablePreviewOptions.SectionName);
        services.AddSingleton(sp => sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<AgentPlatform.WebApiGateway.Application.TablePreview.TablePreviewOptions>>().Value);
        services.AddSingleton<AgentPlatform.TabularFiles.Application.ITabularFileReader>(sp =>
            new AgentPlatform.TabularFiles.Application.TabularFileReader(sp.GetRequiredService<AgentPlatform.WebApiGateway.Application.TablePreview.TablePreviewOptions>().MaxOutputBytes));
        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<AgentPlatform.WebApiGateway.Application.TablePreview.TablePreviewOptions>();
            return new AgentPlatform.WebApiGateway.Application.TablePreview.TablePreviewRateLimiter(options.PerUserPerMinute, options.PerTenantPerMinute);
        });
        services.AddSingleton<AgentPlatform.WebApiGateway.Application.TablePreview.ITablePreviewService, AgentPlatform.WebApiGateway.Application.TablePreview.TablePreviewService>();
    }
}
