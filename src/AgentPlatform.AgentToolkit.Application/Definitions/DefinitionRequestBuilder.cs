// File: DefinitionRequestBuilder.cs
// Builds the HTTP request of a definition-backed tool call (build-connector-framework D6 steps 2 and 3; controls C30, C31). Pure code, no I/O,
// no clock: given the validated manifest operation, the connection revision's base URL and the model's arguments it either returns the one URL
// to call or a stable refusal code. It never uses new Uri(base, relative): the URL is assembled as text from the base URL (trailing slash
// trimmed) plus the expanded template, then PARSED and checked against the base URL's scheme, host, port and path prefix (the origin check),
// so a value that tries to change the host, escape the base path or smuggle a query, fragment or control character cannot survive.
//
// Parameters: only the operation's declared path and query parameters exist. An undeclared key, a missing required one, a wrong type, a value
// outside the enum, over maxLength (at most 1,024) or failing the NonBacktracking pattern is refused. Each path value is encoded with
// Uri.EscapeDataString as ONE segment and refused when empty, "." or ".." or holding a control character; query names and values are encoded
// too. There is no header or body parameter location, so nothing from model output reaches a header (C11).

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentPlatform.AgentToolkit.Application.Definitions;

/// <summary>The stable codes of the definition run path (the same text goes to the model and to logs; never a URL or a value).</summary>
public static class DefinitionRunCodes
{
    /// <summary>Arguments do not satisfy the operation's declared parameters.</summary>
    public const string InvalidArguments = "invalid_arguments";

    /// <summary>The assembled URL is not under the connection's base URL (C31).</summary>
    public const string InvalidRequestTarget = "INVALID_REQUEST_TARGET";

    /// <summary>The loaded manifest failed re-validation, its hash, or names an engine this Runner does not register (C32).</summary>
    public const string DefinitionInvalid = "DEFINITION_INVALID";

    /// <summary>The upstream answered with a redirect; redirects are never followed (C31).</summary>
    public const string RedirectNotFollowed = "REDIRECT_NOT_FOLLOWED";

    /// <summary>A paging link or cursor pointed at another origin or outside the base path (C33).</summary>
    public const string PagingOriginMismatch = "PAGING_ORIGIN_MISMATCH";

    /// <summary>The response body is over the byte cap (C33).</summary>
    public const string ResponseTooLarge = "RESPONSE_TOO_LARGE";

    /// <summary>The response is not JSON, is deeper than 64 levels, or has an unsupported content encoding.</summary>
    public const string ResponseNotJson = "RESPONSE_NOT_JSON";

    /// <summary>The call budget (manifest timeout, at most 30 s, across all pages) ran out.</summary>
    public const string Timeout = "TIMEOUT";

    /// <summary>The target host is not allowed by the egress policy.</summary>
    public const string HostNotAllowed = "HOST_NOT_ALLOWED";

    /// <summary>The upstream answered with an error status (the number is in the message, nothing else).</summary>
    public const string UpstreamError = "UPSTREAM_ERROR";

    /// <summary>The per-host rate limit or an open circuit refused the call before any socket.</summary>
    public const string RateLimited = "RATE_LIMITED";

    /// <summary>The upstream could not be reached.</summary>
    public const string ConnectFailed = "CONNECT_FAILED";
}

/// <summary>The outcome of building a request.</summary>
/// <param name="Url">The URL to call, or null on refusal.</param>
/// <param name="ErrorCode">The refusal code, or null.</param>
/// <param name="ErrorMessage">Fixed model-safe text, or null.</param>
public sealed record DefinitionRequestBuildResult(string? Url, string? ErrorCode, string? ErrorMessage)
{
    /// <summary>True when a URL was built.</summary>
    public bool IsOk => Url is not null;
}

/// <summary>Builds and checks the URL of one definition operation call.</summary>
public static class DefinitionRequestBuilder
{
    private static readonly TimeSpan PatternTimeout = TimeSpan.FromMilliseconds(250);

