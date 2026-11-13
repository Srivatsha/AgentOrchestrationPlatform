// File: Program.cs
// The Api's composition root - the only file in this project (alongside the Worker's own
// Program.cs) allowed to reference Infrastructure's namespace directly, per the Project structure
// convention. Wires NLog, the real Multi-Tenancy library (tenant resolution + isolation), this
// component's own services, and the endpoint group. No business logic belongs here.

using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.IdentityAccess.Infrastructure.DependencyInjection;
using AgentPlatform.ProjectsService.Infrastructure.DependencyInjection;
using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Api.Auth;
using AgentPlatform.ApprovalsHitl.Api.Endpoints;
using AgentPlatform.ApprovalsHitl.Infrastructure.DependencyInjection;
using NLog.Web;

var builder = WebApplication.CreateBuilder(args);

// Logging convention: Console.WriteLine and the bare AddConsole() provider are forbidden
// solution-wide. NLog replaces the default provider entirely.
builder.Logging.ClearProviders();
builder.Host.UseNLog();

var tenancyConnectionString = builder.Configuration.GetConnectionString("Tenancy")
    ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

builder.Services.AddMultiTenancy(tenancyConnectionString);
builder.Services.AddApprovalsHitl(builder.Configuration);

// build-admin-users: this API takes the same user tokens as the Gateway, so it enforces project membership
// itself through the single shared IProjectAccessPolicy (replacing AddApprovalsHitl's fail-closed default).
builder.Services.AddIdentityAccess(tenancyConnectionString);
builder.Services.AddProjectAccessPolicy(tenancyConnectionString);
builder.Services.AddScoped<AgentPlatform.ProjectsService.Application.Interfaces.IPermissionChecker, ProjectsPermissionCheckerAdapter>();
builder.Services.AddScoped<IApprovalProjectAccess, ApprovalsProjectAccess>();

// Two strictly separate token families (user tokens from the Gateway, service tokens from the
// Runner) - see Auth/ApprovalsAuthentication.cs. Fails startup if either key is missing.
builder.Services.AddApprovalsAuthentication(builder.Configuration);

// Resolving a task must wake the paused run, which lives in another process: use the real
// Durable Task publisher, not AddApprovalsHitl's in-memory default.
builder.Services.AddApprovalsHitlDurableTaskPublisher(builder.Configuration);

var app = builder.Build();

// Authentication first (it sets the principal the tenant claim is read from), then tenant
// resolution (401 when no tenant can be attributed), then authorization (named policies per route).
app.UseAuthentication();
app.UseTenantResolution();
app.UseAuthorization();

app.MapApprovalTaskEndpoints();

app.Run();

/// <summary>
/// Exposes the generated <c>Program</c> class to <c>WebApplicationFactory&lt;Program&gt;</c> in
/// an integration test project - top-level statements otherwise generate an internal Program
/// class invisible outside this assembly.
/// </summary>
public partial class Program
{
}
