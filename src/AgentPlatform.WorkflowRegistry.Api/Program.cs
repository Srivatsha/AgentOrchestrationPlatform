// File: Program.cs
// The Api's composition root - the only file in this project (alongside the Worker's own
// Program.cs) allowed to reference Infrastructure's namespace directly, per the Project
// structure convention. Wires NLog, the real Multi-Tenancy library (tenant resolution +
// isolation), this component's own services, and the three endpoint groups. No business logic
// belongs here.

using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.WorkflowRegistry.Api.Endpoints;
using AgentPlatform.WorkflowRegistry.Infrastructure.DependencyInjection;
using NLog.Web;

var builder = WebApplication.CreateBuilder(args);

// Logging convention: Console.WriteLine and the bare AddConsole() provider are forbidden
// solution-wide. NLog replaces the default provider entirely.
builder.Logging.ClearProviders();
builder.Host.UseNLog();

var tenancyConnectionString = builder.Configuration.GetConnectionString("Tenancy")
    ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

builder.Services.AddMultiTenancy(tenancyConnectionString);
builder.Services.AddWorkflowRegistry(builder.Configuration);

// --- CORS (Architect decision (4), recorded at build-agent-studio-ui's revision cycle 1):
// Studio is a browser SPA calling this Api's own save-draft endpoint directly (HttpWorkflowPublishClient
// in frontend/studio) from a different origin (its Vite dev server), so without a CORS policy the
// browser blocks the publish request before it is ever sent. Mirrors
// AgentPlatform.WebApiGateway.Api/Program.cs's own BrowserClientsCorsPolicy exactly: named, explicit
// origins only, never AllowAnyOrigin, which would defeat the bearer-token model's own protection.
const string BrowserClientsCorsPolicy = "BrowserClients";
builder.Services.AddCors(options =>
{
    options.AddPolicy(BrowserClientsCorsPolicy, policy => policy
        .WithOrigins("http://localhost:5173", "http://localhost:4173", "http://localhost:5174")
        .AllowAnyHeader()
        .AllowAnyMethod());
});

var app = builder.Build();

// CORS must run before tenant resolution (and any future authentication) so a preflight OPTIONS
// request (sent with no Authorization header) is answered correctly rather than rejected by that
// pipeline - same ordering rationale as the Gateway's own Program.cs.
app.UseCors(BrowserClientsCorsPolicy);

// Tenant resolution applies to every route EXCEPT the webhook trigger endpoint: a webhook caller
// authenticates via the trigger's own shared secret (see WebhookEndpoints.cs's header), never a
// tenant claim, and has none to present.
app.UseWhen(
    context => !context.Request.Path.StartsWithSegments("/api/v1/triggers"),
    branch => branch.UseTenantResolution());

app.MapWorkflowDefinitionEndpoints();
app.MapPromotionEndpoints();
app.MapWebhookEndpoints();

app.Run();

/// <summary>
/// Exposes the generated <c>Program</c> class to <c>WebApplicationFactory&lt;Program&gt;</c> in
/// the integration test project - top-level statements otherwise generate an internal Program
/// class invisible outside this assembly.
/// </summary>
public partial class Program
{
}
