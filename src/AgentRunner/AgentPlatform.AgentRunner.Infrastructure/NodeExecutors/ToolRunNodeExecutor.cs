// File: ToolRunNodeExecutor.cs
// build-project-connections D4: a tool the run's project may not use (a link refusal from the Runner's gate or the Broker) fails the step as Validation (never retried) with the plain message and the stable code
// in the output. This runs inside the activity; no orchestration step changed.
// The "tool.run" node type: runs one pinned, Published tool version directly, with no model (build-run-tool-step). It is NOT a second
// tool path. The tool is loaded by id for the run's tenant (PinnedToolLoader, same catalog reader as an agent's pinned tools) and then run
// through the SAME PinnedToolBinding an agent.invoke node uses, so every governance rule is the agent path's own and is not repeated here:
//   * availability: ConnectorOperationRule (planned, internal or unknown operations, and a connector with no runtime, are refused with
//     CONNECTOR_NOT_AVAILABLE or OPERATION_NOT_AVAILABLE before any session or socket);
//   * the definition path (DefinitionToolRuntime): definition version Published or Deprecated, connection not archived with an ACTIVE revision,
//     CONNECTION_CHANGED when the revision's credential pair differs from the tool's, manifest hash re-check, origin-checked URL, outbound
//     policy, the session opened with the TOOL VERSION's credential scope;
//   * arguments are validated against the tool's input schema and the operation's parameters, and values the tool FIXED are merged by the
//     request builder and win: an argument naming a fixed parameter is refused, never applied;
//   * the 1,000-record cap (lowered by the connection, the tool and this node's MaxRecords), truncated, and results over 50 records or 64 KiB
//     going to the encrypted artifact store with only a summary and a sample returned.
// The step's input never reaches the tool as anything but schema slots, and the tenant, run and project always come from the validated run
// context, never from properties or arguments.
//
// It runs as a DTF activity (like every executor), so reading the catalog and calling the connection here is replay-safe: the activity's
// recorded result is what replay uses. The orchestrator only evaluates the Arguments lines (pure, in NodeBindings) and schedules the activity;
// no orchestration step was added or changed, so no orchestration version bump is needed.
//
// FAILURE CATEGORIES
//   pin cannot run (missing, other tenant or project, draft, archived tool) ..... Validation (never retried)
//   refused call (operation, connection, arguments, address rules, fixed parameter) ... Validation (never retried)
//   credential could not be checked out .................................... CredentialFailure
//   timeout, connection refused, rate limit ................................ Transient (retried per the node's retry settings)
//   upstream error status ................................................... ToolFailure
//
// NODE OUTPUT (the result envelope): { summary: { rowCount, columns?, artifactUnavailable?, document? }, sample: [...], artifactRef: "<id>"|null, truncated, rowCount }.
// A Documents read_document result carries its document-level facts (status OK or NEEDS_OCR, pageCount, pagesRead, truncated, metadata, message) as
// summary.document, passed through unchanged from the tool result; every other tool's envelope is exactly as before.
// It holds records and fixed codes only: never a URL, a header, a session handle or a credential.
//
// IDEMPOTENCY: not idempotent, for the same reason toolkit.http and agent.invoke are not: a crash before DTF records this activity's result
// re-runs the call on replay. A tool backed by a connector definition is read-only (GET and HEAD only, enforced by the engine), so a retry or
// a replay repeat is harmless. A LEGACY HttpApi tool may be POST, PUT, PATCH or DELETE: for it a would-be Transient failure (timeout, connect
// failure after send, rate limit) is mapped to ToolFailure, so the node's retry policy never repeats a write automatically. A crash replay
// can still re-run it once, which is the same disclosed limit as toolkit.http.
namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using System.Text;
using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentToolkit.Application.Definitions;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using Microsoft.Extensions.Logging;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;

