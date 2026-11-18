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
    /// 4. Otherwise build the adapter and register ISecretStore, IPlatformSecretProvider and the hosted warm-up/refresh service.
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
            return services;
        }

        var clock = time ?? TimeProvider.System;
        services.TryAddSingleton(clock);
        services.AddSingleton(_ => SecretStoreFactory.Create(configuration, options, isDevelopment, clock, Environment.GetEnvironmentVariable, broker: false, handler));
        services.AddSingleton<IPlatformSecretProvider>(sp => new PlatformSecretProvider(
            sp.GetRequiredService<ISecretStore>(), options, clock, sp.GetRequiredService<ILogger<PlatformSecretProvider>>()));
        services.AddHostedService<SecretsHostedService>();
        return services;
    }

    /// <summary>Gets the seam state recorded by <see cref="AddPlatformSecrets"/>, if it ran.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The state, or null when AddPlatformSecrets was not called.</returns>
    public static SecretsSeamState? GetSecretsSeamState(this IServiceCollection services) =>
        services.LastOrDefault(d => d.ServiceType == typeof(SecretsSeamState))?.ImplementationInstance as SecretsSeamState;

    /// <summary>Declares a secret the host needs at start (the warm-up fails fast when it can not be read).</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="name">The logical name.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection RequireSecret(this IServiceCollection services, SecretName name)
    {
        services.AddSingleton(new SecretRequirement(name));
        return services;
    }
}

/// <summary>Whether the secrets seam is active on this host.</summary>
/// <param name="Active">True when a provider is configured explicitly or the environment is not Development.</param>
/// <param name="Provider">The effective provider name.</param>
/// <param name="IsDevelopment">Whether the host environment is Development.</param>
public sealed record SecretsSeamState(bool Active, string Provider, bool IsDevelopment);
