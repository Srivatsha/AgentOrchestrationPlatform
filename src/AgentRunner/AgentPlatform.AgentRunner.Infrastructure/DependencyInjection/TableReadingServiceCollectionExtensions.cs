// File: TableReadingServiceCollectionExtensions.cs
// Composition of the file.read_table node's supporting services (build-tabular-file-reading T2), kept in its own extension so the host composition file carries one line for it
// (plus the INodeExecutor line). It registers:
//   * the table reading options (configuration section "TabularFileReading"; every value can only LOWER a platform maximum);
//   * the pure reader behind ITabularFileReader (singleton TabularFileReader built with the configured output cap, lower-only; no I/O, no state);
//   * the process-wide concurrency gate (singleton TableReadGate);
//   * the shared artifact scoping rule (RunArtifactScope), built over the artifact reader, the run attribution reader and the optional intake grant policy;
//   * a fail-closed default for ITableReadAudit (UnavailableTableReadAudit, TryAdd): AddRunnerAuditing replaces it with the real writer in a host that composes the platform audit.

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.TabularFiles.Application;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;

/// <summary>Registers table reading in the Runner.</summary>
public static class TableReadingServiceCollectionExtensions
{
    /// <summary>Registers the options, the reader, the gate, the scoping helper and the fail-closed audit default.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The host configuration (section "TabularFileReading").</param>
    /// <returns>The same collection, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind TabularFileReadingOptions from the "TabularFileReading" section.
    /// 2. Register the reader and the gate as singletons.
    /// 3. Register RunArtifactScope over the artifact reader, the run attribution reader and the intake grant policy when one is composed.
    /// 4. TryAdd the fail-closed audit so a host without platform auditing never returns rows unaudited.
    /// </remarks>
    public static IServiceCollection AddTableReading(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<TabularFileReadingOptions>(configuration.GetSection(TabularFileReadingOptions.SectionName));
        services.TryAddSingleton<ITabularFileReader>(sp => new TabularFileReader(sp.GetRequiredService<IOptions<TabularFileReadingOptions>>().Value.EffectiveMaxOutputBytes()));
        services.TryAddSingleton<TableReadGate>();
        services.TryAddSingleton(sp => new RunArtifactScope(
            sp.GetRequiredService<IArtifactContentReader>(), sp.GetRequiredService<IRunAttributionReader>(), sp.GetService<IIntakeArtifactReadPolicy>()));
        services.TryAddSingleton<ITableReadAudit, UnavailableTableReadAudit>();
        return services;
    }
}
