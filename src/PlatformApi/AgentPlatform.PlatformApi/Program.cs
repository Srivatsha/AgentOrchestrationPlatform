// File: Program.cs
// The Platform API's composition root (build-platform-api-consolidation) - the web-zone executable that hosts the Web API
// Gateway, the Workflow Registry API and the Approvals API in ONE process on ONE port (default 5000). It is the only file in
// the host family allowed to reference Infrastructure namespaces, per the Project structure convention; the three *.Api
// projects are class libraries it composes (controllers via AddApplicationPart, minimal-API endpoints via their Map* methods).
//
// Authentication and authorization (spec sections 18 and 20): ONE setup. A user scheme (today's symmetric dev issuer) and a
// service scheme (asymmetric tokens validated with a PUBLIC key only, so this host can validate but never mint a service
// token) sit behind a selector; every authenticated request resolves to exactly one CallerPrincipal (User or Service);
// one authorization handler serves every policy, each of which names the principal kind AND the permission; service routes
// live only under /internal/v1. Anything that declares nothing is refused (deny-by-default fallback policy).
//
// Pipeline order: CORS, authentication, tenant resolution (the validated token's tenant claim: the user's tenant, or a
// service call's single acting tenant), principal resolution, authorization. Anonymous by design: health, dev-auth,
// Swagger, and the shared-secret webhook trigger. Background services (trigger scheduler, SLA escalations) are hosted here
// under SQL leases. No business logic belongs here.

using AgentPlatform.ApprovalsHitl.Api.Auth;
using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.Audit.SecretsAdapter;
using AgentPlatform.CredentialHosts.Infrastructure;
using AgentPlatform.ApprovalsHitl.Api.Endpoints;
using AgentPlatform.ApprovalsHitl.Infrastructure.DependencyInjection;
using AgentPlatform.Artifacts.Infrastructure;
using AgentPlatform.IdentityAccess.Application.Models;
using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.Observability.OpenTelemetry;
using AgentPlatform.PlatformApi;
using AgentPlatform.PlatformApi.InProcess;
using AgentPlatform.PlatformApi.Security.Authentication;
using AgentPlatform.PlatformApi.Security.Authorization;
using AgentPlatform.PlatformApi.Security.Principals;
using AgentPlatform.QueueConsumer.Infrastructure;
using AgentPlatform.QueuesService.Infrastructure.DependencyInjection;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using AgentPlatform.Secrets.Infrastructure;
using AgentPlatform.WebApiGateway.Api.Auth;
using AgentPlatform.WebApiGateway.Api.Controllers;
using AgentPlatform.WebApiGateway.Infrastructure.DependencyInjection;
using AgentPlatform.WorkflowRegistry.Infrastructure.DependencyInjection;
using AgentPlatform.WorkflowRegistry.Api.Endpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.OpenApi.Models;
using NLog.Web;

var builder = WebApplication.CreateBuilder(args);

// Logging convention: Console.WriteLine and the bare AddConsole() provider are forbidden
// solution-wide. NLog replaces the default provider entirely.
builder.Logging.ClearProviders();
builder.Host.UseNLog();
AgentPlatform.HostLogging.HostLoggingSetup.Apply(builder.Environment.IsDevelopment()); // async targets are flushed by LogManager.Shutdown on exit; console only in Development (build-scale-baseline).

// VS-04: the vault overlay runs BEFORE AddPlatformTelemetry, which binds Observability:Otlp:Headers while registering; a vault-held
// OTLP header must already be in configuration by then.
// --- Secrets seam (build-vault-secrets). Outside Development this host refuses to start when a secret sits in configuration, and reads the
// settings below from the vault instead: the database connection string when it carries credentials, the user-token signing key, and the
// Runner's PUBLIC service-token key (this host never receives the private key). In Development with no Secrets:Provider nothing changes.
VaultConfigOverlay.Overlay(builder.Configuration, builder.Configuration, builder.Environment, new Dictionary<string, SecretName>
{
    ["ConnectionStrings:Gateway"] = SecretNames.DatabaseConnection("platform"),
    ["Jwt:SigningKeyBase64"] = SecretNames.UserTokenSigningKey,
    ["ServiceAuth:PublicKeyPem"] = SecretNames.RunnerPublicKey,
    ["Observability:Otlp:Headers"] = SecretNames.OtlpHeaders,
});

