// File: HttpApiInvocationArguments.cs
// The typed shape the HTTP/API connector deserializes ToolInvocationRequest.ArgumentsJson into -
// what a workflow graph author's node configuration actually looks like for an "http.api" node
// once Studio exists to author one. Kept in Application (not Infrastructure) since it is a pure
// data shape with no HttpClient/network dependency, and other Tier 2 chunks (e.g. a future
// Studio property-editor schema generator) may want to reference this shape directly.

namespace AgentPlatform.AgentToolkit.Application.Dtos;

/// <summary>
/// One HTTP call's typed arguments, as authored on an HTTP/API connector node.
/// </summary>
/// <param name="Method">The HTTP method (e.g. "GET", "POST"). Case-insensitive.</param>
/// <param name="Url">The absolute target URL. Validated against the outbound allowlist before any request is sent.</param>
/// <param name="Headers">Optional request headers to attach, beyond whatever the session's connection info already applies (e.g. Authorization).</param>
/// <param name="Body">Optional request body content, sent as-is with a <c>Content-Type</c> the caller is responsible for declaring via <paramref name="Headers"/>.</param>
public sealed record HttpApiInvocationArguments(string Method, string Url, IReadOnlyDictionary<string, string>? Headers, string? Body);
