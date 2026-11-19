// File: AssetsServiceCollectionExtensions.cs
// The single composition-root entry point a consuming host (e.g. a future Console/Web API project
// that hosts this component's services) calls to wire this chunk in - matching
// build-projects-service's own ProjectsServiceCollectionExtensions.cs precedent.
//
// NOT REGISTERED HERE, BY DESIGN: IPermissionChecker. This chunk's own IPermissionChecker.cs is a
// local mirror of build-identity-access-service's canonical interface (see that file's header) - no
// concrete implementation of it ships from this project. The consuming host's own composition root
// MUST register a real IPermissionChecker (from build-identity-access-service once it exists)
// before resolving AssetWriterService, or DI will throw at the first resolution attempt rather than
// silently no-op the authorization check.

namespace AgentPlatform.AssetsService.Infrastructure.DependencyInjection;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

using Polly;
using Polly.Extensions.Http;

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Application.Services;
using AgentPlatform.AssetsService.Infrastructure.Context;
using AgentPlatform.AssetsService.Infrastructure.ExternalServices;
using AgentPlatform.AssetsService.Infrastructure.Options;
using AgentPlatform.AssetsService.Infrastructure.Persistence;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence; // for UseTenantAwareModelCaching

/// <summary>
/// Registers the Assets Service's EF Core context, store, ambient caller accessor, real Credential
/// Broker HTTP client, and application-facing services against an <see cref="IServiceCollection"/>.
/// </summary>
public static class AssetsServiceCollectionExtensions
{
    /// <summary>
    /// Registers everything this chunk owns except <see cref="IPermissionChecker"/> - see this
    /// file's header for why that one port is deliberately left to the consuming host.
    /// </summary>
    /// <param name="services">The service collection to register against.</param>
    /// <param name="configuration">
    /// Configuration providing a connection string named "AssetsDatabase" and an
    /// <see cref="AssetsServiceOptions.SectionName"/> section (Credential Broker base address, HTTP
    /// timeout, and Polly retry/circuit-breaker tuning).
    /// </param>
    /// <param name="credentialBrokerReachable">
    /// True (the default) registers the HTTP client of the Credential Broker. False (the Platform API, which must never call the Broker)
    /// registers a client that always refuses, with no HttpClient and no base address.
    /// </param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind AssetsServiceOptions from configuration.
    /// 2. Register AssetsDbContext with UseSqlServer and UseTenantAwareModelCaching - the required
    ///    companion call per TenantQueryFilterExtensions.ApplyTenantFilters' own header, without
    ///    which AssetRecord's global tenant filter would be baked in for only the first tenant
    ///    ever resolved.
    /// 3. Register the EF-backed IAssetStore.
    /// 4. Register a typed HttpClient for ICredentialBrokerClient pointed at the configured
    ///    Credential Broker base address, wrapped in Polly retry and circuit-breaker policies plus
    ///    a request timeout - per team-member.md's explicit "a degraded downstream dependency must
    ///    not cascade" call-out.
    /// 5. Register the scoped CallerContextAccessor, exposed both as its concrete type (so a future
    ///    hosting middleware can call SetCurrent) and as ICallerContextAccessor.
    /// 6. Register TimeProvider.System and the two Application-layer services
    ///    (AssetReaderService/AssetWriterService) that compose the above.
    /// </remarks>
    public static IServiceCollection AddAssetsService(this IServiceCollection services, IConfiguration configuration, bool credentialBrokerReachable = true)
    {
        services.AddOptions<AssetsServiceOptions>()
            .Bind(configuration.GetSection(AssetsServiceOptions.SectionName));

        var connectionString = configuration.GetConnectionString("AssetsDatabase")
            ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

        // AddDbContext's own configuration delegate is typed as the non-generic
        // DbContextOptionsBuilder, but UseTenantAwareModelCaching is a generic extension on
        // DbContextOptionsBuilder<TContext> (it must return a type that still chains to
        // DbContextOptions<TContext>) - the explicit cast below is required, matching
        // build-projects-service's ProjectsServiceCollectionExtensions.cs precedent for the
        // identical shape.
        services.AddDbContext<AssetsDbContext>(options =>
        {
            ((DbContextOptionsBuilder<AssetsDbContext>)options)
                .UseSqlServer(connectionString)
                .UseTenantAwareModelCaching();
        });

        services.AddScoped<IAssetStore, EfAssetStore>();

        if (credentialBrokerReachable)
        {
            services.AddHttpClient<ICredentialBrokerClient, HttpCredentialBrokerClient>((sp, client) =>
                {
                    var options = sp.GetRequiredService<IOptions<AssetsServiceOptions>>().Value;
                    client.BaseAddress = new Uri(options.CredentialBrokerBaseAddress);
                    client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
                })
                .AddPolicyHandler((sp, _) => BuildRetryPolicy(sp.GetRequiredService<IOptions<AssetsServiceOptions>>().Value))
                .AddPolicyHandler((sp, _) => BuildCircuitBreakerPolicy(sp.GetRequiredService<IOptions<AssetsServiceOptions>>().Value));
        }
        else
        {
            // build-vault-secrets: the Platform API must never call the Credential Broker. No HttpClient and no base address are registered.
            services.AddTransient<ICredentialBrokerClient, UnreachableCredentialBrokerClient>();
        }

        services.AddScoped<CallerContextAccessor>();
        services.AddScoped<ICallerContextAccessor>(sp => sp.GetRequiredService<CallerContextAccessor>());

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<IAssetReader, AssetReaderService>();
        services.AddScoped<AssetWriterService>();
        services.AddScoped<IAssetWriter>(sp => sp.GetRequiredService<AssetWriterService>());
        services.AddScoped<IAssetCreator>(sp => sp.GetRequiredService<AssetWriterService>());
        services.AddScoped<IAssetManagementReader, EfAssetManagementReader>();

        return services;
    }

    /// <summary>Builds the shared retry policy for transient HTTP failures (network errors, 5xx, 408) against the Credential Broker.</summary>
    /// <param name="options">The bound <see cref="AssetsServiceOptions"/>, supplying the retry count.</param>
    /// <returns>A Polly policy retrying with exponential backoff.</returns>
    /// <remarks>Never retries a 403 Forbidden response - <see cref="HttpPolicyExtensions.HandleTransientHttpError"/>
    /// only matches 5xx/408/network-level failures, so a real policy Deny from the Broker is
    /// returned to <see cref="ExternalServices.HttpCredentialBrokerClient"/> on the first attempt,
    /// never retried as if it were transient.</remarks>
    private static IAsyncPolicy<HttpResponseMessage> BuildRetryPolicy(AssetsServiceOptions options)
    {
        return HttpPolicyExtensions
            .HandleTransientHttpError()
            .WaitAndRetryAsync(options.RetryCount, attempt => TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt - 1)));
    }

    /// <summary>Builds the shared circuit-breaker policy so a persistently failing Credential Broker stops receiving new attempts for a cooldown window.</summary>
    /// <param name="options">The bound <see cref="AssetsServiceOptions"/>, supplying the failure threshold and break duration.</param>
    /// <returns>A Polly circuit-breaker policy.</returns>
    private static IAsyncPolicy<HttpResponseMessage> BuildCircuitBreakerPolicy(AssetsServiceOptions options)
    {
        return HttpPolicyExtensions
            .HandleTransientHttpError()
            .CircuitBreakerAsync(options.CircuitBreakerFailureThreshold, TimeSpan.FromSeconds(options.CircuitBreakerDurationOfBreakSeconds));
    }
}
