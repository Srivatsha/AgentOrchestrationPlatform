// File: ApprovalTaskService.cs
// The concrete IApprovalTaskService - the use-case-level facade composing the SRP-segregated
// IApprovalTaskStore/INotificationDispatcher/IApprovalAuthorizationService/IWorkflowEventPublisher
// ports (component-technical-specification.md §5's SOLID section). This is the ONLY class in the
// whole component that calls more than one of those ports together; every port itself stays
// single-purpose.
//
// ResolveAsync's ordering is deliberate and load-bearing for this chunk's Definition of Done:
// 1. FindByIdAsync (tenant-checked read) - NOT the race-guarded step; used only to learn the
//    task's RunId/tenant/AssigneeRule so authorization can be checked BEFORE ever attempting the
//    conditional update. Both racing callers may read the same Pending snapshot here - that's
//    fine, because neither this read nor the authorization check that follows mutates anything.
// 2. Project-membership check (hidden == missing), then the authorization check, against the snapshot read in step 1.
// 3. TryResolveAsync - the ONE atomic, conditional UPDATE statement that actually decides who
//    wins a genuine race. This is what step 1's read is explicitly NOT allowed to substitute for.
// 4. Only on ApprovalResolutionOutcome.Resolved does this publish the workflow event - a caller
//    that loses the race (AlreadyResolved) never re-signals an orchestration someone else's
//    resolution already resumed.

namespace AgentPlatform.ApprovalsHitl.Application.Services;

