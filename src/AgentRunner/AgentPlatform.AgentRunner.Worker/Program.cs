// File: Program.cs
// The Worker's composition root - the ONLY file in this project, and the only file in the whole
// solution outside AgentPlatform.AgentRunner.Infrastructure itself, allowed to reference that
// namespace directly (per the Project structure convention). Its entire job is wiring: bind
// configuration, register Infrastructure's services (both the shared core and the worker-hosting
// half), wire NLog as the logging provider, and run the generic host. No business logic here.

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.Audit.Infrastructure;
using AgentPlatform.Audit.SecretsAdapter;
using AgentPlatform.Observability.OpenTelemetry;
using AgentPlatform.Secrets.Application;
using AgentPlatform.Secrets.Domain;
using AgentPlatform.Secrets.Infrastructure;
using NLog.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);

// Logging convention: Console.WriteLine and the bare AddConsole() provider are forbidden
// solution-wide. NLog replaces the default provider entirely; application code still only ever
// sees ILogger<T>.
builder.Logging.ClearProviders();
builder.Logging.AddNLog();
AgentPlatform.HostLogging.HostLoggingSetup.Apply(builder.Environment.IsDevelopment()); // async targets are flushed by LogManager.Shutdown on exit; console only in Development (build-scale-baseline).

// Service-token signing key: configured, or (Development only) generated once into the git-ignored dev key directory;
// outside Development a missing key stops the host here, before any run needs a token. With Secrets:Provider set the key is read from the
// vault by the token issuer and this step stands aside.
AgentPlatform.AgentRunner.Infrastructure.ExternalServices.ServiceKeyBootstrap.EnsureConfigured(builder.Configuration, builder.Environment.IsDevelopment());

// Secrets seam (build-vault-secrets): outside Development the host refuses to start when a secret sits in configuration, database connection
// strings that carry credentials come from the vault, and the artifact key ring, LLM key ring, S3 keys and the service-token private key are read
// through the secrets provider. In Development with no Secrets:Provider nothing changes. Registered before the components so its warm-up runs
// before their services.
VaultConfigOverlay.Overlay(builder.Configuration, builder.Configuration, builder.Environment, new Dictionary<string, SecretName>
{
    ["ConnectionStrings:AgentRunner"] = SecretNames.DatabaseConnection("runner"),
    ["ConnectionStrings:Tenancy"] = SecretNames.DatabaseConnection("tenancy"),
    ["ConnectionStrings:DurableTaskSqlServer"] = SecretNames.DatabaseConnection("durable-task"),
    ["Observability:Otlp:Headers"] = SecretNames.OtlpHeaders,
});
// Platform audit (build-connector-credentials part 1b): audit.AuditEvents in the Runner's own database. The secrets adapter reports first reads, version
// changes and key-set refresh outcomes by secret NAME, buffered in memory until the first successful database connection.
builder.Services.AddPlatformAuditing(builder.Configuration, "AgentRunner", "agent-runner-worker");
builder.Services.AddSecretsAuditing();
builder.Services.AddPlatformSecrets(builder.Configuration, builder.Environment);

// Telemetry (build-opentelemetry): the ONE adapter call. OTLP export only when Observability:Exporter=Otlp and an endpoint is set.
builder.Services.AddPlatformTelemetry(builder.Configuration);

builder.Services.AddAgentRunnerInfrastructureCore(builder.Configuration, builder.Environment.EnvironmentName);
builder.Services.AddAgentRunnerWorkerHost();
builder.Services.AddRunnerAuditing();

var host = builder.Build();

// Operator maintenance mode (build-connector-framework): --artifact-kek-counts and --rewrap-artifact-keys run against the same configuration the
// Runner uses and exit; the worker loops do not start (no host.Run()).
if (AgentPlatform.AgentRunner.Infrastructure.Orchestration.ArtifactKeyMaintenanceCommand.IsRequested(args))
{
    Environment.ExitCode = await AgentPlatform.AgentRunner.Infrastructure.Orchestration.ArtifactKeyMaintenanceCommand.RunAsync(host.Services, args);
    return;
}

if (AgentPlatform.AgentRunner.Infrastructure.Orchestration.DevDocumentReadCommand.IsRequested(args)) { Environment.ExitCode = await AgentPlatform.AgentRunner.Infrastructure.Orchestration.DevDocumentReadCommand.RunAsync(host.Services, args); return; } // Development-only PDF try-out (build-pdf-document-reading).
if (AgentPlatform.AgentRunner.Infrastructure.Orchestration.DevTableReadCommand.IsRequested(args)) { Environment.ExitCode = await AgentPlatform.AgentRunner.Infrastructure.Orchestration.DevTableReadCommand.RunAsync(host.Services, args); return; } // Development-only CSV/xlsx try-out (build-tabular-file-reading T3).
// A graceful stop returns from Run; the finally flushes the async NLog queues (the ProcessExit hook also covers the early-return commands above).
try
{
    host.Run();
}
finally
{
    NLog.LogManager.Shutdown();
}
