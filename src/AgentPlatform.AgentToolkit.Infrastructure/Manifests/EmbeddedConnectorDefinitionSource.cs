// File: EmbeddedConnectorDefinitionSource.cs
// IConnectorDefinitionSource over the manifests embedded in this assembly (Manifests/*.connector.json). Adding a connector
// definition for an engine this deployment already has is adding one manifest file; nothing here changes. The definitions
// are parsed and validated once, on first use, and cached: they cannot change while the process runs.

using System.Reflection;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Entities;

namespace AgentPlatform.AgentToolkit.Infrastructure.Manifests;

/// <summary>Reads connector definitions from the embedded manifest resources.</summary>
public sealed class EmbeddedConnectorDefinitionSource : IConnectorDefinitionSource
{
    private const string ResourceSuffix = ".connector.json";
    private const string ResourceFolder = ".Manifests.";

    private readonly Assembly _assembly;
    private readonly Lazy<IReadOnlyList<ConnectorDefinition>> _definitions;

    /// <summary>Creates the source over this Infrastructure assembly's embedded manifests.</summary>
    public EmbeddedConnectorDefinitionSource() : this(typeof(EmbeddedConnectorDefinitionSource).Assembly)
    {
    }

    /// <summary>Creates the source over the manifests embedded in a given assembly (tests use this to prove the loader rejects bad input).</summary>
    /// <param name="assembly">The assembly holding the embedded manifests.</param>
    public EmbeddedConnectorDefinitionSource(Assembly assembly)
    {
        _assembly = assembly;
        _definitions = new Lazy<IReadOnlyList<ConnectorDefinition>>(Load, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <inheritdoc />
    public IReadOnlyList<ConnectorDefinition> GetDefinitions() => _definitions.Value;

    /// <summary>Reads, parses and validates every embedded manifest, in resource-name order.</summary>
    /// <returns>The validated definitions.</returns>
    /// <exception cref="InvalidOperationException">A manifest is invalid, or two manifests declare the same connector type.</exception>
    /// <remarks>
    /// Steps:
    /// 1. List the embedded resources under Manifests/ ending in .connector.json, sorted by name so the order is stable.
    /// 2. Read each as UTF-8 text and parse it with <see cref="ConnectorManifestParser"/> (which names the manifest in any error).
    /// 3. Refuse two manifests for the same connector type.
    /// </remarks>
    private IReadOnlyList<ConnectorDefinition> Load()
    {
        var names = _assembly.GetManifestResourceNames()
            .Where(n => n.Contains(ResourceFolder, StringComparison.Ordinal) && n.EndsWith(ResourceSuffix, StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();

        var definitions = new List<ConnectorDefinition>();
        foreach (var name in names)
        {
            using var stream = _assembly.GetManifestResourceStream(name)
                ?? throw new InvalidOperationException($"Embedded manifest '{name}' could not be opened.");
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            var definition = ConnectorManifestParser.Parse(reader.ReadToEnd(), name);
            if (definitions.Any(d => string.Equals(d.ConnectorType, definition.ConnectorType, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException($"Connector type '{definition.ConnectorType}' is declared by more than one manifest.");
            }

            definitions.Add(definition);
        }

        return definitions;
    }
}
