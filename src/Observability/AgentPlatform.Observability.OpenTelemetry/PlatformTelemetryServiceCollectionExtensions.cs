// File: PlatformTelemetryServiceCollectionExtensions.cs
// THE single registration call each host makes (owner decision, 2026-11-14: vendor neutral):
//   builder.Services.AddPlatformTelemetry(builder.Configuration);
// This is the only place OpenTelemetry SDK, instrumentation and exporter code is wired. It subscribes the
// SDK to the platform's own ActivitySource, Meter and the BCL-only library sources by NAME, adds the
// ASP.NET Core, HttpClient and SQL client instrumentation, and attaches an OTLP exporter only when
// Observability:Exporter is "Otlp" AND an endpoint is configured. With anything else (unset, File, Null,
// or Otlp without an endpoint) no exporter is registered and nothing fails, so a host always starts.
// Replacing OpenTelemetry with another SDK means writing a sibling of this class and calling it from the
// hosts; no component changes because components only use System.Diagnostics and the Observability seams.
//
// Propagation (security controls T1/T4): only W3C traceparent is ever sent or read. The adapter replaces the .NET
// propagator (which also sends tracestate and baggage) and the SDK's default propagator with traceparent-only ones.
// RecordException is OFF for every instrumentation, so no exception message or stack becomes a span event (T8), and a
// processor redacts what remains (status text, URLs). A plain-http non-loopback OTLP endpoint registers no exporter
// unless Observability:Otlp:AllowInsecureEndpoint is true, and headers are never sent to one (T5).
//
// Secrets: the OTLP headers (for example an Arize api key) are read from configuration or the environment
// (Observability__Otlp__Headers) and handed to the exporter. They are never logged, never put in a span or
// a metric, and never committed; dev appsettings set no endpoint and no headers.

using System.Data.Common;
using System.Diagnostics;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Services;
using AgentPlatform.Observability.Application.Telemetry;
using AgentPlatform.Observability.Infrastructure.DependencyInjection;
using AgentPlatform.Observability.Infrastructure.ExternalServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Exporter;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using OtelSdk = OpenTelemetry.Sdk;
using OtelTraceContextPropagator = OpenTelemetry.Context.Propagation.TraceContextPropagator;

namespace AgentPlatform.Observability.OpenTelemetry;

/// <summary>Registers the platform's OpenTelemetry wiring.</summary>
public static class PlatformTelemetryServiceCollectionExtensions
{
    /// <summary>The named HttpClients the OTLP exporters resolve from IHttpClientFactory (grpc and http/protobuf alike).</summary>
    internal static readonly string[] ExporterClientNames = { "OtlpTraceExporter", "OtlpMetricExporter", "OtlpLogExporter" };

    /// <summary>
    /// Registers OpenTelemetry tracing and metrics for a host.
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configuration">The host's configuration root; the "Observability" section is read.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 0. Install the traceparent-only propagators (the .NET one, also registered in DI so ASP.NET Core hosting uses it,
    ///    and the SDK default) so no baggage or tracestate is sent or read (T1, T4).
    /// 1. Bind ObservabilityOptions (Exporter, Otlp endpoint/protocol/headers/ratio) from configuration.
    /// 2. Configure the resource (service name from Observability:Otlp:ServiceName, else the entry assembly).
    /// 3. Tracing: subscribe to the platform source and the library source, add ASP.NET Core, HttpClient and
    ///    SQL client instrumentation (DTF polling procedures and health checks filtered out, SQL text never
    ///    captured, RecordException off), use the ratio sampler that keeps error spans, register the sanitizing
    ///    and error-promoting processors, and add the OTLP exporter ONLY when selected, an endpoint exists, and
    ///    the endpoint is not plain http to a remote host (unless explicitly allowed).
    ///    Also registers the startup diagnostics service (value-free log lines) and removes the logging handlers of the exporters'
    ///    named HttpClients (which print request headers at Trace) and redacts logged header values on every other HttpClient.
    /// 4. Metrics: subscribe to the platform meter plus ASP.NET Core and HttpClient runtime metrics, and add
    ///    the OTLP exporter under the same condition unless Observability:Otlp:ExportMetrics is false (a
    ///    traces-only backend such as a local Phoenix).
    /// </remarks>
    public static IServiceCollection AddPlatformTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        var options = configuration.GetSection(ObservabilityOptions.SectionName).Get<ObservabilityOptions>() ?? new ObservabilityOptions();
        var propagator = new Application.Telemetry.PlatformContextPropagator(
            (options.Propagation.TraceContextHosts ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        DistributedContextPropagator.Current = propagator;
        services.Replace(ServiceDescriptor.Singleton<DistributedContextPropagator>(propagator));
        OtelSdk.SetDefaultTextMapPropagator(new OtelTraceContextPropagator());
        services.TryAddSingleton<IRedactionFilter, DefaultRedactionFilter>();
        services.TryAddSingleton<ISecretsOnlyRedactionFilter, SecretsOnlyRedactionFilter>(); // queue item data only (emails kept)
        services.AddSingleton<IHostedService>(sp => new TelemetryStartupDiagnostics(options, sp.GetRequiredService<ILogger<TelemetryStartupDiagnostics>>()));
        // The exporters' own HttpClients log every request header (including the OTLP api key) at Trace through Microsoft.Extensions.Http. A
        // provider-neutral AddFilter does not hold under NLog (its provider-specific rules win), so the logging handlers are REMOVED from those
        // named clients (T6, B-1). Every other HttpClient (Vault, LLM providers) gets its logged header values redacted by default (NB-7).
        foreach (var exporterClient in ExporterClientNames)
        {
            services.AddHttpClient(exporterClient).RemoveAllLoggers();
        }

        services.ConfigureHttpClientDefaults(client => client.RedactLoggedHeaders(_ => true));
        var exportOtlp = ShouldExportOtlp(options, out var endpoint);
        var ratio = options.Otlp.SamplingRatio ?? options.SampleRate;
        var serviceName = !string.IsNullOrWhiteSpace(options.Otlp.ServiceName)
            ? options.Otlp.ServiceName!
            : System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name ?? "AgentPlatform";

        var builder = services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName));

