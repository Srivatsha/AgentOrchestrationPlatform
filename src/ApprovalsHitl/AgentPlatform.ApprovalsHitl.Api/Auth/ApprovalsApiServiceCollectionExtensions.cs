// File: ApprovalsApiServiceCollectionExtensions.cs
// The Api-layer DI registrations of the Approvals component (Application contracts only; no Infrastructure). The host
// calls this once, after AddApprovalsHitl, so the shared project-access policy replaces AddApprovalsHitl's fail-closed default.

namespace AgentPlatform.ApprovalsHitl.Api.Auth;

using Microsoft.Extensions.DependencyInjection;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;

/// <summary>Registers the Approvals Api-layer services.</summary>
public static class ApprovalsApiServiceCollectionExtensions
{
    /// <summary>Registers the project-access adapter over the single shared IProjectAccessPolicy.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddApprovalsApi(this IServiceCollection services)
    {
        services.AddScoped<IApprovalProjectAccess, ApprovalsProjectAccess>();
        return services;
    }
}
