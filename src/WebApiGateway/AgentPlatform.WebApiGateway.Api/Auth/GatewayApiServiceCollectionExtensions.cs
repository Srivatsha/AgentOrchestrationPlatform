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
        return services;
    }
}
