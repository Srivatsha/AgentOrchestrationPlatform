// File: the Harness-side mirror of component-technical-specification.md §10's
// ToolInvocationRequest - the argument type IToolConnector.InvokeAsync already fixes. Defined
// here (rather than referencing the Toolkit's own Application assembly, which would violate this
// chunk's own Do-not list: "do not let this component invoke a connector directly") so
// IToolInvoker's signature matches §10's already-fixed shape exactly while still depending on
// nothing but this component's own Application layer.

namespace AgentPlatform.AgentHarness.Application.Models;

/// <summary>
/// One tool call to dispatch through <see cref="Interfaces.IToolInvoker"/>, mirroring
/// component-technical-specification.md §10's <c>ToolInvocationRequest</c> shape.
/// </summary>
/// <param name="RunId">The orchestration run this call belongs to, for session/credential scoping at the Toolkit.</param>
/// <param name="ToolCallId">Matches the originating <see cref="Domain.ValueObjects.ParsedToolCall.ToolCallId"/>.</param>
/// <param name="ToolName">The tool/connector capability to invoke.</param>
/// <param name="ArgumentsJson">The call's arguments as a JSON object string.</param>
public sealed record ToolInvocationRequest(Guid RunId, string ToolCallId, string ToolName, string ArgumentsJson);
