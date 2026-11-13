// File: RunsControllerTests.cs
// Controller-level unit tests for RunsController against a fake IWorkflowRunService, per this
// chunk's own Definition of Done. The real validator (StartRunHttpRequestValidator) is used
// as-is - it has no dependencies of its own, so using the real thing here doubles as a validator test.

using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Api.Controllers;
using AgentPlatform.WebApiGateway.Api.Validation;
using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Controller-level unit tests for RunsController - see this file's own header.</summary>
public sealed class RunsControllerTests
{
    /// <summary>Builds a RunsController with a real request validator, a fake run service, and the given fake tenant accessor.</summary>
    /// <param name="service">The fake <see cref="IWorkflowRunService"/> to inject.</param>
    /// <param name="accessor">The fake ambient tenant accessor the controller resolves via <c>HttpContext.RequestServices</c>.</param>
    /// <param name="reader">The fake <see cref="IWorkflowRunReader"/> to inject, used only by <see cref="RunsController.ListRuns"/> - defaults to a fresh empty fake for tests that don't exercise it.</param>
    private static RunsController BuildController(FakeWorkflowRunService service, FakeTenantContextAccessor accessor, FakeWorkflowRunReader? reader = null, FakeRunOperations? operations = null, FakeAuthorizationService? authorization = null)
    {
        operations ??= new FakeRunOperations();
        var http = new DeferredHttpContextAccessor();
        var controller = new RunsController(service, new StartRunHttpRequestValidator(), reader ?? new FakeWorkflowRunReader(), new FakeRunTimelineService(), operations, operations, authorization ?? new FakeAuthorizationService(),
            ProjectAccessTestHelpers.AllowAll(accessor, http), new FakeRunListStore(), new FakeWorkflowProjectReader());
        controller.ControllerContext = ControllerTestHelpers.BuildContext(accessor);
        http.HttpContext = controller.ControllerContext.HttpContext;
        return controller;
    }

    /// <summary>Verifies a successful start returns 202 with the run id, and that the tenant passed to the service comes from claims, never the request body.</summary>
    [Fact]
    public async Task StartRun_HappyPath_Returns202_WithRunId_UsingTenantFromClaims_NeverFromBody()
    {
        var service = new FakeWorkflowRunService { StartResult = RunId.New() };
        var accessor = new FakeTenantContextAccessor { Current = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(Guid.NewGuid()) };
        var controller = BuildController(service, accessor);

        var result = await controller.StartRun(new StartRunHttpRequest(Guid.NewGuid().ToString(), "{}"), CancellationToken.None);

        var accepted = Assert.IsType<AcceptedResult>(result);
        var body = Assert.IsType<StartRunHttpResponse>(accepted.Value);
        Assert.Equal(service.StartResult.Value.ToString(), body.RunId);

        // The tenant the service was actually called with must be the one resolved from claims
        // (the fake accessor), never anything derivable from the request body.
        Assert.Equal(accessor.Current.Value, service.LastStartCall!.Value.TenantId.Value);
    }

    /// <summary>A refused resource check (a trigger caller asking for another workflow) is 403 and the service is never called.</summary>
    [Fact]
    public async Task StartRun_WorkflowCheckRefused_Returns403_NeverCallsService()
    {
        var service = new FakeWorkflowRunService { StartResult = RunId.New() };
        var accessor = new FakeTenantContextAccessor { Current = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(Guid.NewGuid()) };
        var authorization = new FakeAuthorizationService { Succeed = false };
        var controller = BuildController(service, accessor, authorization: authorization);
        var workflowId = Guid.NewGuid();

        var result = await controller.StartRun(new StartRunHttpRequest(workflowId.ToString(), "{}"), CancellationToken.None);

        Assert.IsType<ForbidResult>(result);
        Assert.Null(service.LastStartCall);
        Assert.Equal(workflowId, authorization.LastResource);
    }