        builder.WithTracing(tracing =>
        {
            tracing
                .AddSource(TelemetryNames.ActivitySourceName, ObservabilityActivitySource.Name)
                .AddAspNetCoreInstrumentation(o =>
                {
                    o.RecordException = false;
                    o.Filter = context => !context.Request.Path.StartsWithSegments("/health");
                    // A query string can carry a token; the route and method are enough to read a trace.
                    o.EnrichWithHttpRequest = (activity, request) => activity.SetTag("url.query", null);
                })
                .AddHttpClientInstrumentation(o =>
                {
                    o.RecordException = false;
                    // A tool or webhook URL can hold a secret in its path or query (the Toolkit says so), so only the origin is recorded.
                    o.EnrichWithHttpRequestMessage = (activity, request) => OriginOnly(activity, request.RequestUri);
                })
                .AddSqlClientInstrumentation(o =>
                {
                    o.RecordException = false;
                    o.Filter = IsNotDurableTaskPolling;
                })
                .SetSampler(new RatioKeepErrorsSampler(ratio))
                .AddProcessor(sp => new SanitizingProcessor(sp.GetRequiredService<IRedactionFilter>()))
                .AddProcessor(new ErrorPromotingProcessor());

            if (exportOtlp)
            {
                tracing.AddOtlpExporter(o => ConfigureExporter(o, options.Otlp, endpoint!, "/v1/traces"));
            }
        });

        builder.WithMetrics(metrics =>
        {
            metrics
                .AddMeter(TelemetryNames.MeterName)
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation();

            if (exportOtlp && options.Otlp.ExportMetrics)
            {
                metrics.AddOtlpExporter(o => ConfigureExporter(o, options.Otlp, endpoint!, "/v1/metrics"));
            }
        });