// Telemetry (build-opentelemetry): the ONE adapter call. OTLP export only when Observability:Exporter=Otlp and an endpoint is set.
builder.Services.AddPlatformTelemetry(builder.Configuration);

// Platform audit (build-connector-credentials part 1b): the shared audit component writes audit.AuditEvents through the host's primary connection
// (ConnectionStrings:Gateway, resolved lazily after the vault overlay). The ASP.NET part makes the ambient caller context follow the request; the secrets
// adapter reports first reads, version changes and key-set refresh outcomes by secret NAME. The Admin read API is GET /api/v1/audit/events (audit.read).
builder.Services.AddPlatformAuditing(builder.Configuration, "Gateway", "platform-api");
builder.Services.AddAuditAspNetCore();

// build-platform-audit: every [Audited] endpoint writes its declared record (granted and denied), every 401 and 403 is written coalesced through the
// deferred background queue (never on the request thread), and an [Audited] endpoint that completes without its audit pipeline writes
// platform.request.unaudited. The persona names at the time come from the identity component. Each component's event types are registered below.
builder.Services.AddAuditDeferredQueue();
builder.Services.AddRequestAudit();
builder.Services.AddScoped<AgentPlatform.Audit.Application.IAuditPersonaResolver, AgentPlatform.PlatformApi.PlatformAuditPersonaResolver>();
builder.Services.AddSecretsAuditing();
builder.Services.AddPlatformSecrets(builder.Configuration, builder.Environment);

// --- One database by default. The merged host reads ConnectionStrings:Gateway (required, validated by AddWebApiGatewayCore)
// and lets the component-specific names default to it, so no component silently falls back to a hardcoded local instance.
var primaryConnection = builder.Configuration.GetConnectionString("Gateway");
if (!string.IsNullOrWhiteSpace(primaryConnection))
{
    foreach (var name in new[] { "WorkflowRegistry", "Tenancy", "ApprovalsHitl" })
    {
        if (string.IsNullOrWhiteSpace(builder.Configuration.GetConnectionString(name)))
        {
            builder.Configuration[$"ConnectionStrings:{name}"] = primaryConnection;
        }
    }
}

// --- Authentication: user scheme + asymmetric service scheme behind a selector, startup guards included. The dev token
// issuer (Auth/JwtOptions.cs explains why it is a placeholder for the real IdP) shares the Jwt section.
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection(JwtOptions.SectionName));
builder.Services.AddSingleton<DevTokenIssuer>();
builder.Services.AddPlatformAuthentication(builder.Configuration);
builder.Services.AddCallerPrincipals();

// VS-15: with the secrets seam active the user-token and Runner public key sets follow the vault without a restart (primary and secondary both valid).
if (builder.Services.GetSecretsSeamState()?.Active == true)
{
    builder.Services.AddHostedService<AgentPlatform.PlatformApi.PlatformKeySetRefresher>();
}

// --- Authorization: ONE policy provider and ONE handler for every policy of all three components. The provider builds a
// policy from its "kind:permission" name; the handler enforces the kind and asks the principal-aware checker.
builder.Services.AddSingleton<IAuthorizationPolicyProvider, CallerPolicyProvider>();
builder.Services.AddScoped<IAuthorizationHandler, CallerAuthorizationHandler>();

// --- CORS: the Console is a browser SPA on a different origin. Named, explicit origins only, never AllowAnyOrigin.
// Cors:AdditionalOrigins extends the allowlist (absolute http(s) origins, never a wildcard) without a code change.
const string BrowserClientsCorsPolicy = "BrowserClients";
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

// --- Components. Approvals first (its durable event publisher replaces the in-memory default), then the Gateway core, which
// registers Multi-Tenancy, the Workflow Registry, Identity Access, Projects (and with it the ONE IProjectAccessPolicy), the
// DTF client and the rest. The Gateway's DTF client registrations come last on purpose: the task hub client with the
// "no CLR type names" converter the Runner requires must be the one in use.
builder.Services.AddApprovalsHitl(builder.Configuration);
builder.Services.AddApprovalsHitlDurableTaskPublisher(builder.Configuration);
builder.Services.AddWebApiGatewayCore(builder.Configuration);