    /// <summary>Builds the first-page URL.</summary>
    /// <param name="baseUrl">The connection revision's base URL.</param>
    /// <param name="operation">The operation of the re-validated manifest.</param>
    /// <param name="arguments">The model's arguments (a JSON object; the schema validator has run).</param>
    /// <returns>The URL, or a refusal.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Check the arguments against the declared parameters (C30): no undeclared key, required present, type, enum, maxLength, pattern.
    /// 2. Expand the path template: each placeholder is a whole segment; its value is refused when empty, ".", ".." or holding a control character,
    ///    then encoded as one segment.
    /// 3. Append the declared query parameters that were supplied, names and values encoded, in declared order.
    /// 4. Assemble base (trailing slash trimmed) + path + query as text and run the origin check (C31).
    /// </remarks>
    public static DefinitionRequestBuildResult Build(string baseUrl, Manifests.ManifestOperation operation, JsonElement arguments)
    {
        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return Refuse(DefinitionRunCodes.InvalidArguments, "The arguments must be a JSON object.");
        }

        var declared = operation.Parameters.ToDictionary(p => p.Name, StringComparer.Ordinal);
        foreach (var property in arguments.EnumerateObject())
        {
            if (!declared.ContainsKey(property.Name))
            {
                return Refuse(DefinitionRunCodes.InvalidArguments, "An argument is not declared by this tool.");
            }
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var parameter in operation.Parameters)
        {
            if (!arguments.TryGetProperty(parameter.Name, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                if (parameter.Required)
                {
                    return Refuse(DefinitionRunCodes.InvalidArguments, "A required argument is missing.");
                }

                continue;
            }

            var text = ToText(parameter, value);
            if (text is null)
            {
                return Refuse(DefinitionRunCodes.InvalidArguments, "An argument has the wrong type or an unsupported value.");
            }

            var problem = CheckValue(parameter, text);
            if (problem is not null)
            {
                return Refuse(DefinitionRunCodes.InvalidArguments, problem);
            }

            values[parameter.Name] = text;
        }

        var path = new StringBuilder();
        foreach (var segment in operation.Path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            path.Append('/');
            if (segment.Length > 2 && segment[0] == '{' && segment[^1] == '}')
            {
                var name = segment[1..^1];
                if (!values.TryGetValue(name, out var raw) || raw.Length == 0 || raw == "." || raw == ".." || raw.Any(char.IsControl))
                {
                    return Refuse(DefinitionRunCodes.InvalidRequestTarget, "A path argument is empty or not a safe path segment.");
                }

                path.Append(Uri.EscapeDataString(raw));
            }
            else
            {
                path.Append(segment);
            }
        }

        var query = new StringBuilder();
        foreach (var parameter in operation.Parameters.Where(p => p.In == "query" && values.ContainsKey(p.Name)))
        {
            query.Append(query.Length == 0 ? '?' : '&').Append(Uri.EscapeDataString(parameter.Name)).Append('=').Append(Uri.EscapeDataString(values[parameter.Name]));
        }

        var assembled = baseUrl.TrimEnd('/') + path + query;
        return OriginCheck(baseUrl, assembled) is { } error ? Refuse(DefinitionRunCodes.InvalidRequestTarget, error) : new DefinitionRequestBuildResult(assembled, null, null);
    }

    /// <summary>Adds or replaces one query parameter on an already checked URL (paging), then re-runs the origin check.</summary>
    /// <param name="baseUrl">The connection revision's base URL.</param>
    /// <param name="url">A URL produced by <see cref="Build"/> or by a previous call.</param>
    /// <param name="name">The query parameter name (declared by the manifest's paging block).</param>
    /// <param name="value">The value (encoded here).</param>
    /// <returns>The new URL, or a refusal.</returns>
    public static DefinitionRequestBuildResult WithQuery(string baseUrl, string url, string name, string value)
    {
        var hash = url.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            return Refuse(DefinitionRunCodes.InvalidRequestTarget, "The request target is not valid.");
        }

