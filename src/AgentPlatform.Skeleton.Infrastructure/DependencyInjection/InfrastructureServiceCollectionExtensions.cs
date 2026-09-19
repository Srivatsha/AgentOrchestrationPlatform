// File: InfrastructureServiceCollectionExtensions.cs
// The single place concrete Infrastructure types are wired against Application's
// interfaces in DI - everything a composition root (Runner's or WebApi's
// Program.cs) needs is exposed here as two extension methods, so Program.cs itself
// stays a thin sequence of method calls rather than a pile of registrations. Split
// into a "core" (both hosts need it: repository, executors, graph walker, the DTF
// client side) and a "worker host" half (only the Runner needs it: the TaskHubWorker
// dequeue loop itself) - the WebApi never runs the worker loop, so it never pulls
// in AddSkeletonWorkerHost.

using System;
using AgentPlatform.Skeleton.Application.Interfaces;
using AgentPlatform.Skeleton.Application.Services;
using AgentPlatform.Skeleton.Infrastructure.ExternalServices;
using AgentPlatform.Skeleton.Infrastructure.Orchestration;
using DurableTask.Core;
using DurableTask.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace AgentPlatform.Skeleton.Infrastructure.DependencyInjection;

/// <summary>Extension methods that register this skeleton's Infrastructure services into an <see cref="IServiceCollection"/>.</summary>
public static class InfrastructureServiceCollectionExtensions
{
    /// <summary>
    /// Registers everything both the Runner and the WebApi composition roots
    /// need: the graph-walking service, the stub registry, the node executors and
    /// their registry, the DTF SQL orchestration service (used both as
    /// <see cref="IOrchestrationService"/> and <see cref="IOrchestrationServiceClient"/>),
    /// a <see cref="TaskHubClient"/>, and the concrete run-starter/status-reader.
    /// </summary>
    /// <param name="services">The service collection to register into.</param>
    /// <param name="configuration">
    /// The host's configuration; <c>ConnectionStrings:DurableTaskSqlServer</c> supplies
    /// the SQL Server connection string this method binds into <see cref="DurableTaskOptions"/>.
    /// </param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind DurableTaskOptions from the "DurableTask" configuration section,
    ///    then overlay the connection string from the standard ConnectionStrings
    ///    section - this keeps the connection string in the one conventional
    ///    place ASP.NET Core / generic host apps already expect it.
    /// 2. Register a named HttpClient for HttpActionNodeExecutor via
    ///    IHttpClientFactory, rather than a manually managed HttpClient field.
    /// 3. Register a single SqlOrchestrationService instance, exposed under both
    ///    of the DTF interfaces it implements - this is the one object that talks
    ///    to SQL Server, shared by both the worker-side and client-side registrations.
    /// 4. Register a TaskHubClient wrapping that same IOrchestrationServiceClient,
    ///    used by DurableTaskRunService to create and query orchestration instances.
    /// 5. Register the Application-facing services: IWorkflowGraphRepository (the
    ///    registry stub), both INodeExecutor implementations plus their registry,
    ///    IGraphWalker (Application's own pure logic, registered here because
    ///    Infrastructure is the composition point), and DurableTaskRunService
    ///    under both of the ports it implements.
    /// </remarks>
    public static IServiceCollection AddSkeletonInfrastructureCore(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DurableTaskOptions>(options =>
        {
            configuration.GetSection(DurableTaskOptions.SectionName).Bind(options);
            var connectionString = configuration.GetConnectionString("DurableTaskSqlServer");
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                options.ConnectionString = connectionString;
            }
        });

