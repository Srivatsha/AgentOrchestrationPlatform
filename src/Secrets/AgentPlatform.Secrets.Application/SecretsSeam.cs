// File: SecretsSeam.cs
// How a component learns whether the secrets seam is active on its host, and how it declares the secrets it needs at start.
// The state is recorded by AddPlatformSecrets (Secrets.Infrastructure). The seam is ACTIVE when a Secrets:Provider is configured
// explicitly, or when the environment is not Development; then components read their secrets through IPlatformSecretProvider and
// ignore their legacy settings. In Development with no provider it is inactive and the legacy settings (user secrets) keep working.

using AgentPlatform.Secrets.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AgentPlatform.Secrets.Application;

/// <summary>Whether the secrets seam is active on this host.</summary>
/// <param name="Active">True when a provider is configured explicitly or the environment is not Development.</param>
/// <param name="Provider">The effective provider name.</param>
/// <param name="IsDevelopment">Whether the host environment is Development.</param>
public sealed record SecretsSeamState(bool Active, string Provider, bool IsDevelopment);

/// <summary>Service collection helpers for components that consume the seam.</summary>
public static class SecretsSeamExtensions
{
    /// <summary>Tells whether the seam is active from configuration alone (for code that runs before the service collection is built).</summary>
    /// <param name="configuration">Host configuration.</param>
    /// <param name="isDevelopment">Whether the host environment is Development.</param>
    /// <returns>True when Secrets:Provider is set, or the environment is not Development.</returns>
    public static bool IsSeamActive(IConfiguration configuration, bool isDevelopment) =>
        !string.IsNullOrWhiteSpace(configuration[$"{SecretsOptions.SectionName}:Provider"]) || !isDevelopment;

    /// <summary>Gets the seam state recorded by AddPlatformSecrets, if it ran before this call.</summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The state, or null when AddPlatformSecrets was not called (legacy settings apply).</returns>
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
