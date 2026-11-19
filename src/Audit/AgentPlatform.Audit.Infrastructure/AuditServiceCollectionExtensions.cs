// File: AuditServiceCollectionExtensions.cs
// The one registration of the shared audit component for a host: AddPlatformAuditing(configuration, connectionStringName, serviceName).
//
// HOW A COMPONENT REGISTERS ITS OWN EVENT TYPES. In its own composition (its Add<Component> extension, or the host's Program.cs), call
//     services.AddAuditEventTypes(provider)            // an IAuditEventTypeProvider instance, or
//     services.AddAuditEventTypes(definitionA, definitionB)
// before the host is built. The catalog is assembled once, when it is first resolved, from the built-in audit types plus every registration. Unregistered
// event types, undeclared attributes, over-long values and secret-shaped values are refused at write time (see AuditEventTypeCatalog).
//
// The connection string is resolved LAZILY (on the first write), because several hosts receive theirs from the vault after the service collection is built.
// Registered: options (validated), service info, the ambient caller-context accessor, the catalog, the store, writer, verifier, purge job, coalescing writer,
// background sink (hosted), coalescer flush (hosted) and, only when Audit:PurgeEnabled is true, the purge service (hosted).

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentPlatform.Audit.Infrastructure;

/// <summary>Registers the audit component.</summary>
public static class AuditServiceCollectionExtensions
{
    /// <summary>Registers the audit component for a host.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Host configuration (section "Audit"; the named connection string).</param>
    /// <param name="connectionStringName">The ConnectionStrings entry of the database that holds audit.AuditEvents (the host's own database).</param>
    /// <param name="serviceName">The logical service name recorded as CalledService; null uses Audit:ServiceName or the entry assembly name.</param>
    /// <returns>The same collection.</returns>
    /// <exception cref="InvalidOperationException">Invalid Audit settings (retention below 30 days, a bad trusted proxy, a non-positive interval).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Bind and validate AuditOptions.
    /// 2. Register the service info, the context builder and the ambient accessor (the ASP.NET project replaces the accessor with one that also reads the request).
    /// 3. Register the catalog (built from the core types and every IAuditEventTypeProvider), the store, writer, verifier, purge job and coalescer.
    /// 4. Register the hosted services (sink pump, coalescer flush, and the purge only when enabled).
    /// </remarks>
    public static IServiceCollection AddPlatformAuditing(this IServiceCollection services, IConfiguration configuration, string connectionStringName, string? serviceName = null)
    {
        var options = new AuditOptions();
        configuration.GetSection(AuditOptions.SectionName).Bind(options);
        if (!string.IsNullOrWhiteSpace(serviceName))
        {
            options.ServiceName = serviceName;
        }

        options.ConnectionStringName = connectionStringName;
        options.Validate();

        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(_ => AuditServiceInfo.Capture(options.ServiceName));
        services.AddSingleton(sp => new AuditCallerContextBuilder(sp.GetRequiredService<AuditServiceInfo>()));
        services.TryAddSingleton<IAuditCallerContextAccessor>(sp => new AuditCallerContextAccessor(sp.GetRequiredService<AuditCallerContextBuilder>()));

        services.AddSingleton<IAuditEventTypeProvider, AuditCoreEventTypes>();
        services.AddSingleton(sp =>
        {
            var catalog = new AuditEventTypeCatalog(new AuditSecretGuard(options.ForbiddenFragments));
            foreach (var provider in sp.GetServices<IAuditEventTypeProvider>())
            {
                catalog.Register(provider);
            }

            return catalog;
        });

        services.TryAddSingleton<IAuditConnectionFactory>(_ => new ConfiguredAuditConnectionFactory(() => configuration.GetConnectionString(connectionStringName)));
        services.AddSingleton<IAuditStore, SqlAuditStore>();
        services.AddSingleton<AuditDraftFactory>();
        services.AddSingleton<AuditRecordLogger>();
        services.AddSingleton<IAuditWriter, AuditWriter>();
        services.AddSingleton<IAuditVerifier, AuditVerifier>();
        services.AddSingleton<IAuditReader>(sp => new StoreAuditReader(sp.GetRequiredService<IAuditStore>()));
        services.AddSingleton<IAuditPurgeJob, AuditPurgeJob>();
        services.AddSingleton<IAuditCoalescingWriter, AuditCoalescingWriter>();

        services.AddSingleton<AuditBackgroundSink>();
        services.AddSingleton<IAuditBackgroundSink>(sp => sp.GetRequiredService<AuditBackgroundSink>());
        services.AddHostedService(sp => sp.GetRequiredService<AuditBackgroundSink>());
        services.AddHostedService<AuditCoalescerFlushService>();
        if (options.PurgeEnabled)
        {
            services.AddHostedService<AuditPurgeHostedService>();
        }

        return services;
    }

    /// <summary>Registers an event type provider (a component's own event types).</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="provider">The provider.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddAuditEventTypes(this IServiceCollection services, IAuditEventTypeProvider provider)
    {
        services.AddSingleton(provider);
        return services;
    }

    /// <summary>Registers event type definitions directly.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="definitions">The definitions.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddAuditEventTypes(this IServiceCollection services, params AuditEventTypeDefinition[] definitions) =>
        services.AddAuditEventTypes(new StaticAuditEventTypes(definitions));

    private sealed class StaticAuditEventTypes : IAuditEventTypeProvider
    {
        public StaticAuditEventTypes(IEnumerable<AuditEventTypeDefinition> definitions) => Definitions = definitions.ToArray();

        public IEnumerable<AuditEventTypeDefinition> Definitions { get; }
    }
}

/// <summary>The IAuditReader implementation: a thin pass-through to the store.</summary>
public sealed class StoreAuditReader : IAuditReader
{
    private readonly IAuditStore _store;

    /// <summary>Creates the reader.</summary>
    /// <param name="store">The store.</param>
    public StoreAuditReader(IAuditStore store)
    {
        _store = store;
    }

    /// <inheritdoc/>
    public Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken cancellationToken = default) => _store.QueryAsync(query, cancellationToken);
}
