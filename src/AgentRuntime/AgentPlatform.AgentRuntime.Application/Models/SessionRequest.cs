// File: SessionRequest.cs
// The input to ISessionProvider.OpenAsync, exactly as component-technical-specification.md §6
// names it. Deliberately generic across every future target type (mainframe, thick client,
// server): target-specific connection details (host/port for a TCP-style target, a terminal
// address for a mainframe, etc.) live in the open-ended Properties bag rather than as typed
// fields here, so adding a new ISessionProvider implementation never requires widening this
// shared request shape (ties to §6's OCP text).

namespace AgentPlatform.AgentRuntime.Application.Models;

using AgentPlatform.AgentRuntime.Domain.ValueObjects;

/// <summary>
/// What a caller (Agent Runner/Executor, via an INodeExecutor) supplies to open a session.
/// </summary>
/// <param name="RunId">The run this session is opened on behalf of.</param>
/// <param name="NodeId">
/// The workflow node this session serves - required because <c>security.SessionRecordingIndex</c>
/// records recordings per (RunId, NodeId), not just per run.
/// </param>
/// <param name="TargetType">The kind of target system (e.g. <c>"server-tcp"</c>).</param>
/// <param name="ScopeName">The named credential scope to check out for this session (e.g. <c>"connect"</c>).</param>
/// <param name="RequestedCredentialTtl">
/// An optional caller-requested credential TTL. <see langword="null"/> means "use the
/// Credential Broker's configured default." Always subject to the Broker's own hard maximum.
/// </param>
/// <param name="RecordingRequired">
/// Whether the target's policy requires session recording to start before any command is
/// issued. When <see langword="false"/>, no recording is started at all - matching §6's "if the
/// target's policy requires it" qualifier.
/// </param>
/// <param name="ConnectionId">
/// build-connection-wizard: the connector connection whose Active revision the credential is for (HttpApi). The Credential Broker loads it in the token's tenant and derives the
/// destination host from it (the credential goes only to that approved destination); it is required when any connection revision of the tenant references the scope. Null for every other target type.
/// </param>
/// <param name="OperationKey">build-project-connections D4: the connection operation the call is for (HttpApi), sent with the lease so the Broker can check it against a Selected project link. Null when none applies.</param>
/// <param name="Properties">
/// Target-type-specific connection details (e.g. <c>"Host"</c>/<c>"Port"</c> for a TCP-style
/// target). Never a place for raw credential material - the actual secret is obtained
/// exclusively via <see cref="Interfaces.ICredentialBrokerClient"/>, never carried in this bag.
/// </param>
public sealed record SessionRequest(
    RunId RunId,
    string NodeId,
    string TargetType,
    string ScopeName,
    TimeSpan? RequestedCredentialTtl,
    bool RecordingRequired,
    IReadOnlyDictionary<string, string> Properties,
    Guid? ConnectionId = null,
    string? OperationKey = null);
