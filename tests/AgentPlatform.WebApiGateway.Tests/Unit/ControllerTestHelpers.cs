// File: ControllerTestHelpers.cs
// Shared scaffolding for controller-level unit tests (per this chunk's own Definition of Done:
// "Controller tests use a fake IWorkflowRunService") - builds a minimal, real ControllerContext
// with a resolvable ITenantContextAccessor and an authenticated ClaimsPrincipal, without spinning
// up a full ASP.NET Core host (that's what Integration/AuthAndHealthIntegrationTests.cs is for).

using System.Security.Claims;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Fake <see cref="ITenantContextAccessor"/> with a settable <see cref="Current"/> - stands in for the real, middleware-populated implementation in controller-level tests.</summary>
public sealed class FakeTenantContextAccessor : ITenantContextAccessor
{
    /// <summary>The tenant a test configures this double to report - defaults to a fresh random tenant.</summary>
    public TenantId Current { get; set; } = new(Guid.NewGuid());
}

/// <summary>
/// Minimal, real <see cref="ProblemDetailsFactory"/> for controller-level tests -
/// <c>Microsoft.AspNetCore.Mvc.Infrastructure.DefaultProblemDetailsFactory</c> (the one the real
/// host registers via <c>AddControllers()</c>) is internal to the ASP.NET Core assembly and not
/// constructible from a test project, so this is a small, real subclass producing the same shape
/// <c>ControllerBase.Problem()</c>/<c>ValidationProblem()</c> need, not a mock.
/// </summary>
public sealed class TestProblemDetailsFactory : ProblemDetailsFactory
{
    /// <summary>Builds a plain <see cref="ProblemDetails"/> carrying the given status/title/type/detail/instance verbatim.</summary>
    public override ProblemDetails CreateProblemDetails(HttpContext httpContext, int? statusCode = null, string? title = null, string? type = null, string? detail = null, string? instance = null) =>
        new()
        {
            Status = statusCode ?? StatusCodes.Status500InternalServerError,
            Title = title,
            Type = type,
            Detail = detail,
            Instance = instance
        };

    /// <summary>Builds a <see cref="ValidationProblemDetails"/> wrapping the given model state, mirroring the shape ASP.NET Core's own factory produces.</summary>
    public override ValidationProblemDetails CreateValidationProblemDetails(HttpContext httpContext, ModelStateDictionary modelStateDictionary, int? statusCode = null, string? title = null, string? type = null, string? detail = null, string? instance = null) =>
        new(modelStateDictionary)
        {
            Status = statusCode ?? StatusCodes.Status400BadRequest,
            Title = title,
            Type = type,
            Detail = detail,
            Instance = instance
        };
}

/// <summary>Builds a minimal, real <see cref="ControllerContext"/> for controller-level unit tests.</summary>
public static class ControllerTestHelpers
{
    /// <summary>
    /// Builds a <see cref="ControllerContext"/> whose <c>HttpContext.RequestServices</c> resolves
    /// the given <see cref="ITenantContextAccessor"/> (exactly what a controller's
    /// <c>HttpContext.RequestServices.GetRequiredService&lt;ITenantContextAccessor&gt;()</c> call
    /// would find in the real pipeline, post-TenantResolutionMiddleware), and whose
    /// <c>User</c> carries the given claims (standing in for a validated JWT's claims).
    /// </summary>
    /// <param name="tenantAccessor">The fake accessor to resolve.</param>
    /// <param name="claims">Claims to attach to the authenticated principal - typically a "sub" claim.</param>
    public static ControllerContext BuildContext(FakeTenantContextAccessor tenantAccessor, params Claim[] claims)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ITenantContextAccessor>(tenantAccessor);

        // RunsController/ApprovalsController call ControllerBase.Problem()/ValidationProblem(),
        // which lazily resolve ProblemDetailsFactory from HttpContext.RequestServices - the real
        // ASP.NET Core host registers this automatically via AddControllers(); a hand-built
        // ControllerContext for a direct-instantiation unit test must register it explicitly, or
        // those calls throw.
        services.AddSingleton<ProblemDetailsFactory, TestProblemDetailsFactory>();

        var httpContext = new DefaultHttpContext
        {
            RequestServices = services.BuildServiceProvider(),
            User = new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationType: "TestAuth"))
        };

        return new ControllerContext { HttpContext = httpContext };
    }
}
