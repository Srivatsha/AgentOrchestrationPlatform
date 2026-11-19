// File: SimulatedBrowserConnector.cs
// The simulation-mode fake for the Browser connector (build-browser-engine part 2; BE-C55): what Studio's dry run and the Platform API resolve through ISimulatedConnectorRegistry
// for the connector type "BrowserAutomation". It returns canned results of the right shape and does NOTHING else: it references no browser, no Playwright type, no Credential
// Broker, no artifact store and no network, so a dry run can never launch a browser, lease a secret or touch a host (the Platform API and the Studio host reference no BrowserEngine
// project at all; an architecture test says so). The canned results are marked "untrusted": true like the real ones, and a secure text step returns only {succeeded}.

using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentToolkit.Application.Dtos;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentToolkit.Domain.Exceptions;

namespace AgentPlatform.AgentToolkit.Infrastructure.ExternalServices;

/// <summary>The simulated Browser connector: canned shapes, no browser.</summary>
public sealed class SimulatedBrowserConnector : IToolConnector
{
    /// <summary>The connector type this fake stands in for.</summary>
    public const string TypeKey = "BrowserAutomation";

    private bool _isConnected;

    /// <summary>Gets how many invocations were answered (tests read it).</summary>
    internal int InvocationCount { get; private set; }

    /// <inheritdoc/>
    public string ConnectorType => TypeKey;

    /// <inheritdoc/>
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

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an invocation before ConnectAsync.
    /// 2. Parse the arguments as a JSON object (a failure is a TargetRejected result, never an exception with page text).
    /// 3. Return a canned shape for the operation named in the arguments' "operation" member (open_browser gets a fake handle; get_text, get_attribute, extract_table, get_page_url
    ///    and element_exists get fixed values; everything else gets {succeeded:true}), always marked untrusted and simulated.
    /// </remarks>
    public Task<ToolInvocationResult> InvokeAsync(ToolInvocationRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!_isConnected)
        {
            throw new ConnectorNotConnectedException(ConnectorType);
        }

        InvocationCount++;
        string operation;
        try
        {
            var arguments = JsonNode.Parse(request.ArgumentsJson, null, new JsonDocumentOptions { MaxDepth = 16 }) as JsonObject ?? throw new JsonException("Arguments are not an object.");
            operation = arguments["operation"]?.GetValue<string>() ?? "click";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            return Task.FromResult(ToolInvocationResult.Failure(ConnectorErrorCategory.TargetRejected, "Invalid tool arguments."));
        }

        var canned = operation switch
        {
            "open_browser" => new JsonObject { ["sessionId"] = "bs_simulated", ["title"] = "Simulated page", ["finalUrl"] = "https://simulated.invalid/" },
            "get_text" => new JsonObject { ["text"] = "simulated text", ["truncated"] = false },
            "get_attribute" => new JsonObject { ["value"] = "simulated", ["truncated"] = false },
            "get_page_url" => new JsonObject { ["url"] = "https://simulated.invalid/" },
            "element_exists" => new JsonObject { ["exists"] = true },
            "extract_table" => new JsonObject { ["rows"] = new JsonArray(), ["rowCount"] = 0, ["truncated"] = false },
            "take_screenshot" => new JsonObject { ["format"] = "png", ["bytes"] = 0, ["imageRef"] = null },
            _ => new JsonObject { ["succeeded"] = true },
        };
        canned["untrusted"] = true;
        canned["simulated"] = true;
        return Task.FromResult(ToolInvocationResult.Ok(canned.ToJsonString(), false));
    }

    /// <inheritdoc/>
    public Task DisconnectAsync()
    {
        _isConnected = false;
        return Task.CompletedTask;
    }
}