// Owner decision 2026-11-20 (build-destination-simplification): the destination binding rule over the host's primary connection, resolved at use time (after the vault overlay). A credential goes
// only to the destination of the connection a second person approved; nothing is listed per scope. The audit seams are implemented over the shared audit writer in this host (ConnectionWizardAudit.cs); the event types are registered here.
builder.Services.AddCredentialHostPolicy(
    sp => sp.GetRequiredService<IConfiguration>().GetConnectionString("Gateway")
        ?? throw new InvalidOperationException("ConnectionStrings:Gateway is required."));
builder.Services.AddSingleton<AgentPlatform.Audit.Domain.IAuditEventTypeProvider, AgentPlatform.PlatformApi.ConnectionWizardAuditEventTypes>();

// build-browser-connection-wizard A3/A4/A5 (owner, 2026-11-25): "logins by name". The service and its SQL stores (the tenant scope registry and the Credential asset reader); the entry namer (CredentialLogins:VaultEntryForm, Static or DynamicRole; the platform writes no login since revision 3 of project connections, and CredentialLogins:Store is obsolete and ignored); the audit adapter; and the event types.
builder.Services.AddCredentialLogins(
    sp => sp.GetRequiredService<IConfiguration>().GetConnectionString("Gateway")
        ?? throw new InvalidOperationException("ConnectionStrings:Gateway is required."));
AgentPlatform.PlatformApi.CredentialLoginHost.AddCredentialLoginsHost(builder.Services, builder.Configuration, builder.Environment);
builder.Services.AddSingleton<AgentPlatform.Audit.Domain.IAuditEventTypeProvider, AgentPlatform.WebApiGateway.Api.Audit.CredentialLoginAuditEventTypes>();
// build-project-connections D8: the six link event types (requested, change-requested, approved, rejected, withdrawn, removed), each REQUIRED.
builder.Services.AddSingleton<AgentPlatform.Audit.Domain.IAuditEventTypeProvider, AgentPlatform.WebApiGateway.Api.Audit.ProjectLinkAuditEventTypes>();

// build-platform-audit: the event types of every audited route family (Gateway controllers, Registry and Approvals minimal APIs, the audit export).
builder.Services.AddSingleton<AgentPlatform.Audit.Domain.IAuditEventTypeProvider, AgentPlatform.WebApiGateway.Api.Audit.GatewayAuditEventTypes>();
builder.Services.AddSingleton<AgentPlatform.Audit.Domain.IAuditEventTypeProvider, AgentPlatform.WorkflowRegistry.Api.Audit.RegistryAuditEventTypes>();
builder.Services.AddSingleton<AgentPlatform.Audit.Domain.IAuditEventTypeProvider, AgentPlatform.ApprovalsHitl.Api.Audit.ApprovalsAuditEventTypes>();
builder.Services.AddSingleton<AgentPlatform.Audit.Domain.IAuditEventTypeProvider, AgentPlatform.Audit.Api.AuditApiEventTypes>();
builder.Services.AddSingleton<AgentPlatform.Audit.Domain.IAuditEventTypeProvider, AgentPlatform.PlatformApi.PlatformHostAuditEventTypes>();
builder.Services.AddSingleton<AgentPlatform.ApprovalsHitl.Application.Interfaces.IApprovalEscalationAudit, AgentPlatform.PlatformApi.ApprovalEscalationAuditAdapter>();
builder.Services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.IConnectorTestAudit, AgentPlatform.PlatformApi.ConnectorTestAuditAdapter>();
builder.Services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IConnectionWizardAudit, AgentPlatform.PlatformApi.ConnectionWizardAuditAdapter>();
builder.Services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Wizard.IRelationalWizardAudit, AgentPlatform.PlatformApi.RelationalWizardAuditAdapter>();
builder.Services.AddScoped<AgentPlatform.AgentCatalog.Application.Connectors.Data.IQueryTestAudit, AgentPlatform.PlatformApi.QueryTestAuditAdapter>();

