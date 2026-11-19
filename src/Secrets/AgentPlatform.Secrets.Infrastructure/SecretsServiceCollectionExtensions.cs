// File: SecretsServiceCollectionExtensions.cs
// AddPlatformSecrets(IConfiguration, IHostEnvironment): the one registration of the secrets seam, called first in every host that reads
// platform secrets. It (1) binds and validates Secrets:*, (2) runs the production guard (a host outside Development refuses to start when a
// secret sits in configuration or no vault provider is configured), (3) builds the adapter named by Secrets:Provider, (4) registers the
// cached IPlatformSecretProvider and the warm-up/refresh service, and (5) records whether the seam is ACTIVE (a provider is explicitly
// configured, or the environment is not Development) in SecretsSeamState, which consumers read to choose provider over legacy settings.
// In Development with no provider configured the seam is inactive and every legacy setting (user secrets, appsettings) keeps working.

using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Secrets.Infrastructure;

/// <summary>Registers the secrets seam.</summary>
public static class SecretsServiceCollectionExtensions
{
    /// <summary>Registers the provider, the adapter, the guard and the warm-up service.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Host configuration.</param>
    /// <param name="environment">The host environment.</param>
    /// <param name="time">An optional clock (tests); defaults to the system clock.</param>
    /// <param name="handler">An optional HTTP handler for the adapter (tests).</param>
    /// <returns>The same collection.</returns>
    /// <exception cref="SecretConfigurationException">Invalid settings, or a production start with a secret in configuration.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Bind SecretsOptions and validate the intervals.
    /// 2. Enforce the production guard unless Development.
    /// 3. When the seam is inactive (Development, no provider): register only the state marker and stop.
    /// 4. Otherwise build the adapter and register ISecretStore, IPlatformSecretProvider, ISecretHealth (the same instance) and the hosted warm-up/refresh service.
    ///    An inactive seam registers an empty ISecretHealth.
    /// </remarks>
    public static IServiceCollection AddPlatformSecrets(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, TimeProvider? time = null, HttpMessageHandler? handler = null)
    {
        var options = new SecretsOptions();
        configuration.GetSection(SecretsOptions.SectionName).Bind(options);
        options.Validate();

        var isDevelopment = environment.IsDevelopment();
        ProductionSecretGuard.Enforce(configuration, isDevelopment);

        var active = options.IsExplicit || !isDevelopment;
        var provider = active ? SecretStoreFactory.ResolveProvider(options, isDevelopment) : SecretsOptions.Development;
        services.AddSingleton(new SecretsSeamState(active, provider, isDevelopment));
        services.AddSingleton(options);
        if (!active)
        {
            services.AddSingleton<ISecretHealth, EmptySecretHealth>();
            return services;
        }

        var clock = time ?? TimeProvider.System;
        services.TryAddSingleton(clock);
        services.AddSingleton(_ => SecretStoreFactory.Create(configuration, options, isDevelopment, clock, Environment.GetEnvironmentVariable, broker: false, handler));
        services.AddSingleton(sp => new PlatformSecretProvider(
            sp.GetRequiredService<ISecretStore>(), options, clock, sp.GetRequiredService<ILogger<PlatformSecretProvider>>(), sp.GetService<ISecretAuditSink>()));
        services.AddSingleton<IPlatformSecretProvider>(sp => sp.GetRequiredService<PlatformSecretProvider>());
        services.AddSingleton<ISecretHealth>(sp => sp.GetRequiredService<PlatformSecretProvider>());
        services.AddHostedService<SecretsHostedService>();
        return services;
    }

    /// <summary>Registers the Credential Broker's secret store (its own path prefix, no platform provider).</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Host configuration.</param>
    /// <param name="environment">The host environment.</param>
    /// <param name="time">An optional clock (tests).</param>
    /// <param name="handler">An optional HTTP handler for the adapter (tests).</param>
    /// <returns>The same collection.</returns>
    /// <exception cref="SecretConfigurationException">Invalid settings, or a production start with a secret in configuration.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Bind and validate the settings; run the production guard unless Development.
    /// 2. When no provider is configured in Development, register nothing (the Broker then uses its in-memory backend).
    ///    Outside Development, refuse an effective Broker path prefix equal to the platform prefix (one identity per host, separate paths).
    /// 3. Otherwise register the adapter built with the Secrets:Broker overrides as ISecretStore (it may also implement ISecretLeaseStore).
    /// </remarks>
    public static IServiceCollection AddBrokerSecretStore(this IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, TimeProvider? time = null, HttpMessageHandler? handler = null)
    {
        var options = new SecretsOptions();
        configuration.GetSection(SecretsOptions.SectionName).Bind(options);
        options.Validate();
        var isDevelopment = environment.IsDevelopment();
        ProductionSecretGuard.Enforce(configuration, isDevelopment);
        if (!(options.IsExplicit || !isDevelopment))
        {
            return services;
        }

        if (!isDevelopment)
        {
            var platformPrefix = SecretStoreFactory.EffectivePrefix(configuration, options, isDevelopment, broker: false);
            var brokerPrefix = SecretStoreFactory.EffectivePrefix(configuration, options, isDevelopment, broker: true);
            if (platformPrefix is not null && platformPrefix == brokerPrefix)
            {
                throw new SecretConfigurationException("The Credential Broker must use its own vault path prefix: set Secrets:Broker:<provider>:PathPrefix to a value different from the platform's Secrets:<provider>:PathPrefix.");
            }
        }

        var clock = time ?? TimeProvider.System;
        services.TryAddSingleton(clock);
        services.AddSingleton(_ => SecretStoreFactory.Create(configuration, options, isDevelopment, clock, Environment.GetEnvironmentVariable, broker: true, handler));
        return services;
    }
}
