// File: ToolkitActionNodeOptions.cs
// Strongly-typed view over a "toolkit.http" GraphNode's Properties bag (§7's ISP bullet: "node-
// type-specific configuration lives in the node's own strongly-typed options class, not bloating
// the shared INodeExecutor interface"). Every field is graph-authored, non-secret configuration -
// per this chunk's own Definition of Done, nothing here is ever a raw credential; ScopeName only
// NAMES which credential scope to check out via the Runtime/Broker at the moment of use.
namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>Parses a <c>"toolkit.http"</c> node's <c>Properties</c> into strongly-typed fields.</summary>
public sealed class ToolkitActionNodeOptions
{
    /// <summary>The HTTP method to invoke (e.g. "GET", "POST"). Default "GET".</summary>
    public string Method { get; init; } = "GET";

    /// <summary>The absolute target URL, validated against the outbound allowlist by the connector itself.</summary>
    public required string Url { get; init; }

    /// <summary>Optional request body content.</summary>
    public string? Body { get; init; }

    /// <summary>The Toolkit connector type to resolve via <c>IConnectorRegistry</c> - default "HttpApi", the one real connector this pass ships.</summary>
    public string ConnectorType { get; init; } = "HttpApi";

    /// <summary>The named credential scope to check out for this node's session (e.g. "invoke").</summary>
    public string ScopeName { get; init; } = "invoke";

    /// <summary>
    /// Parses a <c>toolkit.http</c> node's <c>Properties</c> bag into a validated options instance.
    /// </summary>
    /// <param name="properties">The node's raw configuration, as copied onto <see cref="Application.Models.NodeContext.Properties"/>.</param>
    /// <returns>The parsed options.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the required <c>Url</c> property is missing.</exception>
    public static ToolkitActionNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        if (!properties.TryGetValue("Url", out var url) || string.IsNullOrWhiteSpace(url))
        {
            throw new InvalidOperationException("A 'toolkit.http' node must configure a non-empty 'Url' property.");
        }

        return new ToolkitActionNodeOptions
        {
            Url = url,
            Method = properties.TryGetValue("Method", out var method) && !string.IsNullOrWhiteSpace(method) ? method : "GET",
            Body = properties.TryGetValue("Body", out var body) ? body : null,
            ConnectorType = properties.TryGetValue("ConnectorType", out var connectorType) && !string.IsNullOrWhiteSpace(connectorType) ? connectorType : "HttpApi",
            ScopeName = properties.TryGetValue("ScopeName", out var scopeName) && !string.IsNullOrWhiteSpace(scopeName) ? scopeName : "invoke"
        };
    }
}
