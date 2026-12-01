// File: Program.cs
// The composition root - the ONLY file in this project (and the only place in the whole
// component) allowed to reference Infrastructure's namespace directly, per the Project
// structure convention. Wires NLog as the logging provider and Infrastructure's real,
// SQL-Server-backed CredentialBroker registration into DI, then maps the two credential
// endpoints. No policy/audit/backend logic belongs here - see CredentialEndpoints.cs and
// CredentialBrokerServiceCollectionExtensions.cs for where that actually lives.
//
// DEPLOYMENT BOUNDARY NOTE (component-technical-specification.md §11's Do-not list and the
// blueprint's placement decision): this process is meant to run as its own service, reachable
// only from the execution-plane network segment - never co-located with build-web-api-gateway.
// There is no real network to isolate on this single development machine, so that boundary is
// not something this Program.cs can enforce by itself; it is enforced at the deployment layer
// (infra/k8s/base/execution/credential-broker-deployment.yaml's network-segment label,
// infra/terraform/network-policy.tf's credential_broker_isolation NetworkPolicy). This
// comment - and the Kestrel binding in appsettings.json - documents the intended boundary so a
// future deploy of this Api project is never accidentally placed on the Web API's ingress path.

using AgentPlatform.Audit.AspNetCore;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.Audit.SecretsAdapter;
using AgentPlatform.CredentialBroker.Api.Authentication;
using AgentPlatform.CredentialBroker.Api.Endpoints;
using AgentPlatform.CredentialBroker.Infrastructure.DependencyInjection;
using AgentPlatform.CredentialHosts.Infrastructure;
using AgentPlatform.Observability.OpenTelemetry;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using AgentPlatform.Secrets.Infrastructure;

using NLog.Web;

var builder = WebApplication.CreateBuilder(args);

// Logging convention: Console.WriteLine and the bare AddConsole() provider are forbidden
// solution-wide. Clear whatever default providers the host wired and replace them with NLog,
// configured via nlog.config with Console + rolling File targets.
builder.Logging.ClearProviders();
builder.Host.UseNLog();
AgentPlatform.HostLogging.HostLoggingSetup.Apply(builder.Environment.IsDevelopment()); // async targets are flushed by LogManager.Shutdown on exit; console only in Development (build-scale-baseline).

// CC-F01: outside Development and Test the Broker refuses a plain-HTTP listener on a non-loopback address (the secret and the service token would cross the network in clear).
BrokerListenerGuard.Validate(builder.Configuration, builder.Environment.EnvironmentName);

// VS-04: the vault overlay runs BEFORE AddPlatformTelemetry, which binds Observability:Otlp:Headers while registering; a vault-held
// OTLP header must already be in configuration by then.
// Secrets seam (build-vault-secrets): a database connection string that carries credentials comes from the vault; the production guard refuses
// secrets in configuration; the Broker's secret store (its OWN path prefix, separate from the platform provider) backs the ISecretBackend.
VaultConfigOverlay.Overlay(builder.Configuration, builder.Configuration, builder.Environment,
    new Dictionary<string, SecretName>
    {
        ["ConnectionStrings:CredentialBrokerDatabase"] = SecretNames.DatabaseConnection("broker"),
        ["Observability:Otlp:Headers"] = SecretNames.OtlpHeaders,
    });

// Telemetry (build-opentelemetry): the ONE adapter call. OTLP export only when Observability:Exporter=Otlp and an endpoint is set.
builder.Services.AddPlatformTelemetry(builder.Configuration);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

// Platform audit (build-connector-credentials part 1b): the shared audit component writes to audit.AuditEvents in the Broker's own database. The ASP.NET
// part makes the ambient caller context follow the request (real remote address, trusted-proxy forwarding, validated claims, signed host claim). The
// secrets adapter reports first reads, version changes and key-set refresh outcomes by secret NAME. Registered before the secret store so the sink exists.
builder.Services.AddPlatformAuditing(builder.Configuration, "CredentialBrokerDatabase", "credential-broker");
builder.Services.AddAuditAspNetCore();
builder.Services.AddSecretsAuditing();

builder.Services.AddBrokerSecretStore(builder.Configuration, builder.Environment);
builder.Services.AddCredentialBroker(builder.Configuration, builder.Environment);

// build-destination-simplification (binding rule): the host decision service reads connection revisions with the Broker's own platform connection string, resolved at use time
// (after the vault overlay, and after any test host override). A credential is issued only for the destination of the revision it belongs to.
builder.Services.AddCredentialHostPolicy(sp => sp.GetRequiredService<IConfiguration>().GetConnectionString("CredentialBrokerDatabase")
    ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;");

// build-connector-credentials: the Broker authenticates every caller (a Runner service token with the Broker's own audience, mapped to an active
// tenancy.ServiceAccounts row holding svc.credentials.lease or svc.credentials.revoke). Registered after the secret store so the Runner's public key
// can be read from it. The fallback policy denies every endpoint that declares nothing.
builder.Services.AddBrokerServiceAuthentication(builder.Configuration);

var app = builder.Build();

// A lease response carries the credential value once: no response of this host may be cached by anything between it and its caller.
app.Use(async (context, next) =>
{
    context.Response.OnStarting(() =>
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        return Task.CompletedTask;
    });
    await next().ConfigureAwait(false);
});

// Development only, and it serves the API schema only (never a credential); the credential routes below stay behind authentication.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseAuthentication();
app.UseAuthorization();

app.MapCredentialEndpoints();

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
/// Exposes the generated <c>Program</c> class to <c>WebApplicationFactory&lt;Program&gt;</c> so the host-boot tests can start this host
/// in memory - top-level statements otherwise generate an internal Program class invisible outside this assembly.
/// </summary>
public partial class Program
{
}
