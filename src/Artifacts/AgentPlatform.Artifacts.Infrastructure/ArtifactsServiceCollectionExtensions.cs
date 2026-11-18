// File: ArtifactsServiceCollectionExtensions.cs
// The composition-root registrations of the artifact store (build-connector-framework D8, C38, C49, C52). Two entry points, one per host role:
//
//   AddArtifactsForRunner      the Runner: the writing backend, the row writer, encryption, content reader, purge and re-wrap services.
//   AddArtifactsReadOnly       the Platform API: ONLY IArtifactReader (a read-only wrapper), the metadata READER, the content reader, the audit
//                              log and the settings store. No IArtifactStore, IArtifactMetadataStore or IArtifactWriter exists in its provider (C49).
//
// Startup validation (C38): when Artifacts:Backend is configured the registration builds the KEK ring immediately, so a missing, short or
// all-zero active key throws here and the host refuses to start. Backend must be Local or S3; anything else throws. Local is refused in
// Production unless Artifacts:Local:AllowInProduction is true. When Backend is unset the feature is off on that host (disabled writer and
// reader, a warning is the host's to log); settings and audit remain available so the settings route works either way.

using AgentPlatform.Artifacts.Application;
using AgentPlatform.Artifacts.Application.Crypto;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Application.Services;
using AgentPlatform.Artifacts.S3;
using AgentPlatform.Secrets.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Artifacts.Infrastructure;

/// <summary>Registers the artifact store for the Runner and, read-only, for the Platform API.</summary>
public static class ArtifactsServiceCollectionExtensions
{
    /// <summary>Registers everything the Runner needs.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Host configuration holding the "Artifacts" section.</param>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="environmentName">The host environment name (Development, Production...).</param>
    /// <returns>The same collection.</returns>
    /// <exception cref="InvalidOperationException">When the backend or the key configuration is invalid (the host refuses to start).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Bind the options; when no backend is configured register the disabled writer and reader and stop.
    /// 2. Build the KEK ring (validates the active key), create the one backend, register the stores, writer, reader, purge and re-wrap services.
    /// </remarks>
    public static IServiceCollection AddArtifactsForRunner(this IServiceCollection services, IConfiguration configuration, string connectionString, string environmentName)
    {
        var options = Bind(configuration);
        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IArtifactSettingsStore>(_ => new SqlArtifactSettingsStore(connectionString));
        services.AddSingleton(new ArtifactLimits { MaxBytesPerTenant = options.MaxBytesPerTenant });

        if (string.IsNullOrWhiteSpace(options.Backend))
        {
            services.AddSingleton<IArtifactWriter, DisabledArtifactWriter>();
            services.AddSingleton<IArtifactContentReader, DisabledArtifactContentReader>();
            return services;
        }

        var metadata = new SqlArtifactMetadataStore(connectionString);
        if (services.GetSecretsSeamState() is { Active: true })
        {
            // build-vault-secrets: the key ring and any S3 static keys come from the secrets provider; the backend is created when first
            // resolved (the provider does not exist yet at registration). The secrets warm-up reads the ring at host start, so a
            // missing or invalid ring still stops the host.
            AddSeamKeyRing(services);
            services.AddSingleton<IArtifactStore>(sp => CreateBackend(options, environmentName, SeamCredentialSource(sp)));
            services.AddSingleton<IArtifactReader>(sp => sp.GetRequiredService<IArtifactStore>());
        }
        else
        {
            var ring = BuildRing(options);
            var store = CreateBackend(options, environmentName);
            services.AddSingleton(ring);
            services.AddSingleton(store);
            services.AddSingleton<IArtifactReader>(store);
        }

        services.AddSingleton<IArtifactMetadataStore>(metadata);
        services.AddSingleton<IArtifactMetadataReader>(metadata);
        services.AddSingleton<IArtifactWriter, ArtifactWriter>();
        services.AddSingleton<IArtifactContentReader, ArtifactContentReader>();
        services.AddSingleton<ArtifactPurgeService>();
        services.AddSingleton<ArtifactKeyRewrapService>();
        return services;
    }

