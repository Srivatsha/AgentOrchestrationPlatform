// File: DurableTaskOptions.cs
// Strongly-typed configuration for the Durable Task Framework SQL Server provider,
// bound from each host's appsettings.json/appsettings.Development.json. Its own
// file/type (rather than reading IConfiguration ad hoc at each call site) so the
// three settings SqlOrchestrationServiceSettings needs have one documented home.

namespace AgentPlatform.Skeleton.Infrastructure.DependencyInjection;

/// <summary>Configuration for connecting to the Durable Task Framework's SQL Server-backed orchestration service.</summary>
public sealed class DurableTaskOptions
{
    /// <summary>The configuration section this options type binds from.</summary>
    public const string SectionName = "DurableTask";

    /// <summary>
    /// The SQL Server connection string. Read from configuration under
    /// <c>ConnectionStrings:DurableTaskSqlServer</c> at registration time rather
    /// than duplicated under this section, so there is exactly one place the
    /// connection string is configured per host.
    /// </summary>
    public string ConnectionString { get; set; } = string.Empty;

    /// <summary>The task hub name - a logical namespace within the shared database; defaults to a name specific to this skeleton.</summary>
    public string TaskHubName { get; set; } = "AgentPlatformSkeleton";

    /// <summary>The SQL schema name the DTF SQL provider creates and uses.</summary>
    public string SchemaName { get; set; } = "dt";
}
