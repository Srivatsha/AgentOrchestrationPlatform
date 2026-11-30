// File: InProcessApprovalTaskService.cs
// The Gateway's IApprovalTaskService port (resolve a task, list the ids the caller may see), implemented IN PROCESS over the
// Approvals component's Application services. It replaces the old HTTP adapter (HttpApprovalTaskService), so the
// Gateway-to-Approvals hop no longer crosses the network: no base address, no forwarded bearer token, no HTTP timeout or
// circuit breaker, because there is no outbound call to degrade.
//
// WHO IS ACTING comes only from the validated CALLER PRINCIPAL of this request (ICallerPrincipalAccessor), never from a
// request value and never from the resolver argument of the port (which the port documents as "for logging only"). A request
// with no user principal is refused. The tenant is the ambient tenant the Approvals stores already filter by (resolved from the
// same validated token earlier in the pipeline). The Approvals service therefore applies exactly the rules it applied over
// HTTP: project membership (a task in a project the caller cannot reach is "not found"), then the assignee rule, then the
// atomic resolve that wins a race.
//
// Status mapping is the same one the HTTP adapter used: task not found -> ApprovalTaskNotFoundException, not authorized ->
// ApprovalNotPermittedException, already resolved -> TaskAlreadyResolvedException (all Gateway Domain exceptions that
// ApprovalsController already maps to 404/403/409).

namespace AgentPlatform.PlatformApi.InProcess;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.Security.Principals;

using GatewayDecision = AgentPlatform.WebApiGateway.Domain.Enums.ApprovalDecision;
using GatewayExceptions = AgentPlatform.WebApiGateway.Domain.Exceptions;
using GatewayIds = AgentPlatform.WebApiGateway.Domain.ValueObjects;
using GatewayPort = AgentPlatform.WebApiGateway.Application.Interfaces;
using HitlApplication = AgentPlatform.ApprovalsHitl.Application.Interfaces;
using HitlDecision = AgentPlatform.ApprovalsHitl.Domain.Enums.ApprovalDecision;
using HitlExceptions = AgentPlatform.ApprovalsHitl.Domain.Exceptions;
using HitlIds = AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using HitlModels = AgentPlatform.ApprovalsHitl.Application.Models;

/// <summary>Resolves and lists approval tasks by calling the Approvals Application services in process, as the validated caller.</summary>
public sealed class InProcessApprovalTaskService : GatewayPort.IApprovalTaskService
{
    private readonly HitlApplication.IApprovalTaskService _tasks;
    private readonly HitlApplication.IApprovalTaskQuery _query;
    private readonly ICallerPrincipalAccessor _principal;
    private readonly ILogger<InProcessApprovalTaskService> _logger;

