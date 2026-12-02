// File: IRelationalToolRuntime.cs
// The contract between the Runner's tool dispatch and the Relational engine runtime. The Runner (PinnedToolBinding via DefinitionToolRuntime) holds only
// this Application interface; the implementation lives in AgentPlatform.RelationalEngine.Infrastructure. The call carries ids and the model's raw arguments
// and nothing else: tenant and run come from the validated run context, definition version, connection and operation key from the pinned tool version
// (R26). It never carries a server, a database, a login or a credential.

namespace AgentPlatform.RelationalEngine.Application.Execution;

/// <summary>One relational tool call to run.</summary>
/// <param name="TenantId">The run's tenant, from the validated run context.</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The graph node id.</param>
/// <param name="ToolVersionId">The pinned tool version.</param>
/// <param name="ToolOperationKey">The tool's connector operation key (query, read_table or describe_schema) when the tool names the Relational connector directly, else null for a definition-backed tool whose pinned version is Relational (the manifest operation then decides the kind).</param>
/// <param name="DefinitionVersionId">The pinned connector definition version.</param>
/// <param name="ConnectionId">The pinned connection.</param>
/// <param name="DefinitionOperationKey">The pinned operation key inside the definition manifest.</param>
/// <param name="ToolCredentialTargetType">The credential target type the tool version copied, or null (C19).</param>
/// <param name="ToolCredentialScopeName">The credential scope the tool version copied, or null (C19).</param>
/// <param name="ToolMaxRecordsPerCall">The tool's own record cap, or null.</param>
/// <param name="ArgumentsJson">The model's arguments; bound only against the published declaration.</param>
/// <param name="Capability">build-capabilities-17b: the capability key (sql) when the call is a capability action, else null for a tool call; written to the relational audit records. A key, never a value.</param>
public sealed record RelationalToolCall(
    Guid TenantId, Guid RunId, string NodeId, Guid ToolVersionId, string? ToolOperationKey, Guid DefinitionVersionId, Guid ConnectionId, string DefinitionOperationKey,
    string? ToolCredentialTargetType, string? ToolCredentialScopeName, int? ToolMaxRecordsPerCall, string ArgumentsJson, string? Capability = null);

/// <summary>The outcome of one relational tool call.</summary>
/// <param name="ResultJson">The JSON handed to the model on success (carries "untrusted": true), else null.</param>
/// <param name="ErrorCode">The stable code on failure, else null.</param>
/// <param name="ErrorMessage">Fixed model-safe text on failure, else null.</param>
/// <param name="Refused">True when nothing was sent to a customer database.</param>
/// <param name="Transient">True when a retry of the same call can help (DB_TRANSIENT).</param>
public sealed record RelationalToolOutcome(string? ResultJson, string? ErrorCode, string? ErrorMessage, bool Refused, bool Transient = false)
{
    /// <summary>True when the call produced a result.</summary>
    public bool IsOk => ResultJson is not null;

    /// <summary>Builds a refusal with the code's fixed text.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The outcome.</returns>
    public static RelationalToolOutcome Refuse(string code) => new(null, code, Domain.RelationalErrorCodes.MessageFor(code), true);

    /// <summary>Builds a failure (something was attempted against the database) with the code's fixed text.</summary>
    /// <param name="code">The code.</param>
    /// <returns>The outcome.</returns>
    public static RelationalToolOutcome Fail(string code) => new(null, code, Domain.RelationalErrorCodes.MessageFor(code), false, Domain.RelationalErrorCodes.IsTransient(code));
}

/// <summary>Runs relational tool calls for the Runner.</summary>
public interface IRelationalToolRuntime
{
    /// <summary>Runs one call.</summary>
    /// <param name="call">The call.</param>
    /// <param name="cancellationToken">Cancellation of the activity.</param>
    /// <returns>The result, or a refusal or failure with a stable code. Never throws for a database or policy failure.</returns>
    Task<RelationalToolOutcome> RunAsync(RelationalToolCall call, CancellationToken cancellationToken);
}
