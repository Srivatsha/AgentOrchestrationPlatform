// File: IBrowserToolRuntime.cs
// The contract between the Runner's tool dispatch and the Browser engine runtime (the same shape as IRelationalToolRuntime). The Runner (PinnedToolBinding via
// DefinitionToolRuntime) holds only this Application interface; the implementation lives in AgentPlatform.BrowserEngine.Infrastructure. The call carries ids and the
// model's raw arguments and nothing else: tenant and run come from the validated run context, the tool version, connection, operation key and fixed parameters from the
// PINNED tool version (BE-C01). It never carries a URL host policy, a profile path, a proxy address or a credential.

namespace AgentPlatform.BrowserEngine.Application.Execution;

/// <summary>One browser tool call to run.</summary>
/// <param name="TenantId">The run's tenant, from the validated run context.</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The graph node id.</param>
/// <param name="ToolVersionId">The pinned tool version.</param>
/// <param name="OperationKey">The tool's effective connector operation key (one of the 24).</param>
/// <param name="DefinitionVersionId">The pinned connector definition version (engine Browser), or null when the tool pins none.</param>
/// <param name="ConnectionId">The pinned connection, or null when the tool pins none.</param>
/// <param name="ToolCredentialTargetType">The credential target type the tool version copied, or null (C19).</param>
/// <param name="ToolCredentialScopeName">The credential scope the tool version copied, or null (C19).</param>
/// <param name="FixedParametersJson">The tool's fixed parameters, or null.</param>
/// <param name="ArgumentsJson">The model's arguments; bound only against the operation's declaration.</param>
/// <param name="ToolMaxRecordsPerCall">The tool's own record cap for extract_table, or null.</param>
/// <param name="Capability">build-capabilities-17b: the capability key (for example browser) when the call is a capability action, else null for a tool call; written to the browser audit events. A key, never a value.</param>
public sealed record BrowserToolCall(
    Guid TenantId, Guid RunId, string NodeId, Guid ToolVersionId, string OperationKey, Guid? DefinitionVersionId, Guid? ConnectionId,
    string? ToolCredentialTargetType, string? ToolCredentialScopeName, string? FixedParametersJson, string ArgumentsJson, int? ToolMaxRecordsPerCall = null, string? Capability = null);

/// <summary>The outcome of one browser tool call.</summary>
/// <param name="ResultJson">The JSON handed to the model on success (always carries "untrusted": true), else null.</param>
/// <param name="ErrorCode">The stable code on failure, else null.</param>
/// <param name="ErrorMessage">Fixed model-safe text on failure, else null.</param>
/// <param name="Refused">True when no browser action was performed.</param>
/// <param name="Retryable">True only for BROWSER_BUSY (BE-C17).</param>
/// <param name="PlatformFault">True when the platform could not provide a working browser for this call (low memory, launch failure, engine not available, audit failure, or a browser that died UNDER a live session): the Runner ends the agent step instead of handing the error to the model. Decided where the outcome is produced, not by code alone: a BROWSER_SESSION_LOST for a call that found no session is false (the model can open a new one).</param>
public sealed record BrowserToolOutcome(string? ResultJson, string? ErrorCode, string? ErrorMessage, bool Refused, bool Retryable = false, bool PlatformFault = false)
{
    /// <summary>True when the call produced a result.</summary>
    public bool IsOk => ResultJson is not null;

    /// <summary>Builds a refusal (no browser action was performed) with the code's fixed text. A refusal is a platform fault only for the codes of <see cref="Domain.BrowserErrorCodes.IsPlatformFault"/>; a BROWSER_SESSION_LOST refusal (no such session for this call) is never one.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The outcome.</returns>
    public static BrowserToolOutcome Refuse(string code) => new(null, code, Domain.BrowserErrorCodes.MessageFor(code), true, Domain.BrowserErrorCodes.IsRetryable(code), Domain.BrowserErrorCodes.IsPlatformFault(code));

    /// <summary>
    /// Builds a failure (a browser action was attempted on a session that existed) with the code's fixed text. BROWSER_SESSION_LOST here means the browser died under a live
    /// session (driver, page or context closed mid-command), which is a platform fault; the registry-miss case is a refusal, built by <see cref="Refuse"/>.
    /// </summary>
    /// <param name="code">The code.</param>
    /// <returns>The outcome.</returns>
    public static BrowserToolOutcome Fail(string code) => new(null, code, Domain.BrowserErrorCodes.MessageFor(code), false, Domain.BrowserErrorCodes.IsRetryable(code),
        Domain.BrowserErrorCodes.IsPlatformFault(code) || string.Equals(code, Domain.BrowserErrorCodes.SessionLost, StringComparison.Ordinal));
}

/// <summary>Runs browser tool calls for the Runner.</summary>
public interface IBrowserToolRuntime
{
    /// <summary>Runs one call.</summary>
    /// <param name="call">The call.</param>
    /// <param name="cancellationToken">Cancellation of the activity.</param>
    /// <returns>The result, or a refusal or failure with a stable code. Never throws for a browser or policy failure.</returns>
    Task<BrowserToolOutcome> RunAsync(BrowserToolCall call, CancellationToken cancellationToken);
}

/// <summary>Closes browser sessions when the run or the node that owns them ends (BE-C42). The Runner's run-end activity calls it; it never throws.</summary>
public interface IBrowserRunLifecycle
{
    /// <summary>Closes every session of a run.</summary>
    /// <param name="runId">The run.</param>
    /// <param name="reason">A fixed reason: runEnd, cancel or failure.</param>
    /// <returns>A task that completes when the sessions are closed.</returns>
    Task CloseRunAsync(Guid runId, string reason);

    /// <summary>Closes the per-node sessions a node opened (and those it opened with closeOnFinish).</summary>
    /// <param name="runId">The run.</param>
    /// <param name="nodeId">The node.</param>
    /// <returns>A task that completes when the sessions are closed.</returns>
    Task CloseNodeAsync(Guid runId, string nodeId);
}