    /// <summary>Creates the adapter.</summary>
    /// <param name="tasks">The Approvals task service (resolve).</param>
    /// <param name="query">The Approvals task query (visible-task lists).</param>
    /// <param name="principal">The request's resolved principal.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    public InProcessApprovalTaskService(
        HitlApplication.IApprovalTaskService tasks,
        HitlApplication.IApprovalTaskQuery query,
        ICallerPrincipalAccessor principal,
        ILogger<InProcessApprovalTaskService> logger)
    {
        _tasks = tasks;
        _query = query;
        _principal = principal;
        _logger = logger;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Take the resolver from the validated user principal (the resolver argument is ignored except for the mismatch log).
    /// 2. Map the decision and call the Approvals service, which applies project membership, the assignee rule and the atomic resolve.
    /// 3. Map the Approvals exceptions to the Gateway exceptions the controller already translates.
    /// </remarks>
    public async Task ResolveAsync(GatewayIds.ApprovalTaskId taskId, GatewayDecision decision, GatewayIds.UserId resolver, string? comment)
    {
        var userId = RequireUser();
        if (userId != resolver.Value)
        {
            _logger.LogWarning("Resolve of task {TaskId}: the resolver argument differed from the validated principal; the principal is used.", taskId);
        }

        var hitlDecision = decision == GatewayDecision.Approved ? HitlDecision.Approved : HitlDecision.Rejected;
        try
        {
            await _tasks.ResolveAsync(new HitlIds.ApprovalTaskId(taskId.Value), hitlDecision, new HitlIds.UserId(userId), comment).ConfigureAwait(false);
        }
        catch (HitlExceptions.ApprovalTaskNotFoundException)
        {
            throw new GatewayExceptions.ApprovalTaskNotFoundException(taskId.ToString());
        }
        catch (HitlExceptions.ApprovalAuthorizationException)
        {
            throw new GatewayExceptions.ApprovalNotPermittedException(taskId.ToString());
        }
        catch (HitlExceptions.TaskAlreadyResolvedException)
        {
            throw new GatewayExceptions.TaskAlreadyResolvedException(taskId.ToString());
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Take the user from the validated principal.
    /// 2. Pending: the tasks the user may resolve. Closed: the closed tasks the user may see, limited to 1..200.
    /// 3. Return only the ids; the Gateway inbox enriches them.
    /// </remarks>
    public async Task<IReadOnlyList<Guid>> ListVisibleTaskIdsAsync(GatewayPort.ApprovalListState state, int limit, CancellationToken cancellationToken = default)
    {
        var userId = new HitlIds.UserId(RequireUser());
        if (state is GatewayPort.ApprovalListState.Pending or GatewayPort.ApprovalListState.PendingTeam)
        {
            var pending = await _query.GetPendingForAssigneeAsync(userId).ConfigureAwait(false);
            return pending.Select(p => p.ApprovalTaskId.Value).ToList();
        }

        var closed = await _query.GetClosedVisibleToAsync(userId, Math.Clamp(limit, 1, 200)).ConfigureAwait(false);
        return closed.Select(c => c.ApprovalTaskId.Value).ToList();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Take the user from the validated principal.
    /// 2. Pending: one page of the tasks the user may resolve. Closed: one page of the closed tasks the user may see.
    ///    Both pages are cut inside the Approvals query (project scope and assignee rule first, then count and page).
    /// 3. Return the page's ids and the total; the Gateway inbox enriches only those ids.
    /// </remarks>
    public async Task<GatewayPort.ApprovalTaskIdPage> ListVisibleTaskIdsPageAsync(GatewayPort.ApprovalListState state, int page, int pageSize, CancellationToken cancellationToken = default, GatewayPort.ApprovalListFilterSpec? filter = null)
    {
        var userId = new HitlIds.UserId(RequireUser());
        var hitlFilter = filter is null ? null : new HitlModels.ApprovalListFilter(filter.ProjectId, (HitlModels.ApprovalSlaFilter)(int)filter.Sla, filter.DecidedSince);
        if (state == GatewayPort.ApprovalListState.PendingTeam)
        {
            var team = await _query.GetPendingTeamPageAsync(userId, page, pageSize, hitlFilter).ConfigureAwait(false);
            return new GatewayPort.ApprovalTaskIdPage(team.Items.Select(p => p.ApprovalTaskId.Value).ToList(), team.TotalCount);
        }

        if (state == GatewayPort.ApprovalListState.Pending)
        {
            var pending = await _query.GetPendingForAssigneePageAsync(userId, page, pageSize, hitlFilter).ConfigureAwait(false);
            return new GatewayPort.ApprovalTaskIdPage(pending.Items.Select(p => p.ApprovalTaskId.Value).ToList(), pending.TotalCount);
        }

        var closed = await _query.GetClosedVisibleToPageAsync(userId, page, pageSize, hitlFilter).ConfigureAwait(false);
        return new GatewayPort.ApprovalTaskIdPage(closed.Items.Select(c => c.ApprovalTaskId.Value).ToList(), closed.TotalCount);
    }

    private Guid RequireUser()
    {
        var principal = _principal.Current;
        if (principal is { Kind: PrincipalKind.User, UserId: { } id })
        {
            return id;
        }

        // The Gateway routes that reach here are user routes; this is a defect-or-bypass guard, not a normal path.
        throw new GatewayExceptions.ApprovalNotPermittedException("(no user principal)");
    }
}
