// File: HttpConnectionInfo.cs
// The connection payload shape an ISessionHandle is expected to carry for any HTTP-based
// connector (see ISessionHandle.cs's file header for why this shape is defined here rather than
// in the not-yet-built build-agent-runtime). Kept minimal and additive on purpose - Agent
// Runtime attaches whatever a given target's credential material requires here rather than the
// connector managing its own credential lookup (this component's "Do not" list).

namespace AgentPlatform.AgentToolkit.Application.Dtos;

/// <summary>
/// The HTTP-specific connection state Agent Runtime attaches to a session before handing it to
/// an HTTP-based connector: an optional fixed base address, and any already-checked-out
/// authorization material to attach to every outbound request.
/// </summary>
/// <param name="BaseAddress">An optional fixed base address every request is resolved against; null when a node always supplies an absolute URL.</param>
/// <param name="AuthorizationHeaderValue">The full value for the <c>Authorization</c> request header (e.g. "Bearer &lt;token&gt;"), already checked out by Runtime via the Credential Broker; null if this target requires no authorization header.</param>
public sealed record HttpConnectionInfo(Uri? BaseAddress, string? AuthorizationHeaderValue);
