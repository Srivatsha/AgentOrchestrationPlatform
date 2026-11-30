// File: InProcessApprovalTaskServiceTests.cs
// The Gateway's in-process Approvals adapter (build-platform-api-consolidation: the Gateway-to-Approvals hop is no longer
// HTTP). The REAL adapter class over hand-written fakes of the Approvals Application services (never a mocking library).
// Pins: the acting user is the validated principal and never the resolver argument; a missing or service principal is
// refused; the Approvals exceptions map to the Gateway exceptions the controller already translates (404/403/409); the
// closed list limit is clamped; the lists return only task ids.

namespace AgentPlatform.WebApiGateway.Tests.Unit;

using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.PlatformApi.InProcess;
using AgentPlatform.PlatformApi.Security.Principals;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

using GatewayDecision = AgentPlatform.WebApiGateway.Domain.Enums.ApprovalDecision;
using GatewayExceptions = AgentPlatform.WebApiGateway.Domain.Exceptions;
using GatewayIds = AgentPlatform.WebApiGateway.Domain.ValueObjects;
using GatewayPort = AgentPlatform.WebApiGateway.Application.Interfaces;
using HitlApplication = AgentPlatform.ApprovalsHitl.Application.Interfaces;
using HitlModels = AgentPlatform.ApprovalsHitl.Application.Models;
using HitlDecision = AgentPlatform.ApprovalsHitl.Domain.Enums.ApprovalDecision;
using HitlExceptions = AgentPlatform.ApprovalsHitl.Domain.Exceptions;
using HitlIds = AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Unit tests of <see cref="InProcessApprovalTaskService"/>.</summary>
public sealed class InProcessApprovalTaskServiceTests
{
    private sealed class FakeTasks : HitlApplication.IApprovalTaskService
    {
        public (HitlIds.ApprovalTaskId Task, HitlDecision Decision, HitlIds.UserId Resolver, string? Comment)? Resolved { get; private set; }

        public Exception? Throw { get; set; }

        public Task<HitlIds.ApprovalTaskId> CreateAsync(HitlModels.CreateApprovalTaskRequest request) => throw new NotSupportedException();

        public Task<int> CancelForRunAsync(HitlIds.RunId runId) => throw new NotSupportedException();

