// File: Program.cs
// The Api's composition root - the only file in this project (alongside the Worker's own
// Program.cs) allowed to reference Infrastructure's namespace directly, per the Project
// structure convention. Wires NLog, real JWT bearer token VALIDATION (added 2026-10-30 - see
// Auth/JwtValidationOptions.cs's own header for the real, pre-existing bug this fixes: this host
// never validated a bearer token at all, so no real browser request could ever resolve a tenant),
// the real Multi-Tenancy library (tenant resolution + isolation), this component's own services,
// and the three endpoint groups. No business logic belongs here.

using AgentPlatform.IdentityAccess.Infrastructure.DependencyInjection;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.ProjectsService.Infrastructure.DependencyInjection;
using AgentPlatform.WorkflowRegistry.Api.Auth;
using AgentPlatform.WorkflowRegistry.Api.Endpoints;
using AgentPlatform.WorkflowRegistry.Infrastructure.DependencyInjection;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using NLog.Web;

var builder = WebApplication.CreateBuilder(args);

// Logging convention: Console.WriteLine and the bare AddConsole() provider are forbidden
// solution-wide. NLog replaces the default provider entirely.
builder.Logging.ClearProviders();
builder.Host.UseNLog();

// --- Authentication: validates bearer tokens issued by the Gateway's own DevTokenIssuer - see
// Auth/JwtValidationOptions.cs's own header for why this host only validates, never issues.
var jwtOptions = builder.Configuration.GetSection(JwtValidationOptions.SectionName).Get<JwtValidationOptions>() ?? new JwtValidationOptions();
if (string.IsNullOrWhiteSpace(jwtOptions.SigningKeyBase64))
{
    throw new InvalidOperationException(
        "Jwt:SigningKeyBase64 is not configured. Set it via appsettings, an environment variable, " +
        "or user-secrets before starting this host - see Auth/JwtValidationOptions.cs. It must match " +
        "the Gateway's own Jwt:SigningKeyBase64 exactly.");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // MapInboundClaims = false, exactly matching the Gateway's own rationale (see that
        // component's Program.cs): AgentPlatform.MultiTenancy's ClaimBasedTenantResolutionStrategy
        // reads "tenant_id" literally, which ASP.NET Core's legacy inbound-claim-type remapping
        // would otherwise rewrite to an XML-namespace URI.
        options.MapInboundClaims = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(jwtOptions.SigningKeyBase64)),
            ValidateLifetime = true,
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    });

var tenancyConnectionString = builder.Configuration.GetConnectionString("Tenancy")
    ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

builder.Services.AddMultiTenancy(tenancyConnectionString);
builder.Services.AddWorkflowRegistry(builder.Configuration);

// Database personas are the only authorization authority (spec section 20): every Registry route except
// the shared-secret webhook asks IPermissionChecker, whose cache is request-scoped.
builder.Services.AddIdentityAccess(tenancyConnectionString);
builder.Services.AddRegistryPermissionPolicies();

// build-admin-users: project membership. The single shared policy plus the adapter that gives it the database personas.
builder.Services.AddProjectAccessPolicy(tenancyConnectionString);
builder.Services.AddScoped<AgentPlatform.ProjectsService.Application.Interfaces.IPermissionChecker, ProjectsPermissionCheckerAdapter>();

// --- CORS (Architect decision (4), recorded at build-agent-studio-ui's revision cycle 1):
// Studio is a browser SPA calling this Api's own save-draft endpoint directly (HttpWorkflowPublishClient
// in frontend/studio) from a different origin (its Vite dev server), so without a CORS policy the
// browser blocks the publish request before it is ever sent. Mirrors
// AgentPlatform.WebApiGateway.Api/Program.cs's own BrowserClientsCorsPolicy exactly: named, explicit
// origins only, never AllowAnyOrigin, which would defeat the bearer-token model's own protection.
//
// CORRECTED 2026-11-01 (real reported bug): this previously listed only :5173/:5174 - but Vite picks
// the next free port when an earlier one is already taken (scripts/dev-services-up.ps1's own
// Wait-ForConsole already polls :5173 through :5180 for exactly this reason), and every stale/orphaned
// dev-server instance left running from an earlier session pushes the next one further up that range.
// A browser landing on, say, :5177 got silently CORS-blocked - which surfaces to the user as the
// generic "Could not reach the server" network error, not an actual connectivity problem. Still an
// explicit, enumerated allowlist (never a wildcard/predicate "any localhost port"), just one that
// actually covers the real range this dev setup can land on.
const string BrowserClientsCorsPolicy = "BrowserClients";
// Cors:AdditionalOrigins mirrors the Gateway's setting: an explicit, enumerated allowlist extension
// (absolute http/https origins only, never a wildcard), so the isolated run-operations stack can serve
// the Console on :6174 without a code change.
var additionalCorsOrigins = (builder.Configuration.GetSection("Cors:AdditionalOrigins").Get<string[]>() ?? Array.Empty<string>())
    .Where(o => Uri.TryCreate(o, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) && o != "*")
    .ToArray();
builder.Services.AddCors(options =>
{
    options.AddPolicy(BrowserClientsCorsPolicy, policy => policy
        .WithOrigins(
            new[]
            {
                "http://localhost:4173",
                "http://localhost:5173", "http://localhost:5174", "http://localhost:5175", "http://localhost:5176",
                "http://localhost:5177", "http://localhost:5178", "http://localhost:5179", "http://localhost:5180",
            }.Concat(additionalCorsOrigins).ToArray())
        .AllowAnyHeader()
        .AllowAnyMethod());
});

var app = builder.Build();

// CORS must run before authentication/tenant resolution so a preflight OPTIONS request (sent with
// no Authorization header) is answered correctly rather than rejected by that pipeline - same
// ordering rationale as the Gateway's own Program.cs.
app.UseCors(BrowserClientsCorsPolicy);

// Authentication must run before tenant resolution (it reads validated claims off HttpContext.User)
// - same ordering rationale as the Gateway's own Program.cs. Skipped for the webhook endpoint for
// the same reason tenant resolution is skipped for it below (a shared-secret caller, no bearer
// token to present).
app.UseWhen(
    context => !context.Request.Path.StartsWithSegments("/api/v1/triggers"),
    branch => branch.UseAuthentication());

// Tenant resolution applies to every route EXCEPT the webhook trigger endpoint: a webhook caller
// authenticates via the trigger's own shared secret (see WebhookEndpoints.cs's header), never a
// tenant claim, and has none to present.
app.UseWhen(
    context => !context.Request.Path.StartsWithSegments("/api/v1/triggers"),
    branch => branch.UseTenantResolution());

// Authorization runs after authentication and tenant resolution (the permission handler needs both),
// and before endpoint execution, so body binding never runs for a refused caller.
app.UseAuthorization();

app.MapWorkflowDefinitionEndpoints();
app.MapPromotionEndpoints();
app.MapTriggerAdminEndpoints();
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
