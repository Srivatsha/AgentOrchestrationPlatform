// File: Program.cs
// The WebApi's composition root - the ONLY file in this project, and one of only
// two files in the whole solution (alongside the Runner's Program.cs), allowed to
// reference Infrastructure's namespace directly. Wires Infrastructure's shared
// core (NOT the worker host half - this process never runs the DTF dequeue loop,
// only the client side) into DI, wires NLog as the logging provider, and maps the
// two run endpoints. No business logic belongs here.

using AgentPlatform.Skeleton.Infrastructure.DependencyInjection;
using AgentPlatform.Skeleton.WebApi.Endpoints;
using NLog.Web;

var builder = WebApplication.CreateBuilder(args);

// Logging convention: Console.WriteLine and the bare AddConsole() provider are
// forbidden solution-wide. Clear whatever default providers the host wired and
// replace them with NLog, configured via nlog.config with Console + rolling File targets.
builder.Logging.ClearProviders();
builder.Host.UseNLog();

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSkeletonInfrastructureCore(builder.Configuration);

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapRunEndpoints();

app.Run();
