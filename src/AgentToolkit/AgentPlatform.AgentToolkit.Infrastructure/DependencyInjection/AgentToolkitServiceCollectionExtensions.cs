// File: AgentToolkitServiceCollectionExtensions.cs
// The composition-root-facing registration surface for this component - called from whichever
// host process embeds the toolkit (the Harness, the Runner, or a future Studio dry-run host's
// own Program.cs, per the Project structure convention's "Program.cs is the only file outside
// Infrastructure allowed to import an Infrastructure namespace" rule). This component ships no
// Api/Worker project of its own - like build-multitenancy-library and build-observability-library
// before it, it is a library every consuming host references directly, not a standalone service -
// so this extension method is this component's documented composition-root equivalent.

namespace AgentPlatform.AgentToolkit.Infrastructure.DependencyInjection;

using System.Net;
using System.Net.Sockets;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Services;
using AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;
using AgentPlatform.AgentToolkit.Infrastructure.Options;
using AgentPlatform.AgentToolkit.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Infrastructure.Registry;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Polly;
using Polly.Extensions.Http;

/// <summary>Registers the Agent Toolkit's connectors, catalog persistence, and shared SSRF/output policies.</summary>
public static class AgentToolkitServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="AgentToolkitDbContext"/>, the catalog store, the shared
    /// SSRF/output-trimming policies, the real and simulated <c>HttpApi</c> connectors, and both
    /// <see cref="IConnectorRegistry"/>/<see cref="ISimulatedConnectorRegistry"/> resolvers.
    /// </summary>
    /// <param name="services">The DI container being configured.</param>
    /// <param name="configuration">
    /// Configuration providing the "AgentToolkitDatabase" connection string and the
    /// "AgentToolkit" section (bound to <see cref="AgentToolkitOptions"/>). There is no outbound host list any more:
    /// outbound reach is limited by the approved connection's destination and the fixed protections.
    /// </param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind <see cref="AgentToolkitOptions"/> from configuration.
    /// 2. Register <see cref="AgentToolkitDbContext"/> against the configured connection string
    ///    (falling back to the same local dev default every other component in this solution
    ///    uses) — this context only ever touches the connectors schema.
    /// 3. Register the catalog store, registration service, allowlist policy, and output
    ///    summarizer.
    /// 4. Register the real <see cref="HttpApiConnector"/> and its named HttpClient — the
    ///    client's primary handler is a <see cref="SocketsHttpHandler"/> whose
    ///    <c>ConnectCallback</c> re-resolves and re-validates the target host immediately before
    ///    opening the socket (the last-mile SSRF defense against DNS rebinding — see
    ///    <see cref="IOutboundUrlAllowlistPolicy.ResolveValidatedAddressAsync"/>), wrapped in
    ///    Polly retry and circuit-breaker policies sized from configuration.
    /// 5. Register the simulated <see cref="SimulatedHttpApiConnector"/> (no HttpClient needed —
    ///    it never makes a real call).
    /// 6. Register <see cref="IConnectorRegistry"/> and <see cref="ISimulatedConnectorRegistry"/>
    ///    as two separate factory maps, both currently keyed only by
    ///    <see cref="HttpApiConnector.TypeKey"/> — a future connector adds one more map entry
    ///    per registry, never touches this method's existing entries (OCP).
    /// </remarks>
    /// <param name="fallbackConnectionString">
    /// Used when "AgentToolkitDatabase" is not configured, before the local dev default. A host that has its own platform database
    /// connection string (the Agent Runner's ConnectionStrings:AgentRunner) passes it, so the catalog it registers into is the
    /// database it runs against and never silently the dev database.
    /// </param>
    /// <param name="environmentName">
    /// The host environment name the composing host resolved (the Agent Runner passes its own), used when no <see cref="IHostEnvironment"/> is registered, so the fixed
    /// protections (loopback only in exactly Development) follow the same environment as the rest of the host. An <see cref="IHostEnvironment"/>, when present, always wins.
    /// </param>
    public static IServiceCollection AddAgentToolkit(this IServiceCollection services, IConfiguration configuration, string? fallbackConnectionString = null, string? environmentName = null)
    {
        services.AddOptions<AgentToolkitOptions>()
            .Bind(configuration.GetSection(AgentToolkitOptions.SectionName));

        var connectionString = configuration.GetConnectionString("AgentToolkitDatabase")
            ?? fallbackConnectionString
            ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

        services.AddDbContext<AgentToolkitDbContext>(options => options.UseSqlServer(connectionString));

        services.AddScoped<IConnectorCatalogStore, EfConnectorCatalogStore>();
        services.AddScoped<IConnectorOperationCatalogService, ConnectorOperationCatalogService>();
        services.AddScoped<IConnectorRegistrationService, ConnectorRegistrationService>();
        services.AddSingleton<IConnectorDefinitionSource, Manifests.EmbeddedConnectorDefinitionSource>();
        // Owner decision 2026-11-20: the outbound policy is the fixed protections only (no host list). The environment name comes from IHostEnvironment (never a setting).
        services.TryAddSingleton(_ => PlatformEndpointSet.FromSettings(configuration.AsEnumerable()));
        services.AddSingleton<IOutboundUrlAllowlistPolicy>(sp =>
        {
            Security.ConnectorEgressPolicy.LogRetiredKeys(configuration, sp.GetRequiredService<ILoggerFactory>().CreateLogger("AgentToolkit"));
            return new Security.OutboundUrlAllowlistPolicy(
                sp.GetRequiredService<ILogger<Security.OutboundUrlAllowlistPolicy>>(), sp.GetRequiredService<INetworkAddressClassifier>(), sp.GetRequiredService<PlatformEndpointSet>(),
                IsDevelopment(sp, configuration, environmentName));
        });
        services.AddSingleton<IOutputSummarizer, DefaultOutputSummarizer>();
        services.AddSingleton<AgentPlatform.AgentToolkit.Application.Manifests.IConnectorImporter, Import.ConnectorImporter>();

        services.AddTransient<HttpApiConnector>();
        services.AddTransient<SimulatedHttpApiConnector>();
        services.AddTransient<SimulatedBrowserConnector>(); // build-browser-engine: the dry-run fake for BrowserAutomation (BE-C55)

        services.AddHttpClient(HttpApiConnector.HttpClientName, (sp, client) =>
            {
                var options = sp.GetRequiredService<IOptions<AgentToolkitOptions>>().Value;
                client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
                // GitHub's REST API (and many others) reject a request with no User-Agent header
                // — a Tier 0 finding this chunk was explicitly briefed to remember.
                client.DefaultRequestHeaders.UserAgent.ParseAdd("AgentOrchestrationPlatform-AgentToolkit/1.0");
            })
            // The default logging handlers write each full request URL at Info, and a bound URL can
            // hold a secret. HttpApiConnector logs what is needed, host only.
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(sp => BuildSsrfSafeHandler(sp.GetRequiredService<IOutboundUrlAllowlistPolicy>()))
            .AddPolicyHandler((sp, _) => BuildRetryPolicy(sp.GetRequiredService<IOptions<AgentToolkitOptions>>().Value))
            .AddPolicyHandler((sp, _) => BuildCircuitBreakerPolicy(sp.GetRequiredService<IOptions<AgentToolkitOptions>>().Value));

        // The definition path's engine (build-connector-framework D6): its OWN named client sharing the allowlist policy and the SSRF-safe connect
        // callback, with redirects, decompression, proxy and cookies off. Per-host circuit breakers and rate limits live in HttpEngineResilience.
        // Registered only in hosts that call AddAgentToolkit (the Runner); the Platform API has no such client (C27).
        services.TryAddSingleton<INetworkAddressClassifier>(sp => new Security.DefaultNetworkAddressClassifier(IsDevelopment(sp, configuration, environmentName)));
        services.AddSingleton<HttpEngineResilience>();
        services.AddSingleton<IHttpDefinitionEngine, HttpDefinitionEngine>();
        services.AddHttpClient(HttpDefinitionEngine.HttpClientName, client =>
            {
                client.Timeout = TimeSpan.FromSeconds(30);
                client.DefaultRequestHeaders.UserAgent.ParseAdd("AgentOrchestrationPlatform-AgentToolkit/1.0");
            })
            .RemoveAllLoggers()
            .ConfigurePrimaryHttpMessageHandler(sp => BuildEngineHandler(sp.GetRequiredService<IOutboundUrlAllowlistPolicy>()));

        // Every connector handed out is wrapped so each call is a "tool.call" span (build-opentelemetry).
        services.AddSingleton<IConnectorRegistry>(sp => new TracingConnectorRegistry(new InMemoryConnectorRegistry(
            new Dictionary<string, Func<IToolConnector>>(StringComparer.Ordinal)
            {
                [HttpApiConnector.TypeKey] = () => sp.GetRequiredService<HttpApiConnector>()
            })));

        services.AddSingleton<ISimulatedConnectorRegistry>(sp => new InMemorySimulatedConnectorRegistry(
            new Dictionary<string, Func<IToolConnector>>(StringComparer.Ordinal)
            {
                [HttpApiConnector.TypeKey] = () => sp.GetRequiredService<SimulatedHttpApiConnector>(),
                [SimulatedBrowserConnector.TypeKey] = () => sp.GetRequiredService<SimulatedBrowserConnector>(),
            }));

        return services;
    }

    /// <summary>
    /// Builds the <see cref="SocketsHttpHandler"/> whose connect callback performs the last-mile
    /// SSRF check: the exact IP address validated is the exact IP address connected to, with no
    /// gap in between for a DNS answer to change. The callback is a thin adapter over
    /// <see cref="ConnectToValidatedAddressAsync"/> — the real socket logic lives there
    /// specifically so it can be unit-tested directly (a <c>SocketsHttpConnectionContext</c>, the
    /// callback's own parameter type, has no public constructor available to test code).
    /// </summary>
    /// <param name="allowlistPolicy">The shared SSRF validation policy.</param>
    /// <returns>A configured <see cref="SocketsHttpHandler"/>.</returns>
    private static SocketsHttpHandler BuildSsrfSafeHandler(IOutboundUrlAllowlistPolicy allowlistPolicy)
    {
        return BuildEngineHandler(allowlistPolicy, legacy: true);
    }

    /// <summary>
    /// Builds the definition engine's handler: the same SSRF-safe connect callback, plus no redirects, no automatic decompression, no proxy,
    /// no cookies and a small response-header limit (build-connector-framework C31, C33).
    /// </summary>
    /// <param name="allowlistPolicy">The shared SSRF validation policy.</param>
    /// <param name="legacy">True to keep the legacy connector's handler exactly as it was (connect callback only).</param>
    /// <returns>A configured <see cref="SocketsHttpHandler"/>.</returns>
    private static SocketsHttpHandler BuildEngineHandler(IOutboundUrlAllowlistPolicy allowlistPolicy, bool legacy = false)
    {
        if (!legacy)
        {
            return new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = DecompressionMethods.None,
                UseProxy = false,
                UseCookies = false,
                MaxResponseHeadersLength = 64,
                // No traceparent, tracestate or baggage goes to a tenant-defined endpoint: the platform's trace ids stay inside the platform (the manifest
                // validator already forbids those names as static headers).
                ActivityHeadersPropagator = null,
                // build-connection-wizard W10: when a credential is attached the engine bound it to a host in the request's options; the callback asserts the socket's
                // destination IS that host before anything is resolved.
                ConnectCallback = (context, ct) =>
                    new ValueTask<Stream>(ConnectToValidatedAddressAsync(
                        allowlistPolicy, context.DnsEndPoint.Host, context.DnsEndPoint.Port, ct,
                        context.InitialRequestMessage is { } initial && initial.Options.TryGetValue(ConnectorRequestOptions.CredentialBoundHost, out var bound) ? bound : null))
            };
        }

        return new SocketsHttpHandler
        {
            ConnectCallback = (context, ct) =>
                new ValueTask<Stream>(ConnectToValidatedAddressAsync(allowlistPolicy, context.DnsEndPoint.Host, context.DnsEndPoint.Port, ct))
        };
    }

    /// <summary>
    /// Performs the actual last-mile SSRF check and socket connect: internal (not private) so the
    /// contract test suite can invoke it directly with a fake policy to prove the rejecting path
    /// is genuinely load-bearing — see <c>SsrfConnectCallbackTests</c> — rather than only
    /// exercising it indirectly through cases the earlier pre-flight check already catches.
    /// </summary>
    /// <param name="allowlistPolicy">The shared SSRF validation policy.</param>
    /// <param name="host">The target hostname, as the HTTP stack is about to connect to it.</param>
    /// <param name="port">The target port.</param>
    /// <param name="ct">Cancellation for both the re-validation and the socket connect.</param>
    /// <param name="boundHost">The host a credential attached to the request was bound to (build-connection-wizard W10), or null when the request carries no credential.</param>
    /// <returns>An open, connected <see cref="Stream"/> the HTTP stack can use for this request.</returns>
    /// <exception cref="Domain.Exceptions.UnauthorizedTargetException">Thrown when the last-mile re-validation rejects the target — the socket is never opened in that case.</exception>
    /// <remarks>
    /// Steps:
    /// 0. When the request carries a credential, its destination must equal the host the credential was bound to (name compared ordinally, case-insensitively; port exact).
    ///    A mismatch throws HostBindingMismatch BEFORE any DNS lookup: no resolution, no socket.
    /// 1. Resolve-and-validate the target host via
    ///    <see cref="IOutboundUrlAllowlistPolicy.ResolveValidatedAddressAsync"/> — this performs a
    ///    fresh DNS lookup right here, not a cached/earlier one.
    /// 2. Open a raw TCP socket directly to the one validated address returned — never let the OS
    ///    or a connection pool re-resolve the hostname independently after this point, which is
    ///    exactly the gap a DNS-rebinding attack needs.
    /// 3. On any failure, dispose the socket before rethrowing, so a rejected/failed connect
    ///    attempt never leaks a socket handle.
    /// </remarks>
    internal static async Task<Stream> ConnectToValidatedAddressAsync(IOutboundUrlAllowlistPolicy allowlistPolicy, string host, int port, CancellationToken ct, CredentialHost? boundHost = null)
    {
        if (boundHost is not null
            && (port != boundHost.Port || !string.Equals(host.Trim('[', ']'), boundHost.Name, StringComparison.OrdinalIgnoreCase)))
        {
            // The exception carries no host: the bound host and the actual destination stay out of every message.
            throw new Domain.Exceptions.UnauthorizedTargetException("credential-bound-host", "the destination is not the host the credential was bound to", Domain.Exceptions.TargetRejectionReason.HostBindingMismatch);
        }

        var validatedAddress = await allowlistPolicy.ResolveValidatedAddressAsync(host, port, ct).ConfigureAwait(false);

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(validatedAddress, port), ct).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>True when the host environment name is exactly Development (IHostEnvironment, else the name the composing host resolved, else the host key "environment", else Production).</summary>
    /// <param name="sp">The service provider.</param>
    /// <param name="configuration">The host configuration.</param>
    /// <param name="environmentName">The environment name the composing host resolved, or null.</param>
    /// <returns>True only for "Development".</returns>
    private static bool IsDevelopment(IServiceProvider sp, IConfiguration configuration, string? environmentName) =>
        FixedDestinationProtections.IsDevelopment(sp.GetService<IHostEnvironment>()?.EnvironmentName ?? environmentName ?? configuration["environment"] ?? "Production");

    /// <summary>Builds the shared retry policy for transient HTTP failures (network errors, 5xx, 408).</summary>
    /// <param name="options">The bound <see cref="AgentToolkitOptions"/>, supplying the retry count.</param>
    /// <returns>A Polly policy retrying with exponential backoff.</returns>
    private static IAsyncPolicy<HttpResponseMessage> BuildRetryPolicy(AgentToolkitOptions options)
    {
        return HttpPolicyExtensions
            .HandleTransientHttpError()
            .WaitAndRetryAsync(options.RetryCount, attempt => TimeSpan.FromMilliseconds(200 * Math.Pow(2, attempt - 1)));
    }

    /// <summary>Builds the shared circuit-breaker policy so a persistently failing downstream target stops receiving new attempts for a cooldown window.</summary>
    /// <param name="options">The bound <see cref="AgentToolkitOptions"/>, supplying the failure threshold and break duration.</param>
    /// <returns>A Polly circuit-breaker policy.</returns>
    private static IAsyncPolicy<HttpResponseMessage> BuildCircuitBreakerPolicy(AgentToolkitOptions options)
    {
        return HttpPolicyExtensions
            .HandleTransientHttpError()
            .CircuitBreakerAsync(options.CircuitBreakerFailureThreshold, TimeSpan.FromSeconds(options.CircuitBreakerDurationOfBreakSeconds));
    }
}
