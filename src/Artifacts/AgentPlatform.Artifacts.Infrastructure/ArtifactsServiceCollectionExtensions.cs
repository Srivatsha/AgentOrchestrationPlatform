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
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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

        var ring = BuildRing(options);
        var store = CreateBackend(options, environmentName);
        var metadata = new SqlArtifactMetadataStore(connectionString);
        services.AddSingleton(ring);
        services.AddSingleton(store);
        services.AddSingleton<IArtifactReader>(store);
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

        var ring = BuildRing(options);
        var reader = new ReadOnlyArtifactReader(CreateBackend(options, environmentName));
        services.AddSingleton(ring);
        services.AddSingleton<IArtifactReader>(reader);
        services.AddSingleton<IArtifactContentReader, ArtifactContentReader>();
        return services;
    }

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
    private static IArtifactStore CreateBackend(ArtifactStorageOptions options, string environmentName)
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
                var client = S3ClientFactory.Create(options.S3, environmentName, new ConfiguredArtifactCredentialSource());
                return new S3ArtifactStore(client, options.S3, environmentName, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
            default:
                throw new InvalidOperationException("Artifacts:Backend must be Local or S3.");
        }
    }
}