    /// <summary>Registers the read-only side for the Platform API.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Host configuration holding the "Artifacts" section.</param>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="environmentName">The host environment name.</param>
    /// <returns>The same collection.</returns>
    /// <exception cref="InvalidOperationException">When the backend or the key configuration is invalid (the host refuses to start).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Bind the options and register the settings store, the audit log and the metadata reader (never the metadata writer).
    /// 2. With no backend: the disabled content reader. Otherwise: build and validate the KEK ring, create the backend privately and
    ///    expose only a read-only wrapper as IArtifactReader (C49).
    /// </remarks>
    public static IServiceCollection AddArtifactsReadOnly(this IServiceCollection services, IConfiguration configuration, string connectionString, string environmentName)
    {
        var options = Bind(configuration);
        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IArtifactSettingsStore>(_ => new SqlArtifactSettingsStore(connectionString));
        services.AddSingleton<IArtifactAccessLog>(_ => new SqlArtifactAccessLog(connectionString));
        services.AddSingleton<IArtifactMetadataReader>(_ => new SqlArtifactMetadataReader(connectionString));

        if (string.IsNullOrWhiteSpace(options.Backend))
        {
            services.AddSingleton<IArtifactContentReader, DisabledArtifactContentReader>();
            return services;
        }

        if (services.GetSecretsSeamState() is { Active: true })
        {
            AddSeamKeyRing(services);
            services.AddSingleton<IArtifactReader>(sp => new ReadOnlyArtifactReader(CreateBackend(options, environmentName, SeamCredentialSource(sp))));
        }
        else
        {
            var ring = BuildRing(options);
            var reader = new ReadOnlyArtifactReader(CreateBackend(options, environmentName));
            services.AddSingleton(ring);
            services.AddSingleton<IArtifactReader>(reader);
        }

        services.AddSingleton<IArtifactContentReader, ArtifactContentReader>();
        return services;
    }

    /// <summary>Registers the provider-backed key ring: a requirement for the warm-up, the ring itself and the rotation refresher.</summary>
    /// <param name="services">The service collection.</param>
    /// <remarks>
    /// Steps:
    /// 1. Require artifacts/kek-ring at host start.
    /// 2. Build the KeyRing from the provider's current ring when first resolved (the legacy Artifacts:Encryption settings are ignored).
    /// 3. Register the refresher that swaps the ring in place when the provider reports a rotation.
    /// </remarks>
    private static void AddSeamKeyRing(IServiceCollection services)
    {
        services.RequireSecret(SecretNames.ArtifactKekRing);
        services.AddSingleton(sp => ArtifactKeyRingRefresher.Build(sp.GetRequiredService<IPlatformSecretProvider>()));
        services.AddSingleton<IHostedService, ArtifactKeyRingRefresher>();
    }

    /// <summary>Builds the credential source that prefers workload identity and then vault-held static keys.</summary>
    /// <param name="sp">The provider that resolves the secrets provider.</param>
    /// <returns>The source.</returns>
    private static IArtifactStoreCredentialSource SeamCredentialSource(IServiceProvider sp) =>
        new ProviderArtifactCredentialSource(sp.GetRequiredService<IPlatformSecretProvider>());

    /// <summary>Binds the "Artifacts" section.</summary>
    /// <param name="configuration">Host configuration.</param>
    /// <returns>The options.</returns>
    private static ArtifactStorageOptions Bind(IConfiguration configuration)
    {
        var options = new ArtifactStorageOptions();
        configuration.GetSection(ArtifactStorageOptions.SectionName).Bind(options);
        return options;
    }

    /// <summary>Builds and validates the KEK ring.</summary>
    /// <param name="options">The bound options.</param>
    /// <returns>The ring.</returns>
    /// <exception cref="InvalidOperationException">When there is no valid active key.</exception>
    private static KeyRing BuildRing(ArtifactStorageOptions options) =>
        KeyRing.Create(options.Encryption.KeyEncryptionKeys, options.Encryption.ActiveKeyEncryptionKeyId);

    /// <summary>Creates the one configured backend.</summary>
    /// <param name="options">The bound options.</param>
    /// <param name="environmentName">The host environment name.</param>
    /// <returns>The backend.</returns>
    /// <exception cref="InvalidOperationException">When the backend name is unknown, or Local is configured in Production without the opt-in.</exception>
    private static IArtifactStore CreateBackend(ArtifactStorageOptions options, string environmentName, IArtifactStoreCredentialSource? credentialSource = null)
    {
        switch (options.Backend)
        {
            case "Local":
                if (string.Equals(environmentName, "Production", StringComparison.OrdinalIgnoreCase) && !options.Local.AllowInProduction)
                {
                    throw new InvalidOperationException("Artifacts:Backend=Local is refused in Production unless Artifacts:Local:AllowInProduction is true.");
                }

                return new LocalArtifactStore(options.Local.Root ?? string.Empty);
            case "S3":
                var client = S3ClientFactory.Create(options.S3, environmentName, credentialSource ?? new ConfiguredArtifactCredentialSource());
                return new S3ArtifactStore(client, options.S3, environmentName, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            default:
                throw new InvalidOperationException("Artifacts:Backend must be Local or S3.");
        }
    }
}
