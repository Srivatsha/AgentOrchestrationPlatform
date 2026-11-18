// File: Program.cs
// The Runner's composition root - the ONLY file in this project, and the only file
// in the whole solution outside Infrastructure itself, allowed to reference
// Infrastructure's namespace directly (per the Project structure convention). Its
// entire job is wiring: bind configuration, register Infrastructure's services
// (both the shared core and the worker-hosting half), wire NLog as the logging
// provider, and run the generic host. No business logic belongs here.

using AgentPlatform.Skeleton.Infrastructure.DependencyInjection;
using NLog.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);

// Logging convention: Console.WriteLine and the bare AddConsole() provider are
// forbidden solution-wide. Clear whatever default providers the host wired and
// replace them with NLog, configured via nlog.config with Console + rolling File targets.
builder.Logging.ClearProviders();
builder.Logging.AddNLog();

builder.Services.AddSkeletonInfrastructureCore(builder.Configuration);
builder.Services.AddSkeletonWorkerHost();

var host = builder.Build();
host.Run();
