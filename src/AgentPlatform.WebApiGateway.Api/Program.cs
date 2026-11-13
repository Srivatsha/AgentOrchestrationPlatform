// File: Program.cs
// The Api's composition root - the only file in this project allowed to reference Infrastructure's
// namespace directly, per the Project structure convention. Wires NLog, real JWT bearer
// authentication against this component's own dev-only token issuer (see Auth/JwtOptions.cs's
// file header for the full placeholder-pending-a-real-IdP account), permission-based policy
// authorization, the real Multi-Tenancy tenant-resolution pipeline, this component's own services
// (via AddWebApiGatewayCore), health checks against real dependencies, named-origin CORS for the
// Console/Studio browser SPAs, and OpenAPI. No business logic belongs here.

using System.Text;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Contracts;
using AgentPlatform.WebApiGateway.Api.Filters;
using AgentPlatform.WebApiGateway.Api.Validation;
using AgentPlatform.WebApiGateway.Infrastructure.DependencyInjection;
using FluentValidation;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using NLog.Web;

var builder = WebApplication.CreateBuilder(args);

// Logging convention: Console.WriteLine and the bare AddConsole() provider are forbidden
// solution-wide. NLog replaces the default provider entirely.
builder.Logging.ClearProviders();
builder.Host.UseNLog();

// --- Authentication: real JWT bearer middleware against this component's own dev-only issuer.
// See Auth/JwtOptions.cs's file header before changing anything in this block - it is a
// deliberate, documented placeholder for whichever real IdP (Entra ID/Okta/Keycloak) gets chosen.
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
builder.Services.AddSingleton<DevTokenIssuer>();

var jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
if (string.IsNullOrWhiteSpace(jwtOptions.SigningKeyBase64))
{
    throw new InvalidOperationException(
        "Jwt:SigningKeyBase64 is not configured. Set it via appsettings, an environment variable, " +
        "or user-secrets before starting this host - see Auth/JwtOptions.cs.");
}

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        // Keep claim types exactly as issued ("sub", "tenant_id") rather than ASP.NET
        // Core's legacy inbound-claim-type remapping to XML-namespace URIs - this is what lets
        // AgentPlatform.MultiTenancy's ClaimBasedTenantResolutionStrategy read "tenant_id"
        // literally, and this Api's own controllers read "sub" literally.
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
            ClockSkew = TimeSpan.FromSeconds(30)
        };

        // OWASP A09: authentication failures and authorization denials must be logged with
        // enough context to investigate. Verified directly (not assumed): nlog.config's
        // "Microsoft.*" rule's final="true" only takes effect for events that actually match its
        // level range (Warn+) - an Info-level framework log line (e.g. DefaultAuthorizationService's
        // own "Authorization failed" message) falls through untouched to the catch-all "*" Info
        // rule below it, so nothing here is rescuing a log line that would otherwise be dropped.
        // These three handlers exist anyway because they are a strictly better source of record
        // than incidental framework fallthrough: one explicit line per denial, under this
        // component's own logger category, carrying method/path/remote-IP/subject together in a
        // single structured message rather than whatever shape an internal framework log happens
        // to take.
        options.Events = new JwtBearerEvents
        {
            OnAuthenticationFailed = context =>
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>();
                logger.LogWarning(
                    context.Exception,
                    "JWT authentication failed for {Method} {Path} from {RemoteIp}.",
                    context.Request.Method, context.Request.Path, context.HttpContext.Connection.RemoteIpAddress);
                return Task.CompletedTask;
            },
            OnChallenge = context =>
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>();
                logger.LogWarning(
                    "Unauthenticated request challenged for {Method} {Path} from {RemoteIp}: {Error}.",
                    context.Request.Method, context.Request.Path, context.HttpContext.Connection.RemoteIpAddress, context.ErrorDescription);
                return Task.CompletedTask;
            },
            OnForbidden = context =>
            {
                var logger = context.HttpContext.RequestServices.GetRequiredService<ILogger<Program>>();
                var subject = context.HttpContext.User.FindFirst("sub")?.Value ?? "(unknown)";
                logger.LogWarning(
                    "Authorization denied for {Method} {Path}: subject {Subject} does not satisfy the required policy.",
                    context.Request.Method, context.Request.Path, subject);
                return Task.CompletedTask;
            }
        };
    });