        public Task ResolveAsync(HitlIds.ApprovalTaskId taskId, HitlDecision decision, HitlIds.UserId resolver, string? comment)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            Resolved = (taskId, decision, resolver, comment);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeQuery : HitlApplication.IApprovalTaskQuery
    {
        public List<Guid> Pending { get; } = new();

        public List<Guid> Closed { get; } = new();

        public HitlIds.UserId? PendingFor { get; private set; }

        public (HitlIds.UserId User, int Limit)? ClosedFor { get; private set; }

        public Task<HitlModels.ApprovalTaskDetail?> GetByIdAsync(HitlIds.ApprovalTaskId taskId) => throw new NotSupportedException();

        public Task<HitlModels.ApprovalTaskDetail?> GetByIdVisibleToAsync(HitlIds.ApprovalTaskId taskId, HitlIds.UserId userId) => throw new NotSupportedException();

        public Task<IReadOnlyList<HitlModels.ApprovalTaskSummary>> GetPendingForAssigneeAsync(HitlIds.UserId userId)
        {
            Calls.Add("PendingFull");
            PendingFor = userId;
            IReadOnlyList<HitlModels.ApprovalTaskSummary> rows = Pending
                .Select(id => new HitlModels.ApprovalTaskSummary(new HitlIds.ApprovalTaskId(id), new HitlIds.RunId(Guid.NewGuid()), "Gate", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow))
                .ToList();
            return Task.FromResult(rows);
        }

        public List<string> Calls { get; } = new();

        public Task<HitlModels.ApprovalTaskPage<HitlModels.ApprovalTaskSummary>> GetPendingForAssigneePageAsync(HitlIds.UserId userId, int page, int pageSize, HitlModels.ApprovalListFilter? filter = null)
        {
            Calls.Add("PendingPage");
            PendingFor = userId;
            var rows = Pending
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(id => new HitlModels.ApprovalTaskSummary(new HitlIds.ApprovalTaskId(id), new HitlIds.RunId(Guid.NewGuid()), "Gate", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow))
                .ToList();
            return Task.FromResult(new HitlModels.ApprovalTaskPage<HitlModels.ApprovalTaskSummary>(rows, Pending.Count));
        }

        public Task<int> CountPendingForAssigneeAsync(HitlIds.UserId userId, HitlModels.ApprovalListFilter? filter = null) => Task.FromResult(Pending.Count);

        public Task<HitlModels.ApprovalDecisionStats> GetDecisionStatsAsync(HitlIds.UserId userId, HitlModels.ApprovalListFilter? filter) => Task.FromResult(new HitlModels.ApprovalDecisionStats(0, null));

        public Task<int> CountPendingTeamAsync(HitlIds.UserId userId, HitlModels.ApprovalListFilter? filter = null) => Task.FromResult(Pending.Count);

        public Task<HitlModels.ApprovalTaskPage<HitlModels.ApprovalTaskSummary>> GetPendingTeamPageAsync(HitlIds.UserId userId, int page, int pageSize, HitlModels.ApprovalListFilter? filter = null)
        {
            Calls.Add("TeamPage");
            PendingFor = userId;
            return Task.FromResult(new HitlModels.ApprovalTaskPage<HitlModels.ApprovalTaskSummary>(Array.Empty<HitlModels.ApprovalTaskSummary>(), 0));
        }

        public Task<HitlModels.ApprovalTaskPage<HitlModels.ApprovalTaskDetail>> GetClosedVisibleToPageAsync(HitlIds.UserId userId, int page, int pageSize, HitlModels.ApprovalListFilter? filter = null)
        {
            Calls.Add("ClosedPage");
            var rows = Closed
                .Skip((page - 1) * pageSize).Take(pageSize)
                .Select(id => new HitlModels.ApprovalTaskDetail(
                    new HitlIds.ApprovalTaskId(id), new HitlIds.RunId(Guid.NewGuid()), "Gate", "role:Approver",
                    AgentPlatform.ApprovalsHitl.Domain.Enums.ApprovalTaskStatus.Resolved, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null, null, null))
                .ToList();
            return Task.FromResult(new HitlModels.ApprovalTaskPage<HitlModels.ApprovalTaskDetail>(rows, Closed.Count));
        }

        public Task<IReadOnlyList<HitlModels.ApprovalTaskDetail>> GetClosedVisibleToAsync(HitlIds.UserId userId, int limit)
        {
            Calls.Add("ClosedFull");
            ClosedFor = (userId, limit);
            IReadOnlyList<HitlModels.ApprovalTaskDetail> rows = Closed
                .Select(id => new HitlModels.ApprovalTaskDetail(
                    new HitlIds.ApprovalTaskId(id), new HitlIds.RunId(Guid.NewGuid()), "Gate", "role:Approver",
                    AgentPlatform.ApprovalsHitl.Domain.Enums.ApprovalTaskStatus.Resolved, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, null, null, null))
                .ToList();
            return Task.FromResult(rows);
        }
    }

    private sealed class FixedPrincipal : ICallerPrincipalAccessor
    {
        public CallerPrincipal? Current { get; init; }
    }

    private static (InProcessApprovalTaskService Service, FakeTasks Tasks, FakeQuery Query) Rig(CallerPrincipal? principal)
    {
        var tasks = new FakeTasks();
        var query = new FakeQuery();
        return (new InProcessApprovalTaskService(tasks, query, new FixedPrincipal { Current = principal }, NullLogger<InProcessApprovalTaskService>.Instance), tasks, query);
    }

    /// <summary>The acting user is the validated principal, whatever resolver the caller of the port passes.</summary>
    [Fact]
    public async Task Resolve_UsesThePrincipal_NotTheResolverArgument()
    {
        var user = Guid.NewGuid();
        var (service, tasks, _) = Rig(CallerPrincipal.ForUser(Guid.NewGuid(), user));
        var taskId = Guid.NewGuid();

        await service.ResolveAsync(new GatewayIds.ApprovalTaskId(taskId), GatewayDecision.Rejected, new GatewayIds.UserId(Guid.NewGuid()), "no");

        Assert.Equal(user, tasks.Resolved!.Value.Resolver.Value);
        Assert.Equal(taskId, tasks.Resolved.Value.Task.Value);
        Assert.Equal(HitlDecision.Rejected, tasks.Resolved.Value.Decision);
        Assert.Equal("no", tasks.Resolved.Value.Comment);
    }