        return services;
    }

    /// <summary>
    /// Decides whether an OTLP exporter should be registered.
    /// </summary>
    /// <param name="options">The bound options.</param>
    /// <param name="endpoint">The parsed endpoint when this returns true.</param>
    /// <returns>True only when Exporter is "Otlp" (any case), a valid absolute endpoint is configured, and the endpoint is not plain http to a non-loopback host (unless Otlp:AllowInsecureEndpoint is true).</returns>
    internal static bool ShouldExportOtlp(ObservabilityOptions options, out Uri? endpoint)
    {
        endpoint = null;
        if (!string.Equals(options.Exporter?.Trim(), "Otlp", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!Uri.TryCreate(options.Otlp.Endpoint?.Trim(), UriKind.Absolute, out endpoint))
        {
            return false;
        }

        if (IsInsecureRemoteEndpoint(options, out _) && !options.Otlp.AllowInsecureEndpoint)
        {
            endpoint = null;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Tells whether the configured OTLP endpoint is plain http to a host that is not loopback.
    /// </summary>
    /// <param name="options">The bound options.</param>
    /// <param name="endpoint">The parsed endpoint when one exists.</param>
    /// <returns>True when Exporter is "Otlp" and the endpoint is http on a non-loopback host.</returns>
    internal static bool IsInsecureRemoteEndpoint(ObservabilityOptions options, out Uri? endpoint)
    {
        endpoint = null;
        return string.Equals(options.Exporter?.Trim(), "Otlp", StringComparison.OrdinalIgnoreCase)
            && Uri.TryCreate(options.Otlp.Endpoint?.Trim(), UriKind.Absolute, out endpoint)
            && endpoint.Scheme == Uri.UriSchemeHttp
            && !endpoint.IsLoopback;
    }

    /// <summary>
    /// Decides whether OTLP headers (an api key) may be attached to the exporter for this endpoint.
    /// </summary>
    /// <param name="endpoint">The endpoint the exporter will use.</param>
    /// <returns>False for plain http to a non-loopback host, even when the insecure opt-in is on; true otherwise.</returns>
    internal static bool ShouldAttachHeaders(Uri endpoint) => endpoint.Scheme != Uri.UriSchemeHttp || endpoint.IsLoopback;

    /// <summary>
    /// Copies the endpoint, protocol and headers onto an OTLP exporter options object.
    /// </summary>
    /// <param name="exporter">The SDK exporter options to fill.</param>
    /// <param name="settings">The platform OTLP settings.</param>
    /// <param name="endpoint">The configured base endpoint.</param>
    /// <param name="signalPath">The signal path appended for http/protobuf ("/v1/traces" or "/v1/metrics").</param>
    /// <remarks>
    /// Steps:
    /// 1. Choose the protocol: "http/protobuf" selects HttpProtobuf, anything else gRPC.
    /// 2. For HTTP the SDK does not append the signal path to a code-set endpoint, so append it unless the
    ///    configured endpoint already ends with it.
    /// 3. Pass the headers string through untouched (it may hold an api key; it is never logged here) - but only when the endpoint is
    ///    https or loopback; never to a non-loopback plain-http endpoint (T5).
    /// </remarks>
    internal static void ConfigureExporter(OtlpExporterOptions exporter, ObservabilityOptions.OtlpSettings settings, Uri endpoint, string signalPath)
    {
        var http = string.Equals(settings.Protocol?.Trim(), "http/protobuf", StringComparison.OrdinalIgnoreCase);
        exporter.Protocol = http ? OtlpExportProtocol.HttpProtobuf : OtlpExportProtocol.Grpc;
        exporter.Endpoint = http && !endpoint.AbsolutePath.EndsWith(signalPath, StringComparison.Ordinal)
            ? new Uri(endpoint.ToString().TrimEnd('/') + signalPath)
            : endpoint;
        // Always assigned: null also clears anything the SDK read from OTEL_EXPORTER_OTLP_HEADERS, so no key reaches an insecure endpoint (NB-3).
        exporter.Headers = ShouldAttachHeaders(endpoint) && !string.IsNullOrWhiteSpace(settings.Headers) ? settings.Headers : null;
    }

    /// <summary>
    /// Replaces the full URL recorded on an outgoing HTTP client span with its origin only.
    /// </summary>
    /// <param name="activity">The client span.</param>
    /// <param name="uri">The request URI, if any.</param>
    /// <remarks>
    /// Steps:
    /// 1. With an absolute URI, set url.full to scheme, host and port followed by a slash, dropping the path, query and user info.
    /// 2. With none, remove the tag. The host name stays on server.address, so a trace still shows which service was called.
    /// </remarks>
    internal static void OriginOnly(System.Diagnostics.Activity activity, Uri? uri) =>
        activity.SetTag("url.full", uri is { IsAbsoluteUri: true } ? uri.GetLeftPart(UriPartial.Authority).Split('@').Last() + "/" : null);

    /// <summary>
    /// SQL instrumentation filter: drops the Durable Task Framework's own polling stored procedures.
    /// </summary>
    /// <param name="command">The command object the SQL client reports (a DbCommand).</param>
    /// <returns>False for a "dt." procedure (queue polling and lock traffic), true otherwise.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The DTF SQL provider polls with stored procedures in the dt schema roughly every second; one
    ///    span per poll would drown real traces and cost money, so they are dropped.
    /// 2. Everything else (application queries) is kept.
    /// </remarks>
    internal static bool IsNotDurableTaskPolling(object command) =>
        command is not DbCommand { CommandText: { } text }
        || !text.TrimStart().StartsWith("dt.", StringComparison.OrdinalIgnoreCase);
}