using Microsoft.Extensions.Logging;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.Exceptions;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>The concrete <see cref="IApprovalTaskService"/>.</summary>
public sealed class ApprovalTaskService : IApprovalTaskService
{
    private readonly IApprovalTaskStore _store;
    private readonly INotificationDispatcher _dispatcher;
    private readonly IApprovalAuthorizationService _authorizationService;
    private readonly IWorkflowEventPublisher _eventPublisher;
    private readonly IApprovalProjectAccess _projectAccess;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ApprovalTaskService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="store">Persistence port for <c>hitl.ApprovalTasks</c>.</param>
    /// <param name="dispatcher">Notification fan-out port.</param>
    /// <param name="authorizationService">Resolve-permission check port.</param>
    /// <param name="eventPublisher">Port signaling the paused orchestration.</param>
    /// <param name="projectAccess">Project-membership scope port; a task in a project the resolver cannot reach is reported as not found.</param>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public ApprovalTaskService(
        IApprovalTaskStore store,
        INotificationDispatcher dispatcher,
        IApprovalAuthorizationService authorizationService,
        IWorkflowEventPublisher eventPublisher,
        IApprovalProjectAccess projectAccess,
        TimeProvider timeProvider,
        ILogger<ApprovalTaskService> logger)
    {
        _store = store;
        _dispatcher = dispatcher;
        _authorizationService = authorizationService;
        _eventPublisher = eventPublisher;
        _projectAccess = projectAccess;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 0a. The run must belong to the acting (service-token) tenant; a foreign or missing run throws ApprovalRunNotFoundException (the same 404).
    /// 0. If the same run and node already has a Pending task, return it (idempotent create).
    /// 1. Parse and validate the request's AssigneeRule text; construct a new Pending
    ///    ApprovalTask with its SlaDeadline computed from the injected clock.
    /// 2. Insert the row - this alone is this method's success condition.
    /// 3. Dispatch notifications. DispatchAsync is documented to never throw; this call is still
    ///    wrapped in its own try/catch as defense in depth, so even a defect in that contract can
    ///    never turn into a failed task creation - satisfying the Deliverables' "task creation
    ///    never fails because a notification channel is down" for real, not just by convention.
    /// 4. Return the new task's id regardless of how step 3 went.
    /// </remarks>
    public async Task<ApprovalTaskId> CreateAsync(CreateApprovalTaskRequest request)
    {
        var assigneeRule = AssigneeRule.Parse(request.AssigneeRule);

        // Acting tenant (spec section 20): the caller acts for exactly one tenant; the run must be that tenant's. A foreign
        // run and a missing run are the same answer, so a service token cannot write into another tenant.
        if (!await _store.RunBelongsToActingTenantAsync(request.RunId).ConfigureAwait(false))
        {
            throw new ApprovalRunNotFoundException(request.RunId);
        }

        // Idempotent: a second delivery of the same gate (same run, same node, still Pending) returns the
        // task already waiting instead of raising a duplicate. A node revisited after its earlier task was
        // resolved or cancelled is not Pending, so it correctly gets a new task.
        var existing = await _store.FindPendingForNodeAsync(request.RunId, request.NodeId).ConfigureAwait(false);
        if (existing is not null)
        {
            _logger.LogInformation("Approval task {ApprovalTaskId} for run {RunId} node {NodeId} is already pending; not creating a duplicate.", existing.ApprovalTaskId, request.RunId, request.NodeId);
            return existing.ApprovalTaskId;
        }

        var now = _timeProvider.GetUtcNow();
        var task = ApprovalTask.Create(request.RunId, request.NodeId, assigneeRule, request.SlaWindow, now);

        await _store.InsertAsync(task).ConfigureAwait(false);

        try
        {
            var tenantId = await _store.GetOwningTenantIdAsync(task.RunId).ConfigureAwait(false);
            await _dispatcher.DispatchAsync(task, tenantId, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Defense in depth beyond INotificationDispatcher's own "never throws" contract - see
            // this file's header. The task already exists; a notification-path defect must never
            // surface as a CreateAsync failure.
            _logger.LogError(ex, "Notification dispatch failed for approval task {ApprovalTaskId}; the task itself was created successfully.", task.ApprovalTaskId);
        }

        return task.ApprovalTaskId;
    }

    /// <inheritdoc />
    public async Task<int> CancelForRunAsync(RunId runId)
    {
        if (!await _store.RunBelongsToActingTenantAsync(runId).ConfigureAwait(false))
        {
            throw new ApprovalRunNotFoundException(runId);
        }

        var closed = await _store.CancelPendingForRunAsync(runId, _timeProvider.GetUtcNow()).ConfigureAwait(false);
        _logger.LogInformation("Closed {ClosedCount} pending approval task(s) of cancelled run {RunId}.", closed, runId);
        return closed;
    }

    /// <inheritdoc />
    public async Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment)
    {
        var task = await _store.FindByIdAsync(taskId).ConfigureAwait(false)
            ?? throw new ApprovalTaskNotFoundException(taskId);

        var tenantId = await _store.GetOwningTenantIdAsync(task.RunId).ConfigureAwait(false);

        // Project membership (build-admin-users): a task in a project the resolver is not a member of (and is
        // not Admin for) is reported exactly like a missing task, before any assignee/role check.
        var projectId = await _store.GetProjectIdAsync(task.RunId).ConfigureAwait(false);
        var scope = await _projectAccess.GetScopeAsync(tenantId, resolver.Value, CancellationToken.None).ConfigureAwait(false);
        if (!scope.AllowsOrUnassigned(projectId))
        {
            throw new ApprovalTaskNotFoundException(taskId);
        }

        var authorized = await _authorizationService.CanResolveAsync(task, tenantId, resolver, CancellationToken.None).ConfigureAwait(false);
        if (!authorized)
        {
            throw new ApprovalAuthorizationException(taskId, resolver);
        }

        var resolvedAt = _timeProvider.GetUtcNow();
        var outcome = await _store.TryResolveAsync(taskId, decision, resolver, comment, resolvedAt).ConfigureAwait(false);

        switch (outcome)
        {
            case ApprovalResolutionOutcome.Resolved:
                await _eventPublisher.PublishApprovalResolvedAsync(task.RunId, taskId, decision, CancellationToken.None).ConfigureAwait(false);
                break;
            case ApprovalResolutionOutcome.AlreadyResolved:
                throw new TaskAlreadyResolvedException(taskId);
            case ApprovalResolutionOutcome.NotFound:
                throw new ApprovalTaskNotFoundException(taskId);
            default:
                throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "Unknown ApprovalResolutionOutcome.");
        }
    }
}
