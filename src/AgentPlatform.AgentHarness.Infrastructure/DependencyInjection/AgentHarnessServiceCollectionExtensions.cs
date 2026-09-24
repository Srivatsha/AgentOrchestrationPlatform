// File: the composition-root equivalent for a component with no Api/Worker project of its own -
// this chunk is a library hosted in-process by whichever component calls IAgentHarness (today,
// tests; eventually build-agent-runner-executor), the same documented deviation already approved
// for build-multitenancy-library and build-observability-library. A consuming host's own
// Program.cs calls AddAgentHarness(...) alongside wiring the real ILlmClient/IToolInvoker
// adapters onto whatever the LLM Gateway/Agent Toolkit chunks actually ship.

using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Options;
using AgentPlatform.AgentHarness.Application.Services;
using AgentPlatform.AgentHarness.Infrastructure.Compaction;
using AgentPlatform.AgentHarness.Infrastructure.ContextManagement;
using AgentPlatform.AgentHarness.Infrastructure.PromptAssembly;
using AgentPlatform.AgentHarness.Infrastructure.ToolCallParsing;
using Microsoft.Extensions.DependencyInjection;

namespace AgentPlatform.AgentHarness.Infrastructure.DependencyInjection;

/// <summary>Registers the Agent Harness's own collaborators against a host's <see cref="IServiceCollection"/>.</summary>
public static class AgentHarnessServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IAgentHarness"/> and every collaborator this chunk ships an
    /// implementation for. Does NOT register <see cref="ILlmClient"/> or <see cref="IToolInvoker"/> —
    /// those two ports are adapted onto the real LLM Gateway and Agent Toolkit by whichever host
    /// composes this component, per this chunk's own Do-not list (never a direct provider SDK or
    /// connector reference from here).
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    /// <param name="configureOptions">Optional callback to override <see cref="AgentHarnessOptions"/> defaults.</param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind AgentHarnessOptions, applying the caller's overrides (if any) on top of defaults.
    /// 2. Register the context store, compactor, prompt assembler, and tool-call parser this
    ///    chunk ships concrete implementations for.
    /// 3. Register AgentHarnessService as the IAgentHarness implementation.
    /// </remarks>
    public static IServiceCollection AddAgentHarness(this IServiceCollection services, Action<AgentHarnessOptions>? configureOptions = null)
    {
        var optionsBuilder = services.AddOptions<AgentHarnessOptions>();
        if (configureOptions is not null)
        {
            optionsBuilder.Configure(configureOptions);
        }

        services.AddSingleton<IContextStore, InMemoryContextStore>();
        services.AddSingleton<IContextCompactor, SlidingWindowContextCompactor>();
        services.AddSingleton<IPromptAssembler, CacheFriendlyPromptAssembler>();
        services.AddSingleton<IToolCallParser, NormalizedJsonToolCallParser>();
        services.AddSingleton<IAgentHarness, AgentHarnessService>();

        return services;
    }
}
