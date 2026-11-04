// File: RunCleanupActivity.cs
// The DTF activity a cancelled top-level run schedules to clean up in the execution plane
// (component-technical-specification.md section 22). The Gateway never does this: it must not call into
// the execution plane, and the Credential Broker and Runtime are only reachable from here.
//
// What it closes: the run's pending approval tasks, through the Approvals API with a service token
// scoped to the run's tenant (IApprovalTaskService.CancelForRunAsync). A late approval on a closed task
// is refused with the same 409 as a double resolve.
//
// What it does not need to close - and why (see WorkflowOrchestration.CleanUpCancelledRunAsync):
// credential leases and runtime sessions. Every node executor opens its session inside its own activity
// and closes it, which revokes the lease, in a finally block before the activity returns, and the cancel
// check only runs between activities, so no session of a cancelled run is open when cleanup starts. There
// is no run-level lease or session registry to sweep, and none was added.
//
// Idempotent: a retry after a transient failure, or a replay, closes nothing the second time.

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using DurableTask.Core;

using Microsoft.Extensions.Logging;

/// <summary>Input to <see cref="RunCleanupActivity"/>.</summary>
/// <param name="RunId">The cancelled run (also the id its approval tasks are filed under).</param>
/// <param name="TenantId">The run's tenant; the service token is scoped to it.</param>
public sealed record RunCleanupRequest(Guid RunId, Guid TenantId);

/// <summary>Result of <see cref="RunCleanupActivity"/>.</summary>
/// <param name="ApprovalTasksClosed">How many pending approval tasks were closed.</param>
public sealed record RunCleanupResult(int ApprovalTasksClosed);

/// <summary>Closes what a cancelled run left open.</summary>
public sealed class RunCleanupActivity : AsyncTaskActivity<RunCleanupRequest, RunCleanupResult>
{
    private readonly IApprovalTaskService _approvalTaskService;
    private readonly ILogger<RunCleanupActivity> _logger;

    /// <summary>Creates the activity.</summary>
    /// <param name="approvalTaskService">The Runner's Approvals API client (service-token authenticated).</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public RunCleanupActivity(IApprovalTaskService approvalTaskService, ILogger<RunCleanupActivity> logger)
    {
        _approvalTaskService = approvalTaskService;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task<RunCleanupResult> ExecuteAsync(TaskContext context, RunCleanupRequest request)
    {
        using var tenantScope = ServiceCallScope.ForTenant(request.TenantId);
        var closed = await _approvalTaskService.CancelForRunAsync(new RunId(request.RunId)).ConfigureAwait(false);
        _logger.LogInformation("Cleanup of cancelled run {RunId}: closed {Closed} pending approval task(s).", request.RunId, closed);
        return new RunCleanupResult(closed);
    }
}