// The artifact store, READ-ONLY (build-connector-framework C49): a read-only backend reader, the metadata reader, the content reader, the audit log and
// the retention setting. No writer, deleter or purge exists in this host's provider. A configured backend with a missing or invalid active key stops
// the host here.
builder.Services.AddArtifactsReadOnly(
    builder.Configuration,
    primaryConnection ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;",
    builder.Environment.EnvironmentName);

// Api-layer registrations of each component (Application contracts only).
builder.Services.AddApprovalsApi();
builder.Services.AddWebApiGatewayApi();

// The Gateway-to-Approvals hop is in process: the Gateway's port implemented over the Approvals Application services.
builder.Services.AddScoped<AgentPlatform.WebApiGateway.Application.Interfaces.IApprovalTaskService, InProcessApprovalTaskService>();
builder.Services.AddScoped<AgentPlatform.WebApiGateway.Application.Interfaces.IApprovalCountReader, InProcessApprovalCountReader>();

// The Registry-to-Gateway hop is in process too: a fired trigger (the lease-guarded scheduler loop AND the shared-secret
// webhook route) starts its run by calling the Gateway run-start service directly, as the trigger-scheduler SERVICE ACCOUNT
// (real permission check in the database, trigger confined to its own workflow and tenant). No token is minted anywhere.
builder.Services.AddScoped<AgentPlatform.WorkflowRegistry.Application.Interfaces.IWorkflowRunTrigger, InProcessWorkflowRunTrigger>();

// build-queue-consumer: the ONE start-run seam every triggered start goes through (cron, webhook and queue items), and the queue worker around it. The worker is a lease-guarded
// background service (platformapi:queue-consumer) acting as the queue-consumer SERVICE account (svc.queues.consume, svc.runs.start-for-trigger); the host supplies the audit port,
// the trigger-administration audit port and the engine recovery port (over the Gateway's engine observer and its guarded final-status writer).
builder.Services.AddScoped<AgentPlatform.WebApiGateway.Application.Interfaces.ITriggeredRunStarter, TriggeredRunStarter>();
builder.Services.AddSingleton<AgentPlatform.Audit.Domain.IAuditEventTypeProvider, AgentPlatform.PlatformApi.QueueConsumerAuditEventTypes>();
builder.Services.AddScoped<AgentPlatform.WorkflowRegistry.Application.Interfaces.ITriggerAudit, AgentPlatform.PlatformApi.TriggerAuditAdapter>();
builder.Services.AddScoped<AgentPlatform.QueueConsumer.Application.IQueueConsumerAudit, AgentPlatform.PlatformApi.QueueConsumerAuditAdapter>();
builder.Services.AddScoped<AgentPlatform.WebApiGateway.Application.Interfaces.IEngineRunObserver>(
    sp => (AgentPlatform.WebApiGateway.Infrastructure.ExternalServices.DurableTaskWorkflowRunDispatcher)sp.GetRequiredService<AgentPlatform.WebApiGateway.Application.Interfaces.IWorkflowRunDispatcher>());
builder.Services.AddScoped<AgentPlatform.WebApiGateway.Application.Interfaces.IRunStatusRepairWriter>(
    sp => new AgentPlatform.WebApiGateway.Infrastructure.Persistence.SqlRunStatusRepairStore(
        sp.GetRequiredService<IConfiguration>().GetConnectionString("Gateway") ?? throw new InvalidOperationException("ConnectionStrings:Gateway is required.")));
builder.Services.AddScoped<AgentPlatform.QueueConsumer.Application.IRunEngineRecovery, AgentPlatform.PlatformApi.EngineRunRecoveryAdapter>();
builder.Services.AddScoped<AgentPlatform.QueueConsumer.Application.IQueueItemRunStartHook, QueueEmailArtifactGrantHook>(); // email attachment grant before dispatch (QC26 to QC31)
builder.Services.AddQueueConsumer(builder.Configuration);