// --- Authorization: named policies only, per component-technical-specification.md §3's Security
// checklist - no role checks inlined in controller bodies.
builder.Services.AddScoped<IAuthorizationHandler, PermissionAuthorizationHandler>();
builder.Services.AddScoped<IAuthorizationHandler, StartWorkflowAuthorizationHandler>();
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(AuthorizationPolicyNames.CanStartRun, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.RunsStart, allowTriggerCaller: true)))
    .AddPolicy(AuthorizationPolicyNames.CanRerunRun, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.RunsStart)))
    .AddPolicy(AuthorizationPolicyNames.CanViewWorkflow, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.WorkflowsView)))
    .AddPolicy(AuthorizationPolicyNames.CanAuthorWorkflow, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.WorkflowsAuthor)))
    .AddPolicy(AuthorizationPolicyNames.CanReadRun, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.RunsView)))
    .AddPolicy(AuthorizationPolicyNames.CanCancelRun, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.RunsCancel)))
    .AddPolicy(AuthorizationPolicyNames.CanResolveApproval, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.ApprovalsResolve)))
    .AddPolicy(AuthorizationPolicyNames.CanReadConnectorCatalog, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.WorkflowsView)))
    .AddPolicy(AuthorizationPolicyNames.CanViewAgent, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.AgentsView)))
    .AddPolicy(AuthorizationPolicyNames.CanManageAgent, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.AgentsManage)))
    .AddPolicy(AuthorizationPolicyNames.CanPublishAgent, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.AgentsPublish)))
    .AddPolicy(AuthorizationPolicyNames.CanManageTool, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.ToolsManage)))
    .AddPolicy(AuthorizationPolicyNames.CanPublishTool, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.ToolsPublish)))
    .AddPolicy(AuthorizationPolicyNames.CanManageLlmSettings, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.LlmSettingsManage)))
    .AddPolicy(AuthorizationPolicyNames.CanViewUsage, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.UsageView)))
    .AddPolicy(AuthorizationPolicyNames.CanManagePersonas, p => p.AddRequirements(new PermissionRequirement(PermissionCodes.PersonasManage)));

// --- CORS: Console and Studio are both browser SPAs served from a different origin than this
// Api (Vite dev servers on their own localhost ports; a real deployment would serve them from a
// CDN/static host origin too). Named, explicit origins only - never AllowAnyOrigin, which would
// defeat the bearer-token model's own protection. build-agent-studio-ui's dispatch brief is the
// first chunk to actually need this Gateway called from a running browser session (Studio's
// connector-catalog palette fetch); build-console-ui will read from the same allowlist as its own
// dev server origin lands on a port, per that chunk's own future wiring.
//
// CORRECTED 2026-11-01 (real reported bug, same fix as WorkflowRegistry.Api/Program.cs's own
// identical policy): this only listed :5173/:5174, but Vite picks the next free port whenever an
// earlier one is taken - scripts/dev-services-up.ps1's own Wait-ForConsole already polls :5173
// through :5180 for exactly this reason. A browser that landed on, say, :5177 was silently
// CORS-blocked, surfacing to the user as the generic "Could not reach the server" network error
// rather than an actual connectivity problem. Still an explicit, enumerated allowlist - just one
// that actually covers the real range this dev setup can land on.
const string BrowserClientsCorsPolicy = "BrowserClients";

// Cors:AdditionalOrigins lets a developer (or a deployment) add a named Console origin without a code
// change - for example the isolated run-operations stack serves the Console on :6174. Still an
// explicit, enumerated allowlist: entries must be absolute http(s) origins, never a wildcard.
var additionalOrigins = (builder.Configuration.GetSection("Cors:AdditionalOrigins").Get<string[]>() ?? Array.Empty<string>())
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
            }.Concat(additionalOrigins).ToArray())
        .AllowAnyHeader()
        .AllowAnyMethod());
});

