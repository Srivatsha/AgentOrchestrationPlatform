// File: ToolkitSessionHandleAdapter.cs
// THE resolution to this chunk's headline integration gap, exactly as directed at pre-start
// review: build-agent-toolkit's own AgentPlatform.AgentToolkit.Application.Interfaces.ISessionHandle
// (Guid RunId, string TargetType, bool IsActive, TConnection? GetConnection<TConnection>()) and
// build-agent-runtime's own AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle
// (SessionId Id, RunId RunId [a value object], string TargetType, DateTimeOffset
// CredentialExpiresAt, bool IsOpen, Task<string> ExecuteCommandAsync(...)) are two independently
// designed, incompatible shapes - neither wrong, since component-technical-specification.md never
// fixed this interface's members (see both chunks' own ISessionHandle.cs file headers). Resolved
// here, in THIS chunk's own Infrastructure, with an adapter implementing the TOOLKIT's shape over
// a RUNTIME session - never by editing either already-Approved chunk's files (both are committed;
// editing them would re-open two closed reviews, per the pre-start review's explicit direction).
//
// Mapping:
//   Toolkit.IsActive              <- Runtime.IsOpen
//   Toolkit.RunId (bare Guid)     <- Runtime.RunId.Value (the Runtime side's own strongly-typed wrapper, unwrapped)
//   Toolkit.TargetType            <- Runtime.TargetType (already the same shape on both sides)
//   Toolkit.GetConnection<T>()    <- the Runtime handle's own attached typed payload, read via
//                                    IConnectionPayloadCarrier (HttpApiSessionHandle.cs, this
//                                    project's own concrete Runtime ISessionHandle) - never
//                                    reflection, since this chunk owns both the producing
//                                    Runtime-side handle AND this consuming adapter.
namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using RuntimeSessionHandle = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionHandle;
using ToolkitSessionHandle = AgentPlatform.AgentToolkit.Application.Interfaces.ISessionHandle;

/// <summary>Adapts a real Agent Runtime <see cref="RuntimeSessionHandle"/> to the shape an Agent Toolkit <c>IToolConnector</c> consumes.</summary>
public sealed class ToolkitSessionHandleAdapter : ToolkitSessionHandle
{
    private readonly RuntimeSessionHandle _runtimeHandle;

    /// <summary>Wraps a real, already-open Runtime session handle.</summary>
    /// <param name="runtimeHandle">The Runtime-side handle to adapt - typically an <see cref="HttpApiSessionHandle"/> from this chunk's own <see cref="HttpApiSessionProvider"/>.</param>
    public ToolkitSessionHandleAdapter(RuntimeSessionHandle runtimeHandle)
    {
        _runtimeHandle = runtimeHandle;
    }

    /// <inheritdoc/>
    public Guid RunId => _runtimeHandle.RunId.Value;

    /// <inheritdoc/>
    public string TargetType => _runtimeHandle.TargetType;

    /// <inheritdoc/>
    public bool IsActive => _runtimeHandle.IsOpen;

    /// <summary>
    /// Returns the Runtime handle's attached connection payload, if it both carries one and it is
    /// of the requested type.
    /// </summary>
    /// <typeparam name="TConnection">The connection payload type the calling connector expects (e.g. <c>HttpConnectionInfo</c>).</typeparam>
    /// <returns>The payload, or <c>null</c> if the Runtime handle carries none, or carries a different shape.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Check whether the wrapped Runtime handle implements <see cref="IConnectionPayloadCarrier"/>
    ///    (every Runtime ISessionHandle this chunk itself produces does; a future Runtime-authored
    ///    target type that does not would simply return null here, never throw).
    /// 2. Return its payload as <typeparamref name="TConnection"/> via a safe `as` cast.
    /// </remarks>
    public TConnection? GetConnection<TConnection>() where TConnection : class =>
        (_runtimeHandle as IConnectionPayloadCarrier)?.ConnectionPayload as TConnection;
}