// build-queue-dispatch (queue step 13): the two service-only routes (POST /internal/v1/runs/{runId}/queue-items and .../read) the Runner's Add to queue and Read queue items steps call.
// The host supplies the audit port over the shared writer and registers its event types; the caps are lower-only (QueueDispatch section, validated at start).
var queueDispatchOptions = new AgentPlatform.QueuesService.Application.Dispatch.QueueDispatchOptions();
builder.Configuration.GetSection(AgentPlatform.QueuesService.Application.Dispatch.QueueDispatchOptions.SectionName).Bind(queueDispatchOptions);
builder.Services.AddQueueDispatch(
    sp => sp.GetRequiredService<IConfiguration>().GetConnectionString("Gateway") ?? throw new InvalidOperationException("ConnectionStrings:Gateway is required."),
    queueDispatchOptions);
builder.Services.AddSingleton<AgentPlatform.Audit.Domain.IAuditEventTypeProvider, AgentPlatform.PlatformApi.QueueDispatchAuditEventTypes>();
builder.Services.AddScoped<AgentPlatform.QueuesService.Application.Interfaces.IQueueDispatchAudit, AgentPlatform.PlatformApi.QueueDispatchAuditAdapter>();
builder.Services.AddScoped<AgentPlatform.QueuesService.Application.Interfaces.IQueueTextRedactor, AgentPlatform.PlatformApi.QueueTextRedactorAdapter>(); // secrets-only redaction (emails kept) for item data; failure text uses the full filter
builder.Services.AddScoped<AgentPlatform.QueuesService.Application.Interfaces.IRunProjectValidator, AgentPlatform.PlatformApi.RunProjectValidator>(); // project of the run, tenant-filtered, no membership question

// build-email-intake: the intake routes (project-scoped user routes through IProjectAccessPolicy) and the dispatcher that turns stored messages into queue items or
// runs as the email-intake SERVICE ACCOUNT (database-checked per message, idempotent by email:<MessageId>), under the SQL lease platformapi:intake-dispatcher and
// gated by EmailIntake:Enabled (default false). No mail library, mail server or Broker is reached from this host (EI-C03).
AgentPlatform.EmailIntake.Infrastructure.EmailIntakeServiceCollectionExtensions.AddEmailIntakePlatformApi(
    builder.Services, builder.Configuration, builder.Environment.EnvironmentName,
    sp => sp.GetRequiredService<IConfiguration>().GetConnectionString("Gateway") ?? throw new InvalidOperationException("ConnectionStrings:Gateway is required."));
Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions.TryAddSingleton<AgentPlatform.Coordination.Application.IDistributedLeaseFactory>(builder.Services, sp => new AgentPlatform.Coordination.Infrastructure.SqlDistributedLeaseFactory(
    sp.GetRequiredService<IConfiguration>().GetConnectionString("Gateway") ?? throw new InvalidOperationException("ConnectionStrings:Gateway is required.")));
builder.Services.AddScoped<AgentPlatform.EmailIntake.Application.IIntakeCallerContext, PlatformIntakeCallerContext>();
builder.Services.AddScoped<AgentPlatform.EmailIntake.Application.IIntakeServicePermission, IntakeServicePermission>();
builder.Services.AddScoped<AgentPlatform.EmailIntake.Application.IIntakeRunStarter, InProcessIntakeRunStarter>();
if (AgentPlatform.Coordination.Infrastructure.CoordinationServiceCollectionExtensions.AreBackgroundServicesEnabled(builder.Configuration))
{
    builder.Services.AddHostedService<AgentPlatform.EmailIntake.Infrastructure.IntakeDispatcherHostedService>(); // a background service like the others: off with BackgroundServices:Enabled=false
}

// Background services (BackgroundServices:Enabled, default true): the trigger scheduler (formerly the Registry Worker) and the
// SLA escalation sweep (formerly the Approvals Worker). Each runs under its own SQL lease, so with several API instances
// exactly one instance runs each at a time.
builder.Services.AddWorkflowRegistryBackgroundServices(builder.Configuration);
builder.Services.AddApprovalsHitlBackgroundServices(builder.Configuration);
builder.Services.AddQueueConsumerBackgroundServices(builder.Configuration);

builder.Services.AddControllers()
    .AddApplicationPart(typeof(RunsController).Assembly)
    .AddApplicationPart(typeof(AgentPlatform.Audit.Api.AuditEventsController).Assembly);

// --- OpenAPI published from day one; SERVING it anonymously is gated to Development or an explicit opt-in (see below).
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo { Title = "AgentPlatform Platform API", Version = "v1" });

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
    options.CustomSchemaIds(type => type.FullName);
    options.ResolveConflictingActions(descriptions => descriptions.First());
});

