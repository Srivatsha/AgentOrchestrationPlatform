// File: RunOperationsControllerTests.cs
// Controller-level tests for the section 22 routes on RunsController: cancel, run again, and the run
// list filters. They check the HTTP mapping only; the behaviour behind them is covered in
// RunOperationsServiceTests against the real canceller.

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Api.Controllers;
using AgentPlatform.WebApiGateway.Api.Validation;
using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Cancel, rerun and list-filter mapping tests for <see cref="RunsController"/>.</summary>
public sealed class RunOperationsControllerTests
{
    private static (RunsController Controller, FakeRunOperations Ops, FakeWorkflowRunReader Reader, FakeTenantContextAccessor Tenant, Guid User) Build()
    {
        var ops = new FakeRunOperations();
        var reader = new FakeWorkflowRunReader
        {
            ResultSummary = new RunSummary(RunId.New(), RunStatus.Running, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow, null, null,
                new RunDetails(null, null, null, null, null, "Manual", null, true, DateTime.UtcNow)),
        };
        var tenant = new FakeTenantContextAccessor();
        var user = Guid.NewGuid();
        var http = new DeferredHttpContextAccessor();
        var controller = new RunsController(new FakeWorkflowRunService(), new StartRunHttpRequestValidator(), reader, new FakeRunTimelineService(), ops, ops, new FakeAuthorizationService(),
            ProjectAccessTestHelpers.AllowAll(tenant, http), new FakeRunListStore(), new FakeWorkflowProjectReader())
        {
            ControllerContext = ControllerTestHelpers.BuildContext(tenant, new Claim(JwtRegisteredClaimNames.Sub, user.ToString())),
        };
        http.HttpContext = controller.ControllerContext.HttpContext;
        return (controller, ops, reader, tenant, user);
    }

    /// <summary>Cancel takes the tenant from claims and the canceller from the token's subject, and answers 202.</summary>
    [Fact]
    public async Task Cancel_UsesTenantAndSubjectFromClaims_Returns202()
    {
        var (controller, ops, _, tenant, user) = Build();
        var runId = RunId.New();

        var result = await controller.CancelRun(runId.ToString(), new CancelRunHttpRequest("because"), CancellationToken.None);

        var accepted = Assert.IsType<AcceptedResult>(result);
        Assert.True(Assert.IsType<CancelRunHttpResponse>(accepted.Value).CancellationRequested);
        Assert.Equal(tenant.Current.Value, ops.LastCancel!.Value.TenantId.Value);
        Assert.Equal(user, ops.LastCancel.Value.RequestedBy.Value);
        Assert.Equal("because", ops.LastCancel.Value.Reason);
    }

    /// <summary>Cancel maps: terminal run to 409, unknown or foreign run to 404, malformed id to 404, over-long reason to 400.</summary>
    [Fact]
    public async Task Cancel_MapsFailures()
    {
        var (controller, ops, _, _, _) = Build();

        ops.CancelException = new RunAlreadyTerminalException("r", "Completed");
        Assert.Equal(409, Assert.IsType<ObjectResult>(await controller.CancelRun(RunId.New().ToString(), null, CancellationToken.None)).StatusCode);

        ops.CancelException = new RunNotFoundException("r");
        Assert.Equal(404, Assert.IsType<ObjectResult>(await controller.CancelRun(RunId.New().ToString(), null, CancellationToken.None)).StatusCode);

        Assert.Equal(404, Assert.IsType<ObjectResult>(await controller.CancelRun("nope", null, CancellationToken.None)).StatusCode);
        Assert.Equal(400, Assert.IsType<ObjectResult>(await controller.CancelRun(RunId.New().ToString(), new CancelRunHttpRequest(new string('x', 501)), CancellationToken.None)).StatusCode);
    }

    /// <summary>A token with no valid subject cannot cancel, so a canceller can never be anonymous or client-named.</summary>
    [Fact]
    public async Task Cancel_TokenWithoutSubject_Is401()
    {
        var (controller, ops, _, tenant, _) = Build();
        controller.ControllerContext = ControllerTestHelpers.BuildContext(tenant);

        var result = await controller.CancelRun(RunId.New().ToString(), null, CancellationToken.None);

        Assert.Equal(401, Assert.IsType<ObjectResult>(result).StatusCode);
        Assert.Null(ops.LastCancel);
    }

