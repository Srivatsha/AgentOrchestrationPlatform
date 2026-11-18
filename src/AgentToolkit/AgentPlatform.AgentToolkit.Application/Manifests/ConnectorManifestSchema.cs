// File: ConnectorManifestSchema.cs
// Gives access to the published manifest JSON Schema (docs/connectors/connector-manifest.schema.json), embedded in this assembly as the
// resource "connector-manifest.schema.json" so a host can serve or check against exactly the text that is committed. The schema documents
// the format; ConnectorManifestValidator enforces every rule in code (build-connector-framework, D3).

using System.Reflection;

namespace AgentPlatform.AgentToolkit.Application.Manifests;

/// <summary>The embedded connector manifest schema.</summary>
public static class ConnectorManifestSchema
{
    /// <summary>The logical name of the embedded resource.</summary>
    public const string ResourceName = "connector-manifest.schema.json";

    /// <summary>Reads the schema text.</summary>
    /// <returns>The JSON Schema document.</returns>
    /// <exception cref="InvalidOperationException">When the resource is missing from the assembly.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Open the embedded resource stream of this assembly.
    /// 2. Read it as UTF-8 text.
    /// </remarks>
    public static string Text()
    {
        using var stream = typeof(ConnectorManifestSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded resource '{ResourceName}' is missing.");
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