// The Approvals client forwards the caller's own bearer token (section 22).
builder.Services.AddHttpContextAccessor();
// build-admin-users: the per-request face of the single project-access policy.
builder.Services.AddScoped<CallerProjectAccess>();
builder.Services.AddScoped<AgentPlatform.WebApiGateway.Application.Interfaces.ICallerBearerToken, HttpContextCallerBearerToken>();

// --- Input validation (OWASP A03/§3 Security checklist).
builder.Services.AddScoped<IValidator<StartRunHttpRequest>, StartRunHttpRequestValidator>();
builder.Services.AddScoped<IValidator<ResolveApprovalHttpRequest>, ResolveApprovalHttpRequestValidator>();
builder.Services.AddScoped<IdempotencyKeyActionFilter>();

// --- This component's own Application/Infrastructure wiring, plus the real Multi-Tenancy and
// Workflow Registry dependencies it composes. This call also registers the two real-dependency
// health checks (DatabaseHealthCheck, RegistryReachabilityHealthCheck) - see that method's own
// file header for why they're registered there rather than here.
builder.Services.AddWebApiGatewayCore(builder.Configuration);

builder.Services.AddControllers();

// --- OpenAPI published from day one (§3 Deliverables) - this is the contract build-console-ui
// and build-agent-studio-ui build against. Generation itself is always registered (so the spec
// artifact exists), but per security-agent review of this chunk, SERVING it anonymously
// (UseSwagger/UseSwaggerUI below) is gated to Development or an explicit opt-in - see that gate
// for the full rationale.
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "AgentPlatform Web API Gateway", Version = "v1" });

    var bearerScheme = new OpenApiSecurityScheme
    {
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.Http,
        Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
    };
    options.AddSecurityDefinition("Bearer", bearerScheme);
    options.AddSecurityRequirement(new OpenApiSecurityRequirement { [bearerScheme] = Array.Empty<string>() });
});

var app = builder.Build();

// Anonymous, unconditional Swagger UI/spec exposure in every environment is a real attack-surface
// leak (it documents the full authenticated API surface, including the dev-only token-mint route,
// to anyone who can reach the host) - per security-agent review of this chunk, serving it is
// gated exactly like the dev-token issuer itself: on by default in Development, off elsewhere
// unless explicitly opted into.
if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// CORS must run before authentication/authorization so a preflight OPTIONS request (sent with no
// Authorization header) is answered correctly rather than rejected by the auth pipeline.
app.UseCors(BrowserClientsCorsPolicy);

app.UseAuthentication();

// Tenant resolution runs after authentication (it reads validated claims) and before
// authorization, so a request that cannot be attributed to a tenant is rejected (401) before any
// permission policy or controller action runs. Excluded from dev-auth (issuing a token happens
// before a caller has one), health checks, and Swagger - none of these touch tenant-scoped data.
app.UseWhen(
    context => !context.Request.Path.StartsWithSegments("/api/v1/dev-auth")
        && !context.Request.Path.StartsWithSegments("/health")
        && !context.Request.Path.StartsWithSegments("/swagger"),
    branch =>
    {
        branch.UseTenantResolution();

        // Added 2026-10-29 (Tier 5): populates all four Tier 4 chunks' host-populated
        // ICallerContextAccessor for this request - see CallerContextMiddlewareExtensions.cs's
        // own header for why one shared middleware, placed right after tenant resolution, rather
        // than a per-controller claim lookup.
        branch.UseTier4CallerContextPopulation();
    });

app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health");

app.Run();

/// <summary>
/// Exposes the generated <c>Program</c> class to <c>WebApplicationFactory&lt;Program&gt;</c> in
/// the integration/controller test project - top-level statements otherwise generate an internal
/// Program class invisible outside this assembly.
/// </summary>
public partial class Program
{
}