    /// <summary>No principal, or a service principal, is refused before the Approvals service is called.</summary>
    [Fact]
    public async Task Resolve_AndLists_RefuseAMissingOrServicePrincipal()
    {
        foreach (var principal in new CallerPrincipal?[] { null, CallerPrincipal.ForService(Guid.NewGuid(), Guid.NewGuid(), "agent-runner") })
        {
            var (service, tasks, query) = Rig(principal);

            await Assert.ThrowsAsync<GatewayExceptions.ApprovalNotPermittedException>(() =>
                service.ResolveAsync(new GatewayIds.ApprovalTaskId(Guid.NewGuid()), GatewayDecision.Approved, new GatewayIds.UserId(Guid.NewGuid()), null));
            await Assert.ThrowsAsync<GatewayExceptions.ApprovalNotPermittedException>(() => service.ListVisibleTaskIdsAsync(GatewayPort.ApprovalListState.Pending, 10));

            Assert.Null(tasks.Resolved);
            Assert.Null(query.PendingFor);
        }
    }

    /// <summary>Each Approvals exception maps to the Gateway exception the controller turns into 404, 403 or 409.</summary>
    [Fact]
    public async Task Resolve_MapsTheApprovalsExceptions()
    {
        var taskId = new HitlIds.ApprovalTaskId(Guid.NewGuid());
        var user = Guid.NewGuid();
        var cases = new (Exception Thrown, Type Expected)[]
        {
            (new HitlExceptions.ApprovalTaskNotFoundException(taskId), typeof(GatewayExceptions.ApprovalTaskNotFoundException)),
            (new HitlExceptions.ApprovalAuthorizationException(taskId, new HitlIds.UserId(user)), typeof(GatewayExceptions.ApprovalNotPermittedException)),
            (new HitlExceptions.TaskAlreadyResolvedException(taskId), typeof(GatewayExceptions.TaskAlreadyResolvedException)),
        };

        foreach (var (thrown, expected) in cases)
        {
            var (service, tasks, _) = Rig(CallerPrincipal.ForUser(Guid.NewGuid(), user));
            tasks.Throw = thrown;

            var ex = await Assert.ThrowsAnyAsync<Exception>(() => service.ResolveAsync(new GatewayIds.ApprovalTaskId(taskId.Value), GatewayDecision.Approved, new GatewayIds.UserId(user), null));

            Assert.IsType(expected, ex);
        }
    }

    /// <summary>The lists ask Approvals as the principal's user, return only ids, and clamp the closed limit to 1..200.</summary>
    [Fact]
    public async Task Lists_AskAsThePrincipal_ReturnIds_AndClampTheClosedLimit()
    {
        var user = Guid.NewGuid();
        var (service, _, query) = Rig(CallerPrincipal.ForUser(Guid.NewGuid(), user));
        var pendingId = Guid.NewGuid();
        var closedId = Guid.NewGuid();
        query.Pending.Add(pendingId);
        query.Closed.Add(closedId);

        var pending = await service.ListVisibleTaskIdsAsync(GatewayPort.ApprovalListState.Pending, 10);
        var closedHigh = await service.ListVisibleTaskIdsAsync(GatewayPort.ApprovalListState.Closed, 500);
        var closedLow = await service.ListVisibleTaskIdsAsync(GatewayPort.ApprovalListState.Closed, -5);

        Assert.Equal(new[] { pendingId }, pending);
        Assert.Equal(new[] { closedId }, closedHigh);
        Assert.Equal(new[] { closedId }, closedLow);
        Assert.Equal(user, query.PendingFor!.Value.Value);
        Assert.Equal((user, 1), (query.ClosedFor!.Value.User.Value, query.ClosedFor.Value.Limit));
    }
}
