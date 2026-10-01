// File: Program.cs
// The Worker's composition root - the ONLY file in this project, and the only file in the whole
// solution outside AgentPlatform.AgentRunner.Infrastructure itself, allowed to reference that
// namespace directly (per the Project structure convention). Its entire job is wiring: bind
// configuration, register Infrastructure's services (both the shared core and the worker-hosting
// half), wire NLog as the logging provider, and run the generic host. No business logic here.

using AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;
using NLog.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);

// Logging convention: Console.WriteLine and the bare AddConsole() provider are forbidden
// solution-wide. NLog replaces the default provider entirely; application code still only ever
// sees ILogger<T>.
builder.Logging.ClearProviders();
builder.Logging.AddNLog();

builder.Services.AddAgentRunnerInfrastructureCore(builder.Configuration);
builder.Services.AddAgentRunnerWorkerHost();

var host = builder.Build();
host.Run();
