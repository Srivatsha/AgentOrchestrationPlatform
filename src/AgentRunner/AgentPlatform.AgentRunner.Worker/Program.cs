// File: Program.cs
// The Worker's composition root - the ONLY file in this project, and the only file in the whole
// solution outside AgentPlatform.AgentRunner.Infrastructure itself, allowed to reference that
// namespace directly (per the Project structure convention). Its entire job is wiring: bind
// configuration, register Infrastructure's services (both the shared core and the worker-hosting
// half), wire NLog as the logging provider, and run the generic host. No business logic here.

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using AgentPlatform.Observability.OpenTelemetry;
using NLog.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);

// Logging convention: Console.WriteLine and the bare AddConsole() provider are forbidden
// solution-wide. NLog replaces the default provider entirely; application code still only ever
// sees ILogger<T>.
builder.Logging.ClearProviders();
builder.Logging.AddNLog();

// Service-token signing key: configured, or (Development only) generated once into the git-ignored dev key directory;
// outside Development a missing key stops the host here, before any run needs a token.
AgentPlatform.AgentRunner.Infrastructure.ExternalServices.ServiceKeyBootstrap.EnsureConfigured(builder.Configuration, builder.Environment.IsDevelopment());

// Telemetry (build-opentelemetry): the ONE adapter call. OTLP export only when Observability:Exporter=Otlp and an endpoint is set.
builder.Services.AddPlatformTelemetry(builder.Configuration);

builder.Services.AddAgentRunnerInfrastructureCore(builder.Configuration, builder.Environment.EnvironmentName);
builder.Services.AddAgentRunnerWorkerHost();

var host = builder.Build();

// Operator maintenance mode (build-connector-framework): --artifact-kek-counts and --rewrap-artifact-keys run against the same configuration the
// Runner uses and exit; the worker loops do not start (no host.Run()).
if (AgentPlatform.AgentRunner.Infrastructure.Orchestration.ArtifactKeyMaintenanceCommand.IsRequested(args))
{
    Environment.ExitCode = await AgentPlatform.AgentRunner.Infrastructure.Orchestration.ArtifactKeyMaintenanceCommand.RunAsync(host.Services, args);
    return;
}

if (AgentPlatform.AgentRunner.Infrastructure.Orchestration.DevDocumentReadCommand.IsRequested(args)) { Environment.ExitCode = await AgentPlatform.AgentRunner.Infrastructure.Orchestration.DevDocumentReadCommand.RunAsync(host.Services, args); return; } // Development-only PDF try-out (build-pdf-document-reading).
host.Run();
