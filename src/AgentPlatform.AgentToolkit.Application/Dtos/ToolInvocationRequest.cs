// File: ToolInvocationRequest.cs
// Use-case input shape for IToolConnector.InvokeAsync, independent of the Api layer's wire
// format (there is no Api layer in this component - see this component's own README note on
// why it ships as a library) and independent of whatever wire shape build-agent-runner-executor
// eventually uses to call into a connector.

namespace AgentPlatform.AgentToolkit.Application.Dtos;

/// <summary>
/// One tool call a workflow node asks a connected connector to perform.
/// </summary>
/// <param name="RunId">The run this invocation belongs to — used for correlation in logs, never for authorization (that already happened when the session was opened).</param>
/// <param name="NodeId">The workflow graph node that issued this call, for correlation in logs and in <c>execution.NodeExecutionLog</c>-style projections.</param>
/// <param name="ArgumentsJson">The node's typed arguments, serialized as JSON. A connector deserializes this into its own strongly-typed arguments shape (e.g. <c>HttpApiInvocationArguments</c> for the HTTP/API connector).</param>
public sealed record ToolInvocationRequest(Guid RunId, string NodeId, string ArgumentsJson);