var app = builder.Build();

// Operator maintenance mode (provider-key encryption): a command-line switch, never an HTTP endpoint (the platform has no
// platform-admin role). The host is built so it shares the configuration, but it does not start listening.
if (AgentPlatform.PlatformApi.ProviderKeyMaintenanceCommand.IsRequested(args))
{
    Environment.ExitCode = await AgentPlatform.PlatformApi.ProviderKeyMaintenanceCommand.RunAsync(app.Services, args);
    return;
}

// Trace edge (build-opentelemetry, security controls T1/T3): first in the pipeline. A public request's caller-supplied
// traceparent never becomes the run's trace id or forces sampling (a new root with a link is started instead); only
// /internal/v1 continues a parent. Inbound baggage and tracestate headers are dropped here.
// /internal/v1 continues the parent only for a validated SERVICE token (decided here, per request, by authenticating it; an anonymous or
// user caller is re-rooted like any public one).
app.UsePublicTraceEdge(async context =>
{
    var result = await context.AuthenticateAsync(PlatformAuthSchemes.Service).ConfigureAwait(false);
    return result.Succeeded && result.Principal?.FindFirst(PlatformClaims.PrincipalKind)?.Value == PlatformClaims.KindService;
});

// Swagger documents the full API surface, including the dev-only token-mint route, so serving it is gated exactly like the
// dev-token issuer: on by default in Development, off elsewhere unless explicitly opted into.
if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

// CORS must run before authentication so a preflight OPTIONS request (no Authorization header) is answered correctly.
app.UseCors(BrowserClientsCorsPolicy);

// build-platform-audit: before authentication, so the 401 and 403 answers of every later stage are seen and audited (coalesced, deferred).
app.UseRequestAudit();

// build-simple-approvals: marks the audit record of a request in which a maker approved their own item (the tenant does not require a second person); runs inside the request audit's wrapper.
app.UseSelfApprovalAuditMarker();

app.UseAuthentication();

// Tenant resolution reads validated claims, so it runs after authentication and before authorization: a request that cannot
// be attributed to a tenant is rejected (401) before any policy or handler runs. Skipped for dev-auth (issuing a token happens
// before a caller has one), health checks, Swagger and the webhook trigger (a shared-secret caller with no token and no tenant claim).
app.UseWhen(
    context => !context.Request.Path.StartsWithSegments("/api/v1/dev-auth")
        && !context.Request.Path.StartsWithSegments("/health")
        && !context.Request.Path.StartsWithSegments("/swagger")
        && !context.Request.Path.StartsWithSegments("/api/v1/triggers"),
    branch =>
    {
        branch.UseTenantResolution();

        // Exactly one principal per request: a user (tenant + subject) or a registered, active service account.
        branch.UseCallerPrincipals();

        // The Tier 4 services' host-populated caller context is for PEOPLE only; a service principal never populates it.
        branch.UseWhen(
            context => context.RequestServices.GetRequiredService<ICallerPrincipalAccessor>().Current?.Kind == PrincipalKind.User,
            people => people.UseTier4CallerContextPopulation());
    });

app.UseAuthorization();

app.MapControllers();
app.MapWorkflowDefinitionEndpoints();
app.MapPromotionEndpoints();
app.MapTriggerAdminEndpoints();
app.MapWebhookEndpoints();
app.MapApprovalTaskEndpoints();
AgentPlatform.PlatformApi.QueueDispatchEndpoints.MapQueueDispatchEndpoints(app);

// Explicitly anonymous: the health endpoint (real-dependency checks, no data).
app.MapHealthChecks("/health").AllowAnonymous();

// A graceful stop returns from Run; the finally flushes the async NLog queues (the ProcessExit hook covers the rest).
try
{
    app.Run();
}
finally
{
    NLog.LogManager.Shutdown();
}

/// <summary>
/// Exposes the generated <c>Program</c> class to <c>WebApplicationFactory&lt;Program&gt;</c> in the integration test
/// projects - top-level statements otherwise generate an internal Program class invisible outside this assembly.
/// </summary>
public partial class Program
{
}
