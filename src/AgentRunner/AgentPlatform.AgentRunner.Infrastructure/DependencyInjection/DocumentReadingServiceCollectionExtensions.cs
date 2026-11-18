// File: DocumentReadingServiceCollectionExtensions.cs
// Composition of the built-in "read document" operation (build-pdf-document-reading), kept in its own extension method so the host composition file
// carries a single line for it. It registers:
//   * the document-reading options (configuration section "DocumentReading"; every value can only LOWER a platform maximum);
//   * the OUT-OF-PROCESS PDF extractor behind the IPdfTextExtractor seam (the only place the adapter project is named; the PDF library itself is referenced
//     only by the adapter project and is loaded only by the separate worker executable, which ships beside the Runner host);
//   * ReadDocumentRuntime, which the tool binding and both node executors use;
//   * a decorator over the process's IConnectorRegistry that REPORTS the connector type "Documents" as registered. The startup catalog registration
//     (ConnectorCatalogRegistrationHostedService) writes the Documents catalog rows as Available only for a connector type this registry reports, so a
//     Runner that does not compose this extension never makes the catalog say Documents is Available. The decorator creates no connector for "Documents":
//     the operation runs inside the tool binding, not as an IToolConnector, so CreateConnector for it throws like any unregistered type.

using AgentPlatform.AgentRunner.Application.Documents;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Pdf.PdfPig;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AgentPlatform.AgentRunner.Infrastructure.DependencyInjection;

/// <summary>Registers document reading in the Runner.</summary>
public static class DocumentReadingServiceCollectionExtensions
{
    /// <summary>Registers the options, the PDF adapter, the runtime and the connector-registry decoration for Documents.</summary>
    /// <param name="services">The service collection; an IConnectorRegistry registration (AddAgentToolkit) must already exist.</param>
    /// <param name="configuration">The host configuration (section "DocumentReading").</param>
    /// <returns>The same collection, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Bind DocumentReadingOptions from the "DocumentReading" section.
    /// 2. Register the out-of-process extractor as a singleton, with its worker-slot bound and worker memory limit taken from the (clamped) options, and the runtime that uses it.
    /// 3. Replace the IConnectorRegistry registration with a decorator over the original that also reports "Documents".
    /// </remarks>
    public static IServiceCollection AddDocumentReading(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<DocumentReadingOptions>(configuration.GetSection(DocumentReadingOptions.SectionName));
        services.AddSingleton<IPdfTextExtractor>(sp =>
        {
            var configured = sp.GetRequiredService<IOptions<DocumentReadingOptions>>().Value;
            return new OutOfProcessPdfTextExtractor(
                new OutOfProcessPdfOptions { MaxConcurrent = configured.EffectiveConcurrency(), MemoryLimitBytes = configured.EffectiveWorkerMemoryBytes() },
                sp.GetRequiredService<ILogger<OutOfProcessPdfTextExtractor>>());
        });
        services.AddSingleton<ReadDocumentRuntime>();

        var original = services.LastOrDefault(d => d.ServiceType == typeof(IConnectorRegistry))
            ?? throw new InvalidOperationException("AddDocumentReading must be called after AddAgentToolkit (no IConnectorRegistry is registered).");
        if (original.ImplementationFactory is null)
        {
            throw new InvalidOperationException("The IConnectorRegistry registration must be a factory registration to be decorated.");
        }

        services.Remove(original);
        services.AddSingleton<IConnectorRegistry>(sp => new DocumentsAwareConnectorRegistry((IConnectorRegistry)original.ImplementationFactory(sp)));
        return services;
    }
}
