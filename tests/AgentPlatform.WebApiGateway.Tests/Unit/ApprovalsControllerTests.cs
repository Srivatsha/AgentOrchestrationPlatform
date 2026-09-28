// File: ApprovalsControllerTests.cs
// Controller-level unit tests for ApprovalsController against a fake IApprovalTaskService, per
// this chunk's own Definition of Done. Covers the mirrored-interface / not-yet-integrated path
// explicitly (ApprovalsServiceNotYetIntegratedException -> 503), so that honest deferral is
// itself verified, not just asserted in prose.

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Api.Controllers;
using AgentPlatform.WebApiGateway.Api.Validation;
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
    private static ApprovalsController BuildController(FakeApprovalTaskService service, Guid userId)
    {
        var controller = new ApprovalsController(service, new ResolveApprovalHttpRequestValidator());
        controller.ControllerContext = ControllerTestHelpers.BuildContext(
            new FakeTenantContextAccessor(),
            new Claim(JwtRegisteredClaimNames.Sub, userId.ToString()));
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

    /// <summary>Verifies ApprovalsServiceNotYetIntegratedException maps to 503 - an honest "not implemented yet" report, never a fabricated success.</summary>
    [Fact]
    public async Task Resolve_ApprovalsServiceNotYetIntegrated_Returns503_HonestlyNotAFabricatedSuccess()
    {
        var service = new FakeApprovalTaskService { ResolveException = new ApprovalsServiceNotYetIntegratedException() };
        var controller = BuildController(service, Guid.NewGuid());

        var result = await controller.Resolve(Guid.NewGuid().ToString(), new ResolveApprovalHttpRequest("approved", null));

        var problem = Assert.IsType<ObjectResult>(result);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, problem.StatusCode);
    }
}
