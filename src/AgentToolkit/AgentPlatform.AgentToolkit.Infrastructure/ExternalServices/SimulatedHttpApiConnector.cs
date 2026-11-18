// File: SimulatedHttpApiConnector.cs
// The simulation-mode fake for HttpApiConnector, per this chunk's "a simulation-mode fake for
// every real connector, for Studio's dry-run feature and for other chunks' tests" Deliverable.
// Shares HttpApiConnector.TypeKey ("HttpApi") because it stands in for the same logical node
// type from a workflow author's point of view - which concrete implementation backs that type
// is a registry-selection concern (see ISimulatedConnectorRegistry.cs), not a different node
// type Studio's palette would need to show separately.

using System.Text.Json;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentToolkit.Domain.Exceptions;
using AgentPlatform.AgentToolkit.Infrastructure.Options;
using Microsoft.Extensions.Options;

namespace AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;

/// <summary>
/// A deterministic, no-network-call stand-in for <see cref="HttpApiConnector"/>: honors the
/// exact same <see cref="IToolConnector"/> lifecycle and error-classification contract (so it
/// passes the same contract-test suite) but never opens a socket — used by Studio's dry-run
/// feature and by other chunks' tests that need a working connector without real infrastructure.
/// </summary>
public sealed class SimulatedHttpApiConnector : IToolConnector
{
    private static readonly JsonSerializerOptions ArgumentsJsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly IOutputSummarizer _outputSummarizer;
    private readonly AgentToolkitOptions _options;

    private bool _isConnected;

    /// <summary>Number of <see cref="InvokeAsync"/> calls made so far — exposed for test assertions, not part of the public <see cref="IToolConnector"/> contract.</summary>
    internal int InvocationCount { get; private set; }

    /// <summary>The most recent request passed to <see cref="InvokeAsync"/> — exposed for test assertions.</summary>
    internal ToolInvocationRequest? LastRequest { get; private set; }

    /// <inheritdoc />
    public string ConnectorType => HttpApiConnector.TypeKey;

    /// <summary>Constructs the simulated connector with the same shared collaborators the real connector uses for output trimming.</summary>
    /// <param name="outputSummarizer">The shared output-trimming policy, so simulated output goes through the identical trimming path a real invocation would.</param>
    /// <param name="options">This component's configuration (output budget).</param>
    public SimulatedHttpApiConnector(IOutputSummarizer outputSummarizer, IOptions<AgentToolkitOptions> options)
    {
        _outputSummarizer = outputSummarizer;
        _options = options.Value;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject a second connect on an already-connected instance, matching the real
    ///    connector's lifecycle guard exactly (this is what the shared contract-test suite
    ///    verifies).
    /// 2. Unlike the real connector, this simulation never inspects the session's connection
    ///    payload or active flag — Studio's dry-run has no real Agent Runtime session at all, so
    ///    requiring one here would defeat the point of a dry-run. A session handle is still
    ///    required as the parameter (the lifecycle signature is uniform across every connector),
    ///    it is simply not used for anything beyond that.
    /// </remarks>
    public Task ConnectAsync(ISessionHandle session, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(session);

        if (_isConnected)
        {
            throw new ConnectorAlreadyConnectedException(ConnectorType);
        }

        _isConnected = true;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject an invocation before connect, identically to the real connector.
    /// 2. Validate the arguments JSON shape the same way the real connector would (a malformed
    ///    node configuration should fail a dry-run exactly as it would fail a real run, so a
    ///    workflow author catches the mistake in Studio before ever promoting the workflow).
    /// 3. Return a fixed, deterministic canned response through the same output-summarizer path
    ///    a real call's response would go through — never a real network call.
    /// </remarks>
    public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_isConnected)
        {
            throw new ConnectorNotConnectedException(ConnectorType);
        }

        InvocationCount++;
        LastRequest = request;

        try
        {
            _ = JsonSerializer.Deserialize<HttpApiInvocationArguments>(request.ArgumentsJson, ArgumentsJsonOptions)
                ?? throw new JsonException("Arguments deserialized to null.");
        }
        catch (JsonException ex)
        {
            return Task.FromResult(ToolInvocationResult.Failure(ConnectorErrorCategory.TargetRejected, $"Invalid tool arguments: {ex.Message}"));
        }

        var canned = JsonSerializer.Serialize(new { statusCode = 200, body = "{\"simulated\":true}" });
        var summary = _outputSummarizer.Summarize(canned, _options.MaxOutputCharacters);
        return Task.FromResult(ToolInvocationResult.Ok(summary.Content, summary.WasTruncated));
    }

    /// <inheritdoc />
    public Task DisconnectAsync()
    {
        _isConnected = false;
        return Task.CompletedTask;
    }
}
