// File: ObservabilityServiceCollectionExtensions.cs
// This library's composition-root equivalent. Per the Project structure convention,
// a Program.cs is "the only file ... allowed to reference Application and
// Infrastructure together, wiring concrete Infrastructure types against Application
// interfaces in DI" - but this chunk is explicitly a library, not a service with its
// own host (see build-observability-library's SKILL.md), so it has no Program.cs of
// its own. AddObservability is that same wiring responsibility, expressed as the one
// public entry point a consuming service's own Program.cs calls instead.

using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.Observability.Application.Services;
using AgentPlatform.Observability.Infrastructure.ExternalServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace AgentPlatform.Observability.Infrastructure.DependencyInjection;

/// <summary>
/// Wires this library's <see cref="ITraceEnricher"/>/<see cref="ILlmSpanEmitter"/>
/// implementations, their exporters, and supporting services into a consuming host's
/// dependency injection container.
/// </summary>
public static class ObservabilityServiceCollectionExtensions
{
    /// <summary>
    /// Registers everything this library exposes.
    /// </summary>
    /// <param name="services">The consuming host's service collection.</param>
    /// <param name="configuration">
    /// The consuming host's configuration root; this method reads the "Observability"
    /// section from it (see <see cref="ObservabilityOptions"/>).
    /// </param>
    /// <returns><paramref name="services"/>, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind ObservabilityOptions from configuration (also registered as
    ///    IOptions&lt;ObservabilityOptions&gt; for anything that wants live-bound access).
    /// 2. Ensure this library's ActivityListener is registered exactly once per
    ///    process - see ObservabilityActivitySource for why this matters.
    /// 3. Register the shared, stateless services: IRedactionFilter and ISamplingPolicy.
    /// 4. Register two independently-configurable groups of ITelemetryExporter under
    ///    .NET 8 keyed services ("general" for non-LLM trace spans, "llm" for LLM
    ///    spans) - each wrapped in a SamplingTelemetryExporter decorator. Which
    ///    concrete exporter backs each group is chosen from ObservabilityOptions, so
    ///    swapping destinations (including routing a specific tenant elsewhere) is a
    ///    config/registration change, never a change to ITraceEnricher/ILlmSpanEmitter
    ///    call sites - the OCP guarantee this component's spec calls for.
    /// 5. Register ITraceEnricher and ILlmSpanEmitter themselves.
    /// </remarks>
    public static IServiceCollection AddObservability(this IServiceCollection services, IConfiguration configuration)
    {
        var optionsSection = configuration.GetSection(ObservabilityOptions.SectionName);
        services.Configure<ObservabilityOptions>(optionsSection);
        var options = optionsSection.Get<ObservabilityOptions>() ?? new ObservabilityOptions();

        ObservabilityActivitySource.EnsureListenerRegistered();

        services.TryAddSingleton<IRedactionFilter, DefaultRedactionFilter>();
        services.TryAddSingleton<ISecretsOnlyRedactionFilter, SecretsOnlyRedactionFilter>(); // queue item data only (emails kept)
        services.TryAddSingleton<ISamplingPolicy, AlwaysKeepErrorsSamplingPolicy>();

        services.AddKeyedSingleton<ITelemetryExporter>("general", (sp, _) =>
        {
            var inner = CreateExporter(EffectiveKind(options, options.GeneralTraceExporter), options.GeneralTraceFilePath);
            return new SamplingTelemetryExporter(inner, sp.GetRequiredService<ISamplingPolicy>(), options.SampleRate);
        });

        services.AddKeyedSingleton<ITelemetryExporter>("llm", (sp, _) =>
        {
            var inner = CreateExporter(EffectiveKind(options, options.LlmSpanExporter), options.LlmSpanFilePath);
            return new SamplingTelemetryExporter(inner, sp.GetRequiredService<ISamplingPolicy>(), options.SampleRate);
        });

        services.TryAddSingleton<ITraceEnricher, ActivityTraceEnricher>();
        services.TryAddSingleton<ILlmSpanEmitter, OpenInferenceLlmSpanEmitter>();

        return services;
    }

    /// <summary>
    /// Works out which record exporter kind a group uses once the overall <c>Observability:Exporter</c> choice is considered.
    /// </summary>
    /// <param name="options">The bound options.</param>
    /// <param name="groupKind">The group's own legacy kind ("File" or "Null").</param>
    /// <returns>"File" or "Null".</returns>
    /// <remarks>
    /// Steps:
    /// 1. With no overall Exporter set, the group's own key decides (unchanged behaviour).
    /// 2. "File" selects File and "Null" selects Null for both groups.
    /// 3. "Otlp" selects Null for the record groups: the same spans leave through the activity pipeline
    ///    (the adapter), so exporting them here as well would duplicate them.
    /// </remarks>
    public static string EffectiveKind(ObservabilityOptions options, string groupKind) => options.Exporter?.Trim().ToLowerInvariant() switch
    {
        null or "" => groupKind,
        "file" => "File",
        "null" or "otlp" => "Null",
        _ => throw new NotSupportedException($"Unknown Observability:Exporter '{options.Exporter}'. Supported: Otlp, File, Null."),
    };

    /// <summary>
    /// One sentence: resolves the concrete exporter implementation named by <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">"File" or "Null" - see ObservabilityOptions.</param>
    /// <param name="filePath">The destination path, used only when <paramref name="kind"/> is "File".</param>
    /// <returns>The concrete <see cref="ITelemetryExporter"/> instance.</returns>
    /// <exception cref="NotSupportedException">When <paramref name="kind"/> names an exporter this library doesn't (yet) implement.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Match <paramref name="kind"/> against the exporter kinds this library ships.
    /// 2. This switch is the one place a new destination (an OTLP exporter, a real
    ///    Arize/Phoenix client, an App Insights exporter) gets added later - adding a
    ///    case here never requires touching ActivityTraceEnricher, OpenInferenceLlmSpanEmitter,
    ///    or their interfaces, which is the OCP point this component's spec makes explicit.
    /// </remarks>
    private static ITelemetryExporter CreateExporter(string kind, string filePath) => kind switch
    {
        "File" => new FileTelemetrySpanExporter(filePath),
        "Null" => new NullTelemetryExporter(),
        _ => throw new NotSupportedException($"Unknown Observability exporter kind '{kind}'. Supported kinds: File, Null."),
    };
}
