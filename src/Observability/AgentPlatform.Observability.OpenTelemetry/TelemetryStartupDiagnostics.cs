// File: TelemetryStartupDiagnostics.cs
// A hosted service that, once at startup, tells the operator (through NLog) about telemetry settings that need
// attention. Every message is VALUE-FREE (security controls T5, T6, T9): it names the setting and what happened, never
// the endpoint, header values or any other configured value. The host always starts; these are log lines only.

using AgentPlatform.Observability.Infrastructure.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.Observability.OpenTelemetry;

/// <summary>Logs value-free startup warnings about insecure or content-exporting telemetry settings.</summary>
public sealed class TelemetryStartupDiagnostics : IHostedService
{
    private readonly ObservabilityOptions _options;
    private readonly ILogger<TelemetryStartupDiagnostics> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="options">The bound options (never logged).</param>
    /// <param name="logger">The logger.</param>
    public TelemetryStartupDiagnostics(ObservabilityOptions options, ILogger<TelemetryStartupDiagnostics> logger)
    {
        _options = options;
        _logger = logger;
    }

    /// <summary>
    /// Writes the startup messages.
    /// </summary>
    /// <param name="cancellationToken">Unused.</param>
    /// <returns>A completed task.</returns>
    /// <remarks>
    /// Steps:
    /// 1. When CaptureContent is on, log one Warning that prompt and response content is exported, naming only the exporter kind.
    /// 2. When an Otlp exporter was requested with a plain-http non-loopback endpoint and no opt-in, log one Error:
    ///    no exporter was registered.
    /// 3. When the opt-in IS set for such an endpoint, log one Warning, and say the headers are withheld if any were configured.
    /// </remarks>
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var exporterKind = string.IsNullOrWhiteSpace(_options.Exporter) ? "default File/Null" : _options.Exporter!.Trim();
        if (_options.CaptureContent)
        {
            _logger.LogWarning("Observability:CaptureContent is on: prompt/response content (after redaction) is exported to the {ExporterKind} exporter.", exporterKind);
        }

        if (PlatformTelemetryServiceCollectionExtensions.IsInsecureRemoteEndpoint(_options, out _))
        {
            if (!_options.Otlp.AllowInsecureEndpoint)
            {
                _logger.LogError("Observability:Otlp:Endpoint is plain http to a non-loopback host, so no OTLP exporter was registered. Use https, or set Observability:Otlp:AllowInsecureEndpoint=true to accept the risk.");
            }
            else
            {
                _logger.LogWarning(
                    "Observability:Otlp:AllowInsecureEndpoint is on: telemetry goes to a non-loopback host over plain http. {HeaderNote}",
                    string.IsNullOrWhiteSpace(_options.Otlp.Headers) ? "No headers are configured." : "Configured OTLP headers are NOT sent over plain http.");
            }
        }

        return Task.CompletedTask;
    }

    /// <summary>Nothing to stop.</summary>
    /// <param name="cancellationToken">Unused.</param>
    /// <returns>A completed task.</returns>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