    /// <summary>Rerun answers 202 with the new run id and passes the tenant from claims.</summary>
    [Fact]
    public async Task Rerun_Returns202_WithNewRunId()
    {
        var (controller, ops, _, tenant, _) = Build();
        var source = RunId.New();

        var result = await controller.Rerun(source.ToString(), CancellationToken.None);

        var accepted = Assert.IsType<AcceptedResult>(result);
        Assert.Equal(ops.RerunResult.ToString(), Assert.IsType<StartRunHttpResponse>(accepted.Value).RunId);
        Assert.Equal(source, ops.LastRerun!.Value.RunId);
        Assert.Equal(tenant.Current.Value, ops.LastRerun.Value.TenantId.Value);
    }

    /// <summary>Rerun maps: unknown run 404, deleted workflow / not promoted / no stored input 409, quota 429.</summary>
    [Fact]
    public async Task Rerun_MapsFailures()
    {
        var (controller, ops, _, _, _) = Build();
        var id = RunId.New().ToString();

        ops.RerunException = new RunNotFoundException("r");
        Assert.Equal(404, Assert.IsType<ObjectResult>(await controller.Rerun(id, CancellationToken.None)).StatusCode);
        ops.RerunException = new RunRerunWorkflowDeletedException("r", "Expenses");
        Assert.Equal(409, Assert.IsType<ObjectResult>(await controller.Rerun(id, CancellationToken.None)).StatusCode);
        ops.RerunException = new WorkflowNotPromotedException("w", "Dev");
        Assert.Equal(409, Assert.IsType<ObjectResult>(await controller.Rerun(id, CancellationToken.None)).StatusCode);
        ops.RerunException = new RunRerunSourceUnavailableException("r");
        Assert.Equal(409, Assert.IsType<ObjectResult>(await controller.Rerun(id, CancellationToken.None)).StatusCode);
        ops.RerunException = new RunQuotaExceededException("t");
        Assert.Equal(429, Assert.IsType<ObjectResult>(await controller.Rerun(id, CancellationToken.None)).StatusCode);
    }

    /// <summary>The list passes every filter to the reader, parsing status case-insensitively and converting times to UTC.</summary>
    [Fact]
    public async Task ListRuns_PassesFiltersThrough()
    {
        var (controller, _, reader, _, _) = Build();
        var project = Guid.NewGuid();
        var workflow = Guid.NewGuid();
        var from = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var to = from.AddDays(2);

        var result = await controller.ListRuns(null, 25, project, "cancelled", workflow, from, to);

        Assert.IsType<OkObjectResult>(result);
        Assert.Equal(new RunListFilter(project, RunStatus.Cancelled, workflow, from, to), reader.LastFilter);
    }

    /// <summary>A bad status or an inverted time range is a 400 and the reader is never asked.</summary>
    [Fact]
    public async Task ListRuns_InvalidFilters_Are400()
    {
        var (controller, _, reader, _, _) = Build();

        var badStatus = await controller.ListRuns(null, 50, null, "Exploded");
        var badRange = await controller.ListRuns(null, 50, null, null, null, DateTime.UtcNow, DateTime.UtcNow.AddDays(-1));

        Assert.Equal(400, Assert.IsType<ObjectResult>(badStatus).StatusCode);
        Assert.Equal(400, Assert.IsType<ObjectResult>(badRange).StatusCode);
        Assert.Null(reader.LastFilter);
    }

    /// <summary>The enriched row (workflow name, version, project, trigger, rerun link, cancel requested) reaches the wire.</summary>
    [Fact]
    public async Task ListRuns_EnrichedRowReachesTheWire()
    {
        var (controller, _, reader, _, _) = Build();
        var source = Guid.NewGuid();
        reader.ListResult = new[]
        {
            new RunSummary(RunId.New(), RunStatus.Cancelled, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow, DateTime.UtcNow, null,
                new RunDetails(Guid.NewGuid(), "Expenses", 4, Guid.NewGuid(), "Finance", "Webhook", source, true, DateTime.UtcNow, null, true)),
        };

        var ok = Assert.IsType<OkObjectResult>(await controller.ListRuns(null, 50));
        var row = Assert.IsType<RunSummaryPageHttpResponse>(ok.Value).Items.Single();

        Assert.Equal("Expenses", row.WorkflowName);
        Assert.Equal(4, row.WorkflowVersionNumber);
        Assert.Equal("Finance", row.ProjectName);
        Assert.Equal("Webhook", row.Trigger);
        Assert.Equal(source, row.RerunOfRunId);
        Assert.True(row.CancellationRequested);
    }
}