    /// <summary>Verifies the real StartRunHttpRequestValidator rejects a malformed WorkflowId before the service is ever called.</summary>
    [Fact]
    public async Task StartRun_MalformedWorkflowId_ReturnsValidationProblem_NeverCallsService()
    {
        var service = new FakeWorkflowRunService();
        var controller = BuildController(service, new FakeTenantContextAccessor());

        var result = await controller.StartRun(new StartRunHttpRequest("not-a-guid", "{}"), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Null(service.LastStartCall);
    }

    /// <summary>Verifies WorkflowNotPromotedException from the service maps to 404.</summary>
    [Fact]
    public async Task StartRun_WorkflowNotPromoted_Returns404()
    {
        var service = new FakeWorkflowRunService { StartException = new WorkflowNotPromotedException("wf", "Dev") };
        var controller = BuildController(service, new FakeTenantContextAccessor());

        var result = await controller.StartRun(new StartRunHttpRequest(Guid.NewGuid().ToString(), "{}"), CancellationToken.None);

        var problem = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
    }

    /// <summary>Verifies RunQuotaExceededException from the service maps to 429.</summary>
    [Fact]
    public async Task StartRun_QuotaExceeded_Returns429()
    {
        var service = new FakeWorkflowRunService { StartException = new RunQuotaExceededException("tenant") };
        var controller = BuildController(service, new FakeTenantContextAccessor());

        var result = await controller.StartRun(new StartRunHttpRequest(Guid.NewGuid().ToString(), "{}"), CancellationToken.None);

        var problem = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status429TooManyRequests, problem.StatusCode);
    }

    /// <summary>Verifies a successful read returns 200 with the Application-level RunSummary correctly mapped to its wire contract.</summary>
    [Fact]
    public async Task GetRun_HappyPath_Returns200_WithMappedSummary()
    {
        var runId = RunId.New();
        var summary = new RunSummary(runId, RunStatus.Running, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow, null, null);
        var service = new FakeWorkflowRunService { GetResult = summary };
        var controller = BuildController(service, new FakeTenantContextAccessor());

        var result = await controller.GetRun(runId.ToString());

        var ok = Assert.IsType<OkObjectResult>(result);
        var body = Assert.IsType<RunSummaryHttpResponse>(ok.Value);
        Assert.Equal(runId.ToString(), body.RunId);
        Assert.Equal("Running", body.Status);
    }

    /// <summary>Verifies a malformed run id is rejected as 404 at the controller boundary, without ever calling the service.</summary>
    [Fact]
    public async Task GetRun_UnknownRunId_Returns404_WithoutCallingService()
    {
        var service = new FakeWorkflowRunService();
        var controller = BuildController(service, new FakeTenantContextAccessor());

        var result = await controller.GetRun("not-a-guid");

        var problem = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
        Assert.Null(service.LastGetCall);
    }

