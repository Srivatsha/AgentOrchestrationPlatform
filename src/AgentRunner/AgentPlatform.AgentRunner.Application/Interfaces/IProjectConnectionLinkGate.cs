// File: IProjectConnectionLinkGate.cs
// The Runner's EARLY project link check (build-project-connections D4, D9 SE-P13): before any connection-backed tool call runs (HTTP definition, relational or browser, whether an agent's tool call or a
// tool.run step), the Runner asks whether the run's project has an approved link to the connection the tool pins, whether a "Only what I pick" link lists the pinned operation, and whether the link's login
// was replaced on the connection. A refusal sends nothing and requests no lease, and the step FAILS with a plain message (it is not handed to the model and not retried). The Credential Broker remains
// the authority for WHICH login is issued; this gate gives the early, plain error and is the only enforcement for a connection that has no credential.
//   * The project comes from the run (IRunAttributionReader), never from arguments; the link is read FRESH on every call (no cache): a removed link refuses the very next call.
//   * A run outside a project matches only the link whose ProjectId IS NULL, never "any link".
// Called from activity-side code only (the tool runtime inside a node-execution activity), never from replayed orchestration code.

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>The outcome of the project link check.</summary>
public enum ProjectLinkGateResult
{
    /// <summary>The project has an approved link that allows the call.</summary>
    Allowed,

    /// <summary>No live link with an Approved revision for (the run's project, the connection): PROJECT_NOT_LINKED.</summary>
    NotLinked,

    /// <summary>The link grants only picked operations and the pinned operation is not among them (or the tool pins none): OPERATION_NOT_ALLOWED.</summary>
    OperationNotAllowed,

    /// <summary>The link's login is a pair the connection replaced (SE-P07), or the link has no login on a connection that has one: LINK_LOGIN_INVALID.</summary>
    LoginInvalid,

    /// <summary>
    /// build-project-connections-b L2 (owner revision 2026-11-27, defence in depth): the connection is a Relational one and the newest completed write-rights check of THIS link's login, for the
    /// connection's current Active destination, says the login can change data: WRITABLE_LOGIN_NOT_ALLOWED. No evidence, a read-only or unknown result, or evidence for another pair or destination does NOT refuse (carried-over links keep running).
    /// </summary>
    WritableLogin,

    /// <summary>build-send-email-step: the operation is email.send and the approved link revision does not carry the separate "Send email" permission: SEND_NOT_ALLOWED.</summary>
    SendNotAllowed,
}

/// <summary>The decision of the gate, with the facts the refusal message needs.</summary>
/// <param name="Result">The outcome.</param>
/// <param name="ConnectionName">The connection's name (for the plain message), or null when the connection could not be read.</param>
/// <param name="ProjectId">The run's project (null outside a project); recorded in the refusal audit.</param>
public sealed record ProjectLinkGateDecision(ProjectLinkGateResult Result, string? ConnectionName, Guid? ProjectId)
{
    /// <summary>True when the call may go on.</summary>
    public bool IsAllowed => Result == ProjectLinkGateResult.Allowed;
}

/// <summary>Checks the run's project link to a connection, fresh on every call.</summary>
public interface IProjectConnectionLinkGate
{
    /// <summary>Checks one call.</summary>
    /// <param name="tenantId">The run's tenant (from the validated run context).</param>
    /// <param name="runId">The run; its project is read from the platform's rows.</param>
    /// <param name="connectionId">The connection the tool pins.</param>
    /// <param name="operationKey">The operation key the tool pins (null when none).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The decision. A failure to read the link or the run is NotLinked (fail closed), never Allowed.</returns>
    Task<ProjectLinkGateDecision> CheckAsync(Guid tenantId, Guid runId, Guid connectionId, string? operationKey, CancellationToken cancellationToken);
}

/// <summary>The facts of one refused call, for the best-effort audit record.</summary>
/// <param name="TenantId">The run's tenant.</param>
/// <param name="ProjectId">The run's project, or null.</param>
/// <param name="RunId">The run.</param>
/// <param name="NodeId">The workflow node.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="OperationKey">The pinned operation key, or null.</param>
/// <param name="ToolVersionId">The pinned tool version.</param>
/// <param name="ReasonCode">PROJECT_NOT_LINKED, OPERATION_NOT_ALLOWED or LINK_LOGIN_INVALID.</param>
/// <param name="Capability">The capability key when a capability action (not a tool) was refused; null for a tool.</param>
public sealed record ProjectLinkRefusal(Guid TenantId, Guid? ProjectId, Guid RunId, string NodeId, Guid ConnectionId, string? OperationKey, Guid ToolVersionId, string ReasonCode, string? Capability = null);

/// <summary>Records a link refusal in the platform audit (best effort: a failed write never changes the refusal).</summary>
public interface IProjectLinkRefusalAudit
{
    /// <summary>Records one refusal; never throws.</summary>
    /// <param name="refusal">The facts (no username, password, vault path, pair or key id).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task RecordAsync(ProjectLinkRefusal refusal, CancellationToken cancellationToken = default);
}