        // GitHub's REST API (the demo graph's two http.action targets) returns 403
        // Forbidden for any request with no User-Agent header - this was discovered
        // by actually running the demo end to end (a genuine "the spec/assumption
        // was wrong" surprise, not a guess), so the named client sets one by default.
        services.AddHttpClient(nameof(HttpActionNodeExecutor), client =>
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("AgentPlatform.Skeleton/1.0 (+walking-skeleton-chunk)");
        });

        services.AddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<DurableTaskOptions>>().Value;
            if (string.IsNullOrWhiteSpace(options.ConnectionString))
            {
                throw new InvalidOperationException(
                    "No Durable Task SQL Server connection string configured. Set ConnectionStrings:DurableTaskSqlServer.");
            }

            var settings = new SqlOrchestrationServiceSettings(options.ConnectionString, options.TaskHubName, options.SchemaName);
            return new SqlOrchestrationService(settings);
        });
        services.AddSingleton<IOrchestrationService>(sp => sp.GetRequiredService<SqlOrchestrationService>());
        services.AddSingleton<IOrchestrationServiceClient>(sp => sp.GetRequiredService<SqlOrchestrationService>());

        services.AddSingleton(sp => new TaskHubClient(sp.GetRequiredService<IOrchestrationServiceClient>()));

        services.AddSingleton<IWorkflowGraphRepository, InMemoryWorkflowGraphRepository>();
        services.AddSingleton<INodeExecutor, HttpActionNodeExecutor>();
        services.AddSingleton<INodeExecutor, TerminalNodeExecutor>();
        services.AddSingleton<INodeExecutorRegistry, NodeExecutorRegistry>();
        services.AddSingleton<IGraphWalker, GraphWalkerService>();

        services.AddSingleton<DurableTaskRunService>();
        services.AddSingleton<IRunStarter>(sp => sp.GetRequiredService<DurableTaskRunService>());
        services.AddSingleton<IRunStatusReader>(sp => sp.GetRequiredService<DurableTaskRunService>());

        return services;
    }

    /// <summary>
    /// Registers the DTF <see cref="TaskHubWorker"/> itself - the orchestration and
    /// activity dequeue loop - and the hosted service that starts/stops it. Only
    /// the Runner's composition root calls this; the WebApi never runs a worker loop.
    /// </summary>
    /// <param name="services">The service collection to register into; must already have <see cref="AddSkeletonInfrastructureCore"/> applied.</param>
    /// <returns>The same <paramref name="services"/> instance, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Register the orchestration and activity classes themselves as
    ///    singletons, so their constructor-injected dependencies (IGraphWalker,
    ///    IWorkflowGraphRepository, INodeExecutorRegistry) are resolved once by DI.
    /// 2. Build a single TaskHubWorker over the shared IOrchestrationService,
    ///    registering WorkflowOrchestration via a DefaultObjectCreator (so DTF
    ///    uses the DI-constructed instance rather than trying to
    ///    Activator.CreateInstance one itself) and both activities directly by
    ///    instance - this is what "generic interpreter, no orchestrator-loop
    ///    change per node type" ultimately runs on top of.
    /// 3. Register DurableTaskWorkerHostedService, which starts/stops that worker
    ///    alongside the host's own lifecycle.
    /// </remarks>
    public static IServiceCollection AddSkeletonWorkerHost(this IServiceCollection services)
    {
        services.AddSingleton<LoadGraphActivity>();
        services.AddSingleton<NodeExecutionActivity>();
        services.AddSingleton<WorkflowOrchestration>();

        services.AddSingleton(sp =>
        {
            var orchestrationService = sp.GetRequiredService<IOrchestrationService>();
            var worker = new TaskHubWorker(orchestrationService);

            var workflowOrchestrationInstance = sp.GetRequiredService<WorkflowOrchestration>();
            worker.AddTaskOrchestrations(new ObjectCreator<TaskOrchestration>[]
            {
                new DefaultObjectCreator<TaskOrchestration>(workflowOrchestrationInstance)
            });

            worker.AddTaskActivities(new TaskActivity[]
            {
                sp.GetRequiredService<LoadGraphActivity>(),
                sp.GetRequiredService<NodeExecutionActivity>()
            });

            return worker;
        });

        services.AddHostedService<DurableTaskWorkerHostedService>();

        return services;
    }
}