    /// <summary>Verifies RunNotFoundException from the service maps to 404.</summary>
    [Fact]
    public async Task GetRun_NotFoundInService_Returns404()
    {
        var runId = RunId.New();
        var service = new FakeWorkflowRunService { GetException = new RunNotFoundException(runId.ToString()) };
        var controller = BuildController(service, new FakeTenantContextAccessor());

        var result = await controller.GetRun(runId.ToString());

        var problem = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status404NotFound, problem.StatusCode);
    }

    /// <summary>Added 2026-10-30: verifies ListRuns maps the reader's page onto the wire contract,
    /// and computes NextCursor only when a full page was returned.</summary>
    [Fact]
    public async Task ListRuns_HappyPath_Returns200_WithMappedPage_AndNextCursorWhenFull()
    {
        var runId = RunId.New();
        var summary = new RunSummary(runId, RunStatus.Completed, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow, DateTime.UtcNow, null);
        var reader = new FakeWorkflowRunReader { ListResult = new[] { summary } };
        var controller = BuildController(new FakeWorkflowRunService(), new FakeTenantContextAccessor(), reader);

        var result = await controller.ListRuns(cursor: null, pageSize: 1);

        var ok = Assert.IsType<OkObjectResult>(result);
        var page = Assert.IsType<RunSummaryPageHttpResponse>(ok.Value);
        Assert.Single(page.Items);
        Assert.Equal(runId.ToString(), page.Items[0].RunId);
        // pageSize=1 and exactly 1 row returned -> the reader may have more, so a cursor is offered.
        Assert.Equal("1", page.NextCursor);
    }

    /// <summary>Verifies a short page (fewer rows than requested) is correctly reported as the last page.</summary>
    [Fact]
    public async Task ListRuns_ShortPage_ReturnsNullNextCursor()
    {
        var reader = new FakeWorkflowRunReader { ListResult = Array.Empty<RunSummary>() };
        var controller = BuildController(new FakeWorkflowRunService(), new FakeTenantContextAccessor(), reader);

        var result = await controller.ListRuns(cursor: null, pageSize: 50);

        var ok = Assert.IsType<OkObjectResult>(result);
        var page = Assert.IsType<RunSummaryPageHttpResponse>(ok.Value);
        Assert.Empty(page.Items);
        Assert.Null(page.NextCursor);
    }

    private sealed class FakeTriggerVerifier : ITriggerCallerVerifier
    {
        public bool IsTrigger { get; init; }

        public Task<bool> IsEnabledTriggerAsync(Guid tenantId, Guid subjectId, Guid? workflowId, CancellationToken ct) => Task.FromResult(IsTrigger);
    }

    private static RunsController BuildAttributionController(FakeWorkflowRunService service, bool isTrigger, Guid subject, FakeRunOperations? operations = null)
    {
        operations ??= new FakeRunOperations();
        var accessor = new FakeTenantContextAccessor { Current = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(Guid.NewGuid()) };
        var http = new DeferredHttpContextAccessor();
        var controller = new RunsController(service, new StartRunHttpRequestValidator(), new FakeWorkflowRunReader(), new FakeRunTimelineService(), operations, operations,
            new FakeAuthorizationService(), ProjectAccessTestHelpers.AllowAll(accessor, http), new FakeRunListStore(), new FakeWorkflowProjectReader(), new FakeTriggerVerifier { IsTrigger = isTrigger });
        controller.ControllerContext = ControllerTestHelpers.BuildContext(accessor, new System.Security.Claims.Claim("sub", subject.ToString()));
        http.HttpContext = controller.ControllerContext.HttpContext;
        return controller;
    }

    /// <summary>A user's run records the validated sub claim as its starter (usage attribution), and no trigger.</summary>
    [Fact]
    public async Task StartRun_UserCaller_RecordsSubClaimAsStarter()
    {
        var user = Guid.NewGuid();
        var service = new FakeWorkflowRunService { StartResult = RunId.New() };
        var controller = BuildAttributionController(service, isTrigger: false, user);

        await controller.StartRun(new StartRunHttpRequest(Guid.NewGuid().ToString(), "{}"), CancellationToken.None);

        Assert.Equal(user, service.LastStartCall!.Value.Request.StartedByUserId);
        Assert.Null(service.LastStartCall!.Value.Request.TriggerId);
    }

    /// <summary>A trigger caller (sub is a trigger id) records TriggerId and leaves the user null: a trigger id is not a user.</summary>
    [Fact]
    public async Task StartRun_TriggerCaller_RecordsTriggerAndNoUser()
    {
        var trigger = Guid.NewGuid();
        var service = new FakeWorkflowRunService { StartResult = RunId.New() };
        var controller = BuildAttributionController(service, isTrigger: true, trigger);

        await controller.StartRun(new StartRunHttpRequest(Guid.NewGuid().ToString(), "{}"), CancellationToken.None);

        Assert.Null(service.LastStartCall!.Value.Request.StartedByUserId);
        Assert.Equal(trigger, service.LastStartCall!.Value.Request.TriggerId);
    }

    /// <summary>A re-run is attributed to the user who clicked re-run, from the sub claim.</summary>
    [Fact]
    public async Task Rerun_RecordsCallerAsStarter()
    {
        var user = Guid.NewGuid();
        var operations = new FakeRunOperations();
        var controller = BuildAttributionController(new FakeWorkflowRunService(), isTrigger: false, user, operations);

        await controller.Rerun(RunId.New().ToString(), CancellationToken.None);

        Assert.Equal(user, operations.LastRerunStartedBy);
    }
}