/// <summary>Executor for a <c>"tool.run"</c> node: one direct run of a pinned tool version, through the agent tool-call path.</summary>
public sealed class ToolRunNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "tool.run";

    /// <summary>Code: MaxRecords was set on a tool that is not backed by a connector definition (it has no record cap to lower).</summary>
    public const string MaxRecordsNotSupportedCode = "MAX_RECORDS_NOT_SUPPORTED";

    private readonly PinnedToolLoader _loader;
    private readonly IConnectorRegistry _connectorRegistry;
    private readonly ISessionProvider _sessionProvider;
    private readonly ILogger<ToolRunNodeExecutor> _logger;
    private readonly DefinitionToolRuntime? _definitionRuntime;
    private readonly ReadDocumentRuntime? _documentRuntime;

    /// <summary>Creates the executor.</summary>
    /// <param name="loader">Loads the pinned tool version through the catalog read contract.</param>
    /// <param name="connectorRegistry">Creates connectors by pinned type, for the tool binding.</param>
    /// <param name="sessionProvider">Opens credential-backed sessions, for the tool binding.</param>
    /// <param name="logger">Logger (NLog behind ILogger).</param>
    /// <param name="definitionRuntime">The definition path (null: a definition-backed tool is refused with DEFINITION_RUNTIME_UNAVAILABLE).</param>
    /// <param name="documentRuntime">The built-in document reader (null: a Documents tool is refused with DOCUMENT_RUNTIME_UNAVAILABLE).</param>
    public ToolRunNodeExecutor(
        PinnedToolLoader loader,
        IConnectorRegistry connectorRegistry,
        ISessionProvider sessionProvider,
        ILogger<ToolRunNodeExecutor> logger,
        DefinitionToolRuntime? definitionRuntime = null,
        ReadDocumentRuntime? documentRuntime = null)
    {
        _documentRuntime = documentRuntime;
        _loader = loader;
        _connectorRegistry = connectorRegistry;
        _sessionProvider = sessionProvider;
        _logger = logger;
        _definitionRuntime = definitionRuntime;
    }

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>
    /// Runs the pinned tool version for this node.
    /// </summary>
    /// <param name="context">The node's context; its TenantId and RunId are the only identities used.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The node result, whose output is the result envelope on success.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the node options (literal ToolId and ToolVersionId, resolved Arguments, optional MaxRecords); a bad pin is a Validation failure.
    /// 2. Load exactly that version for the run's tenant and project; unpublished, archived or unreachable is a Validation failure.
    /// 3. Lower the tool's record cap to MaxRecords when the node sets one (never raise it); refuse MaxRecords on a tool with no record cap.
    /// 4. Run the tool through a PinnedToolBinding over exactly that one tool, the agent path's own dispatcher, with the node's arguments.
    /// 5. Map a refusal to Validation, a credential problem to CredentialFailure, a timeout or connect failure to Transient and any other
    ///    failure to ToolFailure; on success shape the tool's result into the envelope.
    /// </remarks>
    public async Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        ToolRunNodeOptions options;
        try
        {
            options = ToolRunNodeOptions.FromProperties(context.Properties);
        }
        catch (InvalidOperationException ex)
        {
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, ex.Message);
        }

        var loaded = await _loader.LoadAsync(context.TenantId, context.RunId, options.ToolId, options.ToolVersionId, cancellationToken).ConfigureAwait(false);
        if (loaded.Tool is null)
        {
            _logger.LogWarning("Node {NodeId}: pinned tool version {ToolVersionId} cannot run: {Code}", context.NodeId, options.ToolVersionId, loaded.Code);
            return Refusal(context.NodeId, loaded.Code!, loaded.Message!);
        }

        var tool = loaded.Tool;
        if (options.MaxRecords is { } maxRecords)
        {
            if (!tool.IsDefinitionBacked)
            {
                return Refusal(context.NodeId, MaxRecordsNotSupportedCode, "MaxRecords applies only to tools backed by a connector definition, so nothing was run.");
            }

            tool = tool with { MaxRecordsPerCall = Math.Min(maxRecords, tool.MaxRecordsPerCall ?? ResultLimits.HardCap) };
        }

        var definitionContext = _definitionRuntime is null ? null : new DefinitionRunContext(context.TenantId, _definitionRuntime, null);
        var documentContext = _documentRuntime is null ? null : new DocumentRunContext(context.TenantId, _documentRuntime);
        var binding = new PinnedToolBinding(new[] { new PinnedTool(tool) }, context.NodeId, _connectorRegistry, _sessionProvider, _logger, definitionContext, documentContext);

        ToolInvocationResult result;
        try
        {
            result = await binding.InvokeAsync(new ToolInvocationRequest(context.RunId, "tool-run-" + context.NodeId, tool.ToolName, options.ArgumentsJson), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Node {NodeId}: tool run raised an unhandled exception.", context.NodeId);
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.Unknown, "The tool run failed unexpectedly.");
        }

        if (!result.Succeeded)
        {
            return MapFailure(context.NodeId, result, IsLegacyWrite(tool));
        }

        string envelope;
        int rowCount;
        bool truncated;
        bool stored;
        try
        {
            (envelope, rowCount, truncated, stored) = BuildEnvelope(result.ResultJson);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            _logger.LogWarning("Node {NodeId}: the tool's result could not be shaped into the envelope.", context.NodeId);
            return NodeResult.Failed(context.NodeId, NodeErrorCategory.ToolFailure, "RESULT_NOT_USABLE: the tool's result is too large or not in a usable shape.");
        }

        _logger.LogInformation(
            "Node {NodeId}: tool {ToolName} v{VersionNumber} returned {RowCount} record(s), truncated={Truncated}, artifact={Stored}.",
            context.NodeId, tool.ToolName, tool.VersionNumber, rowCount, truncated, stored);
        return NodeResult.Succeeded(
            context.NodeId,
            envelope,
            $"Ran tool '{tool.ToolName}' v{tool.VersionNumber}: {rowCount} record(s){(truncated ? ", truncated" : string.Empty)}{(stored ? ", full result stored as an artifact" : string.Empty)}.");
    }

    /// <summary>Builds a Validation failure that carries its stable code in the message and in the output.</summary>
    /// <param name="nodeId">The node.</param>
    /// <param name="code">The stable code.</param>
    /// <param name="message">Fixed text.</param>
    /// <returns>The failed result.</returns>
    private static NodeResult Refusal(string nodeId, string code, string message) =>
        NodeResult.Failed(nodeId, NodeErrorCategory.Validation, $"{code}: {message}", JsonSerializer.Serialize(new { errorCode = code }));

    /// <summary>Maps a failed tool result onto a node failure category.</summary>
    /// <param name="nodeId">The node.</param>
    /// <param name="result">The failed tool result (its body is {error, message}).</param>
    /// <param name="legacyWrite">True for a legacy HttpApi tool whose method is not GET or HEAD: it may have changed something upstream, so it is never retried.</param>
    /// <returns>The failed node result.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the stable code and the fixed message from the body.
    /// 2. Refused (nothing was sent) is Validation and never retried; credential_unavailable is CredentialFailure.
    /// 3. A timeout, TIMEOUT, CONNECT_FAILED or RATE_LIMITED is Transient, except for a legacy write tool, where it is ToolFailure so a write is never repeated
    ///    automatically; every other failure is ToolFailure.
    /// </remarks>
    private static NodeResult MapFailure(string nodeId, ToolInvocationResult result, bool legacyWrite)
    {
        string code = "tool_failed";
        string message = "The tool call failed.";
        try
        {
            using var document = JsonDocument.Parse(result.ResultJson);
            if (document.RootElement.TryGetProperty("error", out var errorElement) && errorElement.ValueKind == JsonValueKind.String)
            {
                code = errorElement.GetString() ?? code;
            }

            if (document.RootElement.TryGetProperty("message", out var messageElement) && messageElement.ValueKind == JsonValueKind.String)
            {
                message = messageElement.GetString() ?? message;
            }
        }
        catch (JsonException)
        {
            // Keep the generic code and text.
        }

        if (result.ErrorKind == ToolInvocationErrorKind.LinkRefused)
        {
            // build-project-connections D4: the project has no usable link to the tool's connection. Validation (never retried), the plain message as the node error, the stable code in the output.
            return NodeResult.Failed(nodeId, NodeErrorCategory.Validation, message, JsonSerializer.Serialize(new { errorCode = code }));
        }

        var category = result.ErrorKind == ToolInvocationErrorKind.Refused
            ? NodeErrorCategory.Validation
            : code == "credential_unavailable"
                ? NodeErrorCategory.CredentialFailure
                : !legacyWrite && (result.ErrorKind is ToolInvocationErrorKind.Timeout or ToolInvocationErrorKind.Transient || code is "TIMEOUT" or "CONNECT_FAILED" or "RATE_LIMITED")
                    ? NodeErrorCategory.Transient
                    : NodeErrorCategory.ToolFailure;
        return NodeResult.Failed(nodeId, category, $"{code}: {message}", JsonSerializer.Serialize(new { errorCode = code }));
    }

    /// <summary>Tells whether a tool is a legacy HttpApi tool whose configured method can change data upstream (anything but GET or HEAD).</summary>
    /// <param name="tool">The loaded tool.</param>
    /// <returns>True for a legacy HttpApi tool with a non-GET/HEAD method, or whose method cannot be read (treated as a write, the safe side).</returns>
    /// <remarks>
    /// Steps:
    /// 1. A definition-backed tool is read-only (GET and HEAD, enforced by the engine): false.
    /// 2. A connector type other than HttpApi is not a request tool: false.
    /// 3. Read "method" from the operation config; GET or HEAD is false, anything else (or unreadable) is true.
    /// </remarks>
    private static bool IsLegacyWrite(ToolVersionDefinition tool)
    {
        if (tool.IsDefinitionBacked || !string.Equals(tool.ConnectorType, "HttpApi", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            using var config = JsonDocument.Parse(tool.OperationConfigJson);
            var method = config.RootElement.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
            return !string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) && !string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return true;
        }
    }

    /// <summary>Copies the read_document facts object, when the tool result has one, into the summary being written.</summary>
    /// <param name="writer">The writer, positioned inside the summary object.</param>
    /// <param name="root">The tool result.</param>
    private static void WriteDocumentFacts(Utf8JsonWriter writer, JsonElement root)
    {
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("document", out var document) && document.ValueKind == JsonValueKind.Object)
        {
            writer.WritePropertyName("document");
            document.WriteTo(writer);
        }
    }

    /// <summary>Shapes the tool's result JSON into the node's result envelope.</summary>
    /// <param name="resultJson">What the tool path returned: inline {rowCount, truncated, records}, a summary {columns, rowCount, truncated, sample, artifactId}, or a connector's own output.</param>
    /// <returns>The envelope text, the row count, whether it was truncated and whether the full result is in the artifact store.</returns>
    /// <exception cref="InvalidOperationException">The connector's own output is larger than an inline result may be.</exception>
    /// <remarks>
    /// Steps:
    /// 1. An inline definition result: its records are the sample, there is no artifact.
    /// 2. A summary result: its sample is the sample, its artifactId (or null, with artifactUnavailable) is the artifactRef, its columns go in the summary.
    /// 3. Anything else is a legacy connector's output: one record, and refused when over the inline byte limit (it has no artifact path).
    /// 4. In forms 1 and 2, a "document" object on the tool result (read_document) is copied into the summary unchanged.
    /// </remarks>
    private static (string Envelope, int RowCount, bool Truncated, bool Stored) BuildEnvelope(string resultJson)
    {
        using var document = JsonDocument.Parse(resultJson);
        var root = document.RootElement;
        using var stream = new MemoryStream();
        int rowCount;
        var truncated = false;
        var stored = false;
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("records", out var records) && root.TryGetProperty("rowCount", out var inlineCount))
            {
                rowCount = inlineCount.GetInt32();
                truncated = root.TryGetProperty("truncated", out var flag) && flag.ValueKind == JsonValueKind.True;
                writer.WriteStartObject("summary");
                writer.WriteNumber("rowCount", rowCount);
                WriteDocumentFacts(writer, root);
                writer.WriteEndObject();
                writer.WritePropertyName("sample");
                records.WriteTo(writer);
                writer.WriteNull("artifactRef");
            }
            else if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("sample", out var sample) && root.TryGetProperty("rowCount", out var summaryCount))
            {
                rowCount = summaryCount.GetInt32();
                truncated = root.TryGetProperty("truncated", out var flag) && flag.ValueKind == JsonValueKind.True;
                writer.WriteStartObject("summary");
                writer.WriteNumber("rowCount", rowCount);
                if (root.TryGetProperty("columns", out var columns))
                {
                    writer.WritePropertyName("columns");
                    columns.WriteTo(writer);
                }

                if (root.TryGetProperty("artifactUnavailable", out var unavailable) && unavailable.ValueKind == JsonValueKind.String)
                {
                    writer.WriteString("artifactUnavailable", unavailable.GetString());
                }

                WriteDocumentFacts(writer, root);
                writer.WriteEndObject();
                writer.WritePropertyName("sample");
                sample.WriteTo(writer);
                if (root.TryGetProperty("artifactId", out var artifactId) && artifactId.ValueKind == JsonValueKind.String)
                {
                    stored = true;
                    writer.WriteString("artifactRef", artifactId.GetString());
                }
                else
                {
                    writer.WriteNull("artifactRef");
                }
            }
            else
            {
                if (Encoding.UTF8.GetByteCount(resultJson) > ResultLimits.InlineBytes)
                {
                    throw new InvalidOperationException("The connector output is larger than an inline result may be.");
                }

                rowCount = 1;
                writer.WriteStartObject("summary");
                writer.WriteNumber("rowCount", 1);
                writer.WriteEndObject();
                writer.WritePropertyName("sample");
                writer.WriteStartArray();
                root.WriteTo(writer);
                writer.WriteEndArray();
                writer.WriteNull("artifactRef");
            }

            writer.WriteBoolean("truncated", truncated);
            writer.WriteNumber("rowCount", rowCount);
            writer.WriteEndObject();
        }

        return (Encoding.UTF8.GetString(stream.ToArray()), rowCount, truncated, stored);
    }
}
