// File: AgentDelegationAudit.cs
// build-agents-as-tools (queue step 17.1b-1; owner audit rule 2026-11-18). The event type agent.delegated (category "agents") and its writer over the shared platform audit (IAuditWriter): ONE record for every delegated call,
// granted and refused alike. Granted means the gates passed and the callee is about to run; Denied carries the refusal code (DELEGATION_CYCLE, DELEGATION_DEPTH, AGENT_INPUT_MISMATCH, BUDGET_EXHAUSTED, ...) as the reason.
// An admitted call that then FAILED gets one closing record with outcome Error and the real cause as the reason (CALLEE_LOGIN_REFUSED, CALLEE_ITERATION_LIMIT, AGENT_OUTPUT_MISMATCH, TIMED_OUT, AGENT_REPORTED_FAILED, ...).
// Attributes: callerAgentId, callerAgentVersionId, calleeAgentId, calleeAgentVersionId, kind, depth. Tenant, project, run and node are typed columns. NEVER a prompt, an input, an output, a secret, a vault path or a key id.
// The caller is the Runner's registered service client acting for the run's tenant, built explicitly because an activity has no HTTP request. The write is best effort here: a failed append is logged by type and never fails
// the step (the call row in execution.RunAgentCalls is the durable record of the same call).

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>The event type of a delegated call.</summary>
public sealed class AgentDelegationAuditEventTypes : IAuditEventTypeProvider
{
    /// <summary>The category.</summary>
    public const string Category = "agents";

    /// <summary>An agent called another agent (granted, or refused with a code).</summary>
    public const string Delegated = "agent.delegated";

    /// <inheritdoc/>
    public IEnumerable<AuditEventTypeDefinition> Definitions { get; } = new[]
    {
        AuditEventTypeDefinition.Of(
            Delegated,
            Category,
            AuditAttributeSpec.Identifier("callerAgentId", loggable: true),
            AuditAttributeSpec.Identifier("callerAgentVersionId", loggable: true),
            AuditAttributeSpec.Identifier("calleeAgentId", loggable: true),
            AuditAttributeSpec.Identifier("calleeAgentVersionId", loggable: true),
            AuditAttributeSpec.Text("kind", 30, loggable: true),
            AuditAttributeSpec.Integer("depth", loggable: true)),
    };
}

/// <summary>Writes agent.delegated through the shared audit writer.</summary>
public sealed class AgentDelegationAudit : IAgentDelegationAudit
{
    private readonly IAuditWriter _writer;
    private readonly AuditCallerContextBuilder _contexts;
    private readonly string _clientId;
    private readonly ILogger<AgentDelegationAudit> _logger;

    /// <summary>Creates the writer.</summary>
    /// <param name="writer">The shared audit writer.</param>
    /// <param name="contexts">Builds the explicit caller context (no HTTP request exists in the worker).</param>
    /// <param name="serviceAuth">The Runner's service-auth settings (the registered client id).</param>
    /// <param name="logger">Logs a failed write by type only.</param>
    public AgentDelegationAudit(IAuditWriter writer, AuditCallerContextBuilder contexts, IOptions<ServiceAuthOptions> serviceAuth, ILogger<AgentDelegationAudit> logger)
    {
        _writer = writer;
        _contexts = contexts;
        _clientId = serviceAuth.Value.ClientId;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build the explicit caller context: the Runner's service client for the run's tenant, correlated by the run id.
    /// 2. Append the event: Granted without a reason, Denied with the refusal code, or Error with the failure code (a closing record of an admitted call that failed); tenant, project, run and node are typed.
    /// 3. A failed append is logged by exception type (never by message) and swallowed.
    /// </remarks>
    public async Task RecordAsync(AgentDelegationAuditRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var auditEvent = new AuditEvent
        {
            Category = AgentDelegationAuditEventTypes.Category,
            EventType = AgentDelegationAuditEventTypes.Delegated,
            Outcome = record.RefusalCode is null ? AuditOutcome.Granted : record.Failed ? AuditOutcome.Error : AuditOutcome.Denied,
            ReasonCode = record.RefusalCode,
            TenantId = record.TenantId,
            ProjectId = record.ProjectId,
            RunId = record.RunId,
            NodeId = record.NodeId,
            Caller = _contexts.ForService(_clientId, record.TenantId, record.RunId.ToString("D")),
            Attributes = new Dictionary<string, object?>
            {
                ["callerAgentId"] = record.CallerAgentId,
                ["callerAgentVersionId"] = record.CallerAgentVersionId,
                ["calleeAgentId"] = record.CalleeAgentId,
                ["calleeAgentVersionId"] = record.CalleeAgentVersionId,
                ["kind"] = record.Kind,
                ["depth"] = record.Depth,
            },
        };
        try
        {
            await _writer.AppendAsync(auditEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError("The agent.delegated audit event could not be written ({FailureType}); the step is not affected.", EmailSendAudit.Describe(ex));
        }
    }
}

/// <summary>The fail-closed audit of a host that composed no platform audit (AddRunnerAuditing replaces it): a Granted record throws, so no agent is ever called without a record; a refusal writes nothing (the call does not happen anyway).</summary>
public sealed class UnavailableAgentDelegationAudit : IAgentDelegationAudit
{
    /// <inheritdoc/>
    /// <remarks>Steps: a record without a refusal code is a grant and throws InvalidOperationException (the step then fails before any call row or callee run); a refusal is dropped.</remarks>
    public Task RecordAsync(AgentDelegationAuditRecord record, CancellationToken cancellationToken) =>
        record.RefusalCode is null ? throw new InvalidOperationException("No platform audit is configured for agent delegation.") : Task.CompletedTask;
}
