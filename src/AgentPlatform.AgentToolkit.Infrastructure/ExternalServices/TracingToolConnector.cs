// File: TracingToolConnector.cs
// Decorator that gives every real tool call a "tool.call" span at the Toolkit boundary, without touching the
// callers (the Harness invoker adapter, the pinned tool binding, the toolkit action node), which are other
// chunks' territory. It wraps the connector the registry hands out, so every route to the Toolkit is covered
// by one piece of code. Built on BCL System.Diagnostics via the Observability seam (PlatformTelemetry); no
// OpenTelemetry type is referenced. The outgoing HTTP call made by the connector is a child span (HttpClient
// instrumentation), so the trace shows tool call -> HTTP request.
//
// What is recorded: connector type, run id, outcome and the error CATEGORY name. NEVER the arguments, the
// output, the error message (it can carry upstream text) or anything credential related.

using System.Diagnostics;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.Observability.Application.Telemetry;

namespace AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;

/// <summary>Wraps an <see cref="IToolConnector"/> so each invocation is a "tool.call" span.</summary>
public sealed class TracingToolConnector : IToolConnector
{
    private readonly IToolConnector _inner;

    /// <summary>Creates the decorator.</summary>
    /// <param name="inner">The real connector.</param>
    public TracingToolConnector(IToolConnector inner)
    {
        _inner = inner;
    }

    /// <inheritdoc/>
    public string ConnectorType => _inner.ConnectorType;

    /// <inheritdoc/>
    public Task ConnectAsync(ISessionHandle session, CancellationToken ct) => _inner.ConnectAsync(session, ct);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Start a client "tool.call" span as a child of the ambient node span (nothing is created when no
    ///    listener is subscribed).
    /// 2. Tag it with the connector type and run id only.
    /// 3. Invoke the real connector. A failed result or a thrown exception marks the span Error and records
    ///    the error category (or exception type) name; the original result or exception then flows on unchanged.
    /// </remarks>
    public async Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
    {
        using var span = PlatformTelemetry.Source.StartActivity(TelemetryNames.ToolCallActivity, ActivityKind.Client);
        span?.SetTag(TelemetryAttributeNames.PlatformConnectorType, _inner.ConnectorType);
        span?.SetTag(TelemetryAttributeNames.PlatformRunId, request.RunId.ToString());
        try
        {
            var result = await _inner.InvokeAsync(request, ct).ConfigureAwait(false);
            if (!result.Success)
            {
                span?.SetStatus(ActivityStatusCode.Error, "tool call failed");
                span?.SetTag(TelemetryAttributeNames.PlatformErrorCategory, result.ErrorCategory?.ToString() ?? "Unknown");
            }

            return result;
        }
        catch (Exception ex)
        {
            span?.SetStatus(ActivityStatusCode.Error, "tool call threw");
            span?.SetTag(TelemetryAttributeNames.PlatformErrorCategory, ex.GetType().Name);
            throw;
        }
    }

    /// <inheritdoc/>
    public Task DisconnectAsync() => _inner.DisconnectAsync();
}
