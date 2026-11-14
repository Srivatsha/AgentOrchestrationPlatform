// File: CoordinationServiceCollectionExtensions.cs
// Composition helpers of the Coordination component: the per-instance on/off switch for background services
// (BackgroundServices:Enabled, default true) and the shared lease timing options (BackgroundServices:Lease:*).
// Each component registers its OWN hosted service in its own DI extension (over its own database connection string); this
// file only holds what they share. The switch decides whether an instance runs background services at all; the lease is
// what guarantees that, among instances that do, only one runs each job.

using AgentPlatform.Coordination.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentPlatform.Coordination.Infrastructure;

/// <summary>Shared registration helpers for lease-guarded background services.</summary>
public static class CoordinationServiceCollectionExtensions
{
    /// <summary>The configuration key that turns background services on or off for one instance.</summary>
    public const string EnabledKey = "BackgroundServices:Enabled";

    /// <summary>Reads the per-instance background-services switch.</summary>
    /// <param name="configuration">Configuration.</param>
    /// <returns>True unless <c>BackgroundServices:Enabled</c> is explicitly false.</returns>
    public static bool AreBackgroundServicesEnabled(this IConfiguration configuration) =>
        configuration.GetValue(EnabledKey, true);

    /// <summary>Registers the lease timing options once (safe to call from several components).</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Configuration holding <c>BackgroundServices:Lease:RetryInterval</c> and <c>VerifyInterval</c>.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddCoordinationLeaseTiming(this IServiceCollection services, IConfiguration configuration)
    {
        services.TryAddSingleton(_ =>
        {
            var options = new LeaseTimingOptions();
            configuration.GetSection(LeaseTimingOptions.SectionName).Bind(options);
            return options;
        });
        return services;
    }
}
