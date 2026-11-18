// File: ApprovalsControllerTests.cs
// Controller-level unit tests for ApprovalsController against a fake IApprovalTaskService, per
// this chunk's own Definition of Done and section 22: every answer the real Approvals client can
// produce (403, 404, 409, 503) has a mapping test.

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Api.Controllers;
using AgentPlatform.WebApiGateway.Api.Validation;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Controller-level unit tests for ApprovalsController - see this file's own header.</summary>
public sealed class ApprovalsControllerTests
{
    /// <summary>Builds an ApprovalsController with a real request validator, a fake approval service, and a "sub" claim standing in for the authenticated caller.</summary>
    /// <param name="service">The fake <see cref="IApprovalTaskService"/> to inject.</param>
    /// <param name="userId">The user id to embed as the authenticated caller's "sub" claim.</param>
    /// <param name="inbox">The fake <see cref="IApprovalInbox"/> to inject - defaults to a fresh empty fake.</param>
    private static ApprovalsController BuildController(FakeApprovalTaskService service, Guid userId, FakeApprovalInbox? inbox = null)
    {
        var tenant = new FakeTenantContextAccessor();
        var http = new DeferredHttpContextAccessor();
        var controller = new ApprovalsController(service, new ResolveApprovalHttpRequestValidator(), inbox ?? new FakeApprovalInbox(),
            ProjectAccessTestHelpers.AllowAll(tenant, http), new FakeProjectScopeReader(), new NoProjectReader());
        controller.ControllerContext = ControllerTestHelpers.BuildContext(
            tenant,
            new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()));
        http.HttpContext = controller.ControllerContext.HttpContext;
        return controller;
    }

    /// <summary>Verifies an "approved" decision returns 204 and calls the service with the resolver id taken from the "sub" claim, not the request body.</summary>
    [Fact]
    public async Task Resolve_Approved_Returns204_UsingUserIdFromClaims()
    {
        var service = new FakeApprovalTaskService();
        var userId = Guid.NewGuid();
        var controller = BuildController(service, userId);
        var taskId = Guid.NewGuid();

        var result = await controller.Resolve(taskId.ToString(), new ResolveApprovalHttpRequest("approved", null));

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(ApprovalDecision.Approved, service.LastCall!.Value.Decision);
        Assert.Equal(userId, service.LastCall.Value.Resolver.Value);
        Assert.Equal(taskId, service.LastCall.Value.TaskId.Value);
    }

    /// <summary>Verifies the real ResolveApprovalHttpRequestValidator rejects a "rejected" decision with no comment, before the service is ever called.</summary>
    [Fact]
    public async Task Resolve_RejectedWithoutComment_ReturnsValidationProblem_NeverCallsService()
    {
        var service = new FakeApprovalTaskService();
        var controller = BuildController(service, Guid.NewGuid());

        var result = await controller.Resolve(Guid.NewGuid().ToString(), new ResolveApprovalHttpRequest("rejected", null));

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Null(service.LastCall);
    }

    /// <summary>Verifies a "rejected" decision with a comment passes validation and returns 204.</summary>
    [Fact]
    public async Task Resolve_RejectedWithComment_Returns204()
    {
        var service = new FakeApprovalTaskService();
        var controller = BuildController(service, Guid.NewGuid());

        var result = await controller.Resolve(Guid.NewGuid().ToString(), new ResolveApprovalHttpRequest("rejected", "not enough context"));

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(ApprovalDecision.Rejected, service.LastCall!.Value.Decision);
    }

    /// <summary>Verifies TaskAlreadyResolvedException maps to 409 - the "already handled" benign race outcome, not a generic error.</summary>
    [Fact]
    public async Task Resolve_AlreadyResolved_Returns409()
    {
        var service = new FakeApprovalTaskService { ResolveException = new TaskAlreadyResolvedException("t1") };
        var controller = BuildController(service, Guid.NewGuid());

        var result = await controller.Resolve(Guid.NewGuid().ToString(), new ResolveApprovalHttpRequest("approved", null));

        var problem = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status409Conflict, problem.StatusCode);
    }

    /// <summary>Verifies the Approvals service being unreachable is reported as 503, never as a fabricated success.</summary>
    [Fact]
    public async Task Resolve_ApprovalsServiceUnavailable_Returns503()
    {
        var service = new FakeApprovalTaskService { ResolveException = new ApprovalsServiceUnavailableException() };
        var controller = BuildController(service, Guid.NewGuid());

        var result = await controller.Resolve(Guid.NewGuid().ToString(), new ResolveApprovalHttpRequest("approved", null));

        Assert.Equal(StatusCodes.Status503ServiceUnavailable, Assert.IsType<ObjectResult>(result).StatusCode);
    }

    /// <summary>Verifies a caller who is not an assignee gets 403 from the Approvals service's own answer.</summary>
    [Fact]
    public async Task Resolve_NotPermitted_Returns403()
    {
        var service = new FakeApprovalTaskService { ResolveException = new ApprovalNotPermittedException("not an assignee") };
        var controller = BuildController(service, Guid.NewGuid());

        var result = await controller.Resolve(Guid.NewGuid().ToString(), new ResolveApprovalHttpRequest("approved", null));

        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(result).StatusCode);
    }

    /// <summary>Verifies an unknown task, and a malformed id, are both 404.</summary>
    [Fact]
    public async Task Resolve_UnknownTaskOrMalformedId_Returns404()
    {
        var service = new FakeApprovalTaskService { ResolveException = new ApprovalTaskNotFoundException("x") };
        var controller = BuildController(service, Guid.NewGuid());

        var missing = await controller.Resolve(Guid.NewGuid().ToString(), new ResolveApprovalHttpRequest("approved", null));
        var malformed = await controller.Resolve("not-a-guid", new ResolveApprovalHttpRequest("approved", null));

        Assert.Equal(StatusCodes.Status404NotFound, Assert.IsType<ObjectResult>(missing).StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, Assert.IsType<ObjectResult>(malformed).StatusCode);
    }

    /// <summary>Verifies List maps the inbox's views onto the wire contract and marks an overdue pending task.</summary>
    [Fact]
    public async Task List_HappyPath_Returns200_WithMappedItems()
    {
        var taskId = Guid.NewGuid();
        var runId = Guid.NewGuid();
        var view = new ApprovalTaskView(taskId, runId, "Gate", "Manager approval", "Role", "Approver", "Pending",
            DateTime.UtcNow.AddHours(-3), DateTime.UtcNow.AddHours(-1), Guid.NewGuid(), "Expenses", 2, null, null, null, null, null);
        var inbox = new FakeApprovalInbox { Items = new[] { view } };
        var controller = BuildController(new FakeApprovalTaskService(), Guid.NewGuid(), inbox);

        var result = await controller.List(state: null);

        var ok = Assert.IsType<OkObjectResult>(result);
        var items = Assert.IsType<AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse<ApprovalTaskHttpResponse>>(ok.Value).Items.ToList();
        Assert.Single(items);
        Assert.Equal(taskId.ToString(), items[0].TaskId);
        Assert.Equal(runId.ToString(), items[0].RunId);
        Assert.Equal("Expenses", items[0].WorkflowName);
        Assert.True(items[0].SlaBreached);
        Assert.Equal(ApprovalListState.Pending, inbox.LastState);
    }

    /// <summary>Verifies paging: first and second page, the total, the 100 cap, a past-the-end page, and a stable newest-first order.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Give the fake inbox 30 visible tasks (the inbox has already applied project membership, so the total counts only these).
    /// 2. Ask for page 1 and page 2 at size 10; assert 10 rows each, total 30, no overlap, newest first.
    /// 3. Ask for size 1000: the size is capped at 100. Ask for page 9: empty, total unchanged.
    /// </remarks>
    [Fact]
    public async Task List_Paging_FirstSecondPage_Total_Cap100_PastEnd()
    {
        var now = DateTime.UtcNow;
        var views = Enumerable.Range(0, 30).Select(i => new ApprovalTaskView(Guid.NewGuid(), Guid.NewGuid(), "Gate", $"Step {i}", "Role", "Approver", "Pending",
            now.AddMinutes(-i), now.AddHours(1), Guid.NewGuid(), "Expenses", 1, null, null, null, null, null)).ToArray();
        var inbox = new FakeApprovalInbox { Items = views };
        var controller = BuildController(new FakeApprovalTaskService(), Guid.NewGuid(), inbox);

        static AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse<ApprovalTaskHttpResponse> Page(IActionResult r) =>
            Assert.IsType<AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse<ApprovalTaskHttpResponse>>(Assert.IsType<OkObjectResult>(r).Value);

        var first = Page(await controller.List(state: null, page: 1, pageSize: 10));
        var second = Page(await controller.List(state: null, page: 2, pageSize: 10));
        Assert.Equal(10, first.Items.Count);
        Assert.Equal(10, second.Items.Count);
        Assert.Equal(30, first.TotalCount);
        Assert.Equal(2, second.Page);
        Assert.Empty(first.Items.Select(i => i.TaskId).Intersect(second.Items.Select(i => i.TaskId)));
        Assert.Equal(views[0].TaskId.ToString(), first.Items[0].TaskId);
        Assert.Equal(views[10].TaskId.ToString(), second.Items[0].TaskId);

        var capped = Page(await controller.List(state: null, pageSize: 1000));
        Assert.Equal(100, capped.PageSize);
        Assert.Equal(30, capped.Items.Count);

        var pastEnd = Page(await controller.List(state: null, page: 9, pageSize: 10));
        Assert.Empty(pastEnd.Items);
        Assert.Equal(30, pastEnd.TotalCount);

        // Every read went through the paged inbox call with the normalised page and size; the full-list call was never made.
        Assert.Equal(0, inbox.UnpagedCalls);
        Assert.Equal(new[] { (1, 10), (2, 10), (1, 100), (9, 10) }, inbox.PageRequests.Select(r => (r.Page, r.PageSize)).ToArray());
    }

    /// <summary>Verifies page 2 of size 25 over 150 visible tasks asks the inbox for exactly that page (resolved list too) and never for the full list.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Give the fake inbox 150 tasks and call List for pending and then resolved, page 2, size 25.
    /// 2. Each returns 25 rows with a total of 150, and the inbox saw (state, 2, 25) page calls only.
    /// </remarks>
    [Fact]
    public async Task List_Page2Size25_Of150_UsesThePagedInboxCall_ForPendingAndResolved()
    {
        var now = DateTime.UtcNow;
        var views = Enumerable.Range(0, 150).Select(i => new ApprovalTaskView(Guid.NewGuid(), Guid.NewGuid(), "Gate", $"Step {i}", "Role", "Approver", "Pending",
            now.AddMinutes(-i), now.AddHours(1), Guid.NewGuid(), "Expenses", 1, null, null, null, null, null)).ToArray();
        var inbox = new FakeApprovalInbox { Items = views };
        var controller = BuildController(new FakeApprovalTaskService(), Guid.NewGuid(), inbox);

        var pending = Assert.IsType<AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse<ApprovalTaskHttpResponse>>(Assert.IsType<OkObjectResult>(await controller.List(state: "pending", page: 2, pageSize: 25)).Value);
        var resolved = Assert.IsType<AgentPlatform.WebApiGateway.Api.Contracts.PagedResponse<ApprovalTaskHttpResponse>>(Assert.IsType<OkObjectResult>(await controller.List(state: "resolved", page: 2, pageSize: 25)).Value);

        Assert.Equal(25, pending.Items.Count);
        Assert.Equal(150, pending.TotalCount);
        Assert.Equal(views[25].TaskId.ToString(), pending.Items[0].TaskId);
        Assert.Equal(25, resolved.Items.Count);
        Assert.Equal(150, resolved.TotalCount);
        Assert.Equal(0, inbox.UnpagedCalls);
        Assert.Equal(new[] { (ApprovalListState.Pending, 2, 25), (ApprovalListState.Closed, 2, 25) }, inbox.PageRequests.ToArray());
    }

    /// <summary>Verifies the "resolved" filter asks the inbox for closed tasks and an unknown filter is a 400.</summary>
    [Fact]
    public async Task List_StateFilter_ResolvedMapsToClosed_UnknownIs400()
    {
        var inbox = new FakeApprovalInbox();
        var controller = BuildController(new FakeApprovalTaskService(), Guid.NewGuid(), inbox);

        await controller.List(state: "resolved");
        var bad = await controller.List(state: "bogus");

        Assert.Equal(ApprovalListState.Closed, inbox.LastState);
        Assert.Equal(StatusCodes.Status400BadRequest, Assert.IsType<ObjectResult>(bad).StatusCode);
    }

    /// <summary>Verifies a task the caller cannot see is a 404 on read.</summary>
    [Fact]
    public async Task Get_NotVisible_Returns404()
    {
        var inbox = new FakeApprovalInbox { GetException = new ApprovalTaskNotFoundException("t") };
        var controller = BuildController(new FakeApprovalTaskService(), Guid.NewGuid(), inbox);

        var result = await controller.Get(Guid.NewGuid().ToString(), CancellationToken.None);

        Assert.Equal(StatusCodes.Status404NotFound, Assert.IsType<ObjectResult>(result).StatusCode);
    }

    /// <summary>A project reader that finds nothing (these tests do not exercise project names).</summary>
    private sealed class NoProjectReader : AgentPlatform.ProjectsService.Application.Interfaces.IProjectReader
    {
        /// <summary>Always null.</summary>
        public Task<AgentPlatform.ProjectsService.Application.Models.ProjectSummary?> FindAsync(Guid projectId) => Task.FromResult<AgentPlatform.ProjectsService.Application.Models.ProjectSummary?>(null);

        /// <summary>Always empty.</summary>
        public Task<IReadOnlyList<AgentPlatform.ProjectsService.Application.Models.ProjectSummary>> ListForTenantAsync() => Task.FromResult<IReadOnlyList<AgentPlatform.ProjectsService.Application.Models.ProjectSummary>>(Array.Empty<AgentPlatform.ProjectsService.Application.Models.ProjectSummary>());

        /// <summary>Always empty.</summary>
        public Task<IReadOnlyList<AgentPlatform.ProjectsService.Application.Models.ProjectSummary>> ListAsync(AgentPlatform.ProjectsService.Application.Models.ProjectAccessScope scope, bool archived) => Task.FromResult<IReadOnlyList<AgentPlatform.ProjectsService.Application.Models.ProjectSummary>>(Array.Empty<AgentPlatform.ProjectsService.Application.Models.ProjectSummary>());
    }
}
