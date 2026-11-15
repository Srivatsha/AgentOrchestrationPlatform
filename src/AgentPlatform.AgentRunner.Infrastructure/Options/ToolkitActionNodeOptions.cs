// File: ToolkitActionNodeOptions.cs
// Strongly-typed view over a "toolkit.http" GraphNode's Properties bag (§7's ISP bullet: "node-
// type-specific configuration lives in the node's own strongly-typed options class, not bloating
// the shared INodeExecutor interface"). Every field is graph-authored, non-secret configuration -
// per this chunk's own Definition of Done, nothing here is ever a raw credential; ScopeName only
// NAMES which credential scope to check out via the Runtime/Broker at the moment of use.
namespace AgentPlatform.AgentRunner.Infrastructure.Options;

using AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>Parses a <c>"toolkit.http"</c> node's <c>Properties</c> into strongly-typed fields.</summary>
public sealed class ToolkitActionNodeOptions
{
    /// <summary>The HTTP method to invoke (e.g. "GET", "POST"). Default "GET".</summary>
    public string Method { get; init; } = "GET";

    /// <summary>
    /// The absolute target URL, validated against the outbound allowlist by the connector itself. Required (and enforced by
    /// <see cref="FromProperties"/>) only for the HttpApi <c>request</c> operation; empty for any other connector or operation,
    /// which the catalog availability check refuses before anything runs.
    /// </summary>
    public string Url { get; init; } = string.Empty;

    /// <summary>Optional request body content.</summary>
    public string? Body { get; init; }

    /// <summary>The Toolkit connector type to resolve via <c>IConnectorRegistry</c> - default "HttpApi", the one real connector this pass ships.</summary>
    public string ConnectorType { get; init; } = "HttpApi";

    /// <summary>The stored connector operation key, or null when the node names none (HttpApi then means <c>request</c>).</summary>
    public string? ConnectorOperationKey { get; init; }

    /// <summary>
    /// The operation this node effectively runs: the stored key, else the connector's default (HttpApi: request, from
    /// <see cref="ConnectorOperationRule"/>), else null (a non-HttpApi connector with no key has no default and is refused).
    /// </summary>
    public string? EffectiveOperationKey => ConnectorOperationRule.EffectiveOperationKey(ConnectorType, ConnectorOperationKey);

    /// <summary>The named credential scope to check out for this node's session (e.g. "invoke").</summary>
    public string ScopeName { get; init; } = "invoke";

    /// <summary>
    /// Parses a <c>toolkit.http</c> node's <c>Properties</c> bag into a validated options instance.
    /// </summary>
    /// <param name="properties">The node's raw configuration, as copied onto <see cref="Application.Models.NodeContext.Properties"/>.</param>
    /// <returns>The parsed options.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the HttpApi <c>request</c> operation has no non-empty <c>Url</c>.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Read ConnectorType (default HttpApi) and the optional ConnectorOperationKey.
    /// 2. Require Url only when the effective operation is HttpApi request; any other connector or operation parses without it, so the
    ///    catalog availability check (not a parse error) gives the clean refusal code.
    /// 3. Read Method, Body and ScopeName with their defaults.
    /// </remarks>
    public static ToolkitActionNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        var connectorType = properties.TryGetValue("ConnectorType", out var connectorTypeText) && !string.IsNullOrWhiteSpace(connectorTypeText) ? connectorTypeText : "HttpApi";
        var operationKey = properties.TryGetValue("ConnectorOperationKey", out var keyText) && !string.IsNullOrWhiteSpace(keyText) ? keyText.Trim() : null;
        properties.TryGetValue("Url", out var url);

        var effective = ConnectorOperationRule.EffectiveOperationKey(connectorType, operationKey);
        var isHttpApiRequest = string.Equals(connectorType, ConnectorOperationRule.HttpApiConnectorType, StringComparison.Ordinal)
            && string.Equals(effective, ConnectorOperationRule.HttpApiDefaultOperationKey, StringComparison.Ordinal);
        if (isHttpApiRequest && string.IsNullOrWhiteSpace(url))
        {
            throw new InvalidOperationException("A 'toolkit.http' node must configure a non-empty 'Url' property.");
        }

        return new ToolkitActionNodeOptions
        {
            Url = url ?? string.Empty,
            Method = properties.TryGetValue("Method", out var method) && !string.IsNullOrWhiteSpace(method) ? method : "GET",
            Body = properties.TryGetValue("Body", out var body) ? body : null,
            ConnectorType = connectorType,
            ConnectorOperationKey = operationKey,
            ScopeName = properties.TryGetValue("ScopeName", out var scopeName) && !string.IsNullOrWhiteSpace(scopeName) ? scopeName : "invoke"
        };
    }
}
