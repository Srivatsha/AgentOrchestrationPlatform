// File: Program.cs
// The Worker's composition root - the second (and only other) file in the whole solution allowed
// to reference Infrastructure's namespace directly, per the Project structure convention. Wires
// NLog, the real Multi-Tenancy library (needed transitively by AddWorkflowRegistry's DbContext
// registration, even though the scheduler itself runs with no ambient tenant - see
// EfTriggerDefinitionRepository.cs's header), this component's own services, and the scheduler's
// hosted service. No business logic belongs here.

using AgentPlatform.MultiTenancy.Infrastructure.DependencyInjection;
using AgentPlatform.WorkflowRegistry.Infrastructure.DependencyInjection;
using AgentPlatform.WorkflowRegistry.Worker;
using NLog.Extensions.Logging;

var builder = Host.CreateApplicationBuilder(args);

// Logging convention: Console.WriteLine and the bare AddConsole() provider are forbidden
// solution-wide. NLog replaces the default provider entirely.
builder.Logging.ClearProviders();
builder.Logging.AddNLog();

var tenancyConnectionString = builder.Configuration.GetConnectionString("Tenancy")
    ?? @"Server=.\SRI;Database=AgentPlatformDev;Trusted_Connection=True;TrustServerCertificate=True;";

builder.Services.AddMultiTenancy(tenancyConnectionString);
builder.Services.AddWorkflowRegistry(builder.Configuration);
builder.Services.AddHostedService<TriggerSchedulerHostedService>();

var host = builder.Build();
host.Run();
