// File: HttpApiToolMapper.cs
// Defines how a pinned tool version of connector type "HttpApi" turns into a connector call, and what
// the model is and is not allowed to influence.
//
// FIXED by the pinned tool version's OperationConfigJson (never by the model):
//   { "method": "POST", "url": "https://api.example.com/v1/items", "argumentMapping": "body" | "query" }
//   * method and url (so host, scheme, port and path) are exactly as configured.
//   * No headers are ever sent from model output. (Authorization is applied by the session, not here.)
// FILLED by the model, within the input schema only:
//   * argumentMapping "body"  : the validated argument object becomes the request body (JSON text).
//   * argumentMapping "query" : each argument becomes a URL-encoded key=value query pair appended to the
//     fixed URL; values must be scalars (string, number, boolean). The default is "query" for GET, HEAD and
//     DELETE and "body" for every other method.
// The connector's own outbound allow-list (SSRF policy) still applies to the final URL.

using System.Text.Json;

namespace AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;

/// <summary>Maps validated model arguments onto an HttpApi connector call using only pinned configuration.</summary>
public static class HttpApiToolMapper
{
    private static readonly HashSet<string> AllowedMethods = new(StringComparer.Ordinal) { "GET", "HEAD", "DELETE", "POST", "PUT", "PATCH" };

    /// <summary>The result of mapping: the connector's argument JSON, or why it cannot be built.</summary>
    /// <param name="ConnectorArgumentsJson">The <c>HttpApiInvocationArguments</c> JSON, or null on failure.</param>
    /// <param name="Error">Why mapping failed, safe to feed back to the model; null on success.</param>
    /// <param name="Host">The target host (host only, for logging); null when unknown.</param>
    public sealed record MapResult(string? ConnectorArgumentsJson, string? Error, string? Host);

    /// <summary>
    /// Builds the connector arguments for one call.
    /// </summary>
    /// <param name="operationConfigJson">The pinned tool version's operation config.</param>
    /// <param name="arguments">The validated argument object.</param>
    /// <returns>The mapped call, or a failure.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read method, url and mapping from the pinned config only; refuse an unknown method, a non-absolute http(s) url, or an unknown mapping.
    /// 2. For "query", append each scalar argument as an encoded pair (refuse non-scalar values); for "body", serialize the object as the body.
    /// 3. Emit connector arguments with no headers.
    /// </remarks>
    public static MapResult Map(string operationConfigJson, JsonElement arguments)
    {
        string method;
        string url;
        string mapping;
        try
        {
            using var config = JsonDocument.Parse(operationConfigJson);
            var root = config.RootElement;
            method = (root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null)?.ToUpperInvariant() ?? string.Empty;
            url = root.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() ?? string.Empty : string.Empty;
            mapping = root.TryGetProperty("argumentMapping", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() ?? string.Empty : string.Empty;
        }
        catch (JsonException)
        {
            return new MapResult(null, "The tool's operation configuration is not valid.", null);
        }

        if (!AllowedMethods.Contains(method))
        {
            return new MapResult(null, "The tool's operation configuration has no valid HTTP method.", null);
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var baseUri) || (baseUri.Scheme != Uri.UriSchemeHttp && baseUri.Scheme != Uri.UriSchemeHttps))
        {
            return new MapResult(null, "The tool's operation configuration has no valid absolute http(s) URL.", null);
        }

        if (mapping.Length == 0)
        {
            mapping = method is "GET" or "HEAD" or "DELETE" ? "query" : "body";
        }

        if (mapping is not ("query" or "body"))
        {
            return new MapResult(null, "The tool's operation configuration has an unknown argument mapping.", baseUri.Host);
        }

        var finalUrl = url;
        string? body = null;
        if (mapping == "query")
        {
            var pairs = new List<string>();
            foreach (var argument in arguments.EnumerateObject())
            {
                string? text = argument.Value.ValueKind switch
                {
                    JsonValueKind.String => argument.Value.GetString(),
                    JsonValueKind.Number => argument.Value.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => null
                };
                if (text is null)
                {
                    return new MapResult(null, "A query argument must be a string, number or boolean.", baseUri.Host);
                }

                pairs.Add(Uri.EscapeDataString(argument.Name) + "=" + Uri.EscapeDataString(text));
            }

            if (pairs.Count > 0)
            {
                finalUrl += (url.Contains('?') ? "&" : "?") + string.Join("&", pairs);
            }
        }
        else
        {
            body = arguments.GetRawText();
        }

        var connectorArguments = JsonSerializer.Serialize(new { method, url = finalUrl, headers = (object?)null, body });
        return new MapResult(connectorArguments, null, baseUri.Host);
    }
}