        var questionMark = url.IndexOf('?', StringComparison.Ordinal);
        var path = questionMark < 0 ? url : url[..questionMark];
        var kept = questionMark < 0
            ? Array.Empty<string>()
            : url[(questionMark + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.StartsWith(Uri.EscapeDataString(name) + "=", StringComparison.Ordinal)).ToArray();
        var rebuilt = path + "?" + string.Join('&', kept.Append(Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(value)));
        return OriginCheck(baseUrl, rebuilt) is { } error ? Refuse(DefinitionRunCodes.InvalidRequestTarget, error) : new DefinitionRequestBuildResult(rebuilt, null, null);
    }

    /// <summary>The origin check (C31): the URL must parse and keep the base URL's scheme, host, port and path prefix, with no userinfo or fragment.</summary>
    /// <param name="baseUrl">The connection revision's base URL.</param>
    /// <param name="candidate">The URL text to check (assembled here, or a paging link from the upstream).</param>
    /// <returns>Null when the URL is under the base URL; otherwise fixed text saying it is not.</returns>
    public static string? OriginCheck(string baseUrl, string candidate)
    {
        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri) || !Uri.TryCreate(candidate, UriKind.Absolute, out var target))
        {
            return "The request target is not a valid absolute URL.";
        }

        if (candidate.Any(c => char.IsControl(c) || c is '\\' or ' ') || !string.IsNullOrEmpty(target.UserInfo) || !string.IsNullOrEmpty(target.Fragment))
        {
            return "The request target holds characters that are not allowed.";
        }

        if (!string.Equals(target.Scheme, baseUri.Scheme, StringComparison.Ordinal)
            || !string.Equals(target.IdnHost, baseUri.IdnHost, StringComparison.OrdinalIgnoreCase)
            || target.Port != baseUri.Port)
        {
            return "The request target is not on the connection's origin.";
        }

        var basePath = baseUri.AbsolutePath.TrimEnd('/');
        var targetPath = target.AbsolutePath;
        if (!(targetPath.Equals(basePath, StringComparison.Ordinal) || targetPath.StartsWith(basePath + "/", StringComparison.Ordinal)))
        {
            return "The request target is outside the connection's base path.";
        }

        return null;
    }

    private static DefinitionRequestBuildResult Refuse(string code, string message) => new(null, code, message);

    /// <summary>Renders one argument as text for its declared type, or returns null when the JSON value does not match the type.</summary>
    private static string? ToText(Manifests.ManifestParameter parameter, JsonElement value) => parameter.Type switch
    {
        "string" => value.ValueKind == JsonValueKind.String ? value.GetString() : null,
        "integer" => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var i) ? i.ToString(CultureInfo.InvariantCulture) : null,
        "number" => value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d) ? d.ToString("R", CultureInfo.InvariantCulture) : null,
        "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False ? (value.GetBoolean() ? "true" : "false") : null,
        _ => null,
    };

    /// <summary>Checks one rendered value against the parameter's enum, length and pattern.</summary>
    private static string? CheckValue(Manifests.ManifestParameter parameter, string text)
    {
        if (parameter.Enum is { Count: > 0 } allowed
            && !allowed.Any(raw => string.Equals(JsonSerializer.Deserialize<JsonElement>(raw).ToString(), text, StringComparison.Ordinal)))
        {
            return "An argument is not one of the allowed values.";
        }

        if (parameter.Type == "string")
        {
            var maxLength = Math.Min(parameter.MaxLength ?? Manifests.ConnectorLimits.MaxParameterLength, Manifests.ConnectorLimits.MaxParameterLength);
            if (text.Length > maxLength)
            {
                return "An argument is longer than allowed.";
            }

            if (parameter.Pattern is not null)
            {
                try
                {
                    if (!new Regex(parameter.Pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, PatternTimeout).IsMatch(text))
                    {
                        return "An argument does not match the required pattern.";
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    return "An argument does not match the required pattern.";
                }
            }
        }

        return null;
    }
}
