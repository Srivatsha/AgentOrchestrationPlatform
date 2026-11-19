// File: TestRequestPathRule.cs
// The ONE rule for the path of a credentialed "test request" (and, in part A2, the wizard's sample request): connection-wizard.md section 5.3 step 3, control W11.
// A test sends ONE read-only request (GET or HEAD) to base URL + this path with the connection's real credential, so the path is validated as hard as a request target:
//   * starts with exactly one "/" (never "//"), at most 1,024 characters;
//   * the C10 rules on the path part: no backslash, "@", "#", whitespace or control characters; no empty, "." or ".." segment (an empty LAST segment, a trailing slash, is fine);
//     "%" only as a valid %XX, and a percent-decoded segment (decoded twice) may not turn into "." or ".." or hide a "/" or "\";
//   * an optional query of at most 20 pairs; names match ^[A-Za-z0-9._~-]{1,64}$, values are at most 256 characters, and no value holds control characters;
//   * REFUSED when any query name is secret-like (the platform's SecretLikeContent key rules), equals the manifest's credential parameter name (the credential occupies that
//     parameter: a typed value there is the N1 confusion), or when SecretLikeContent finds a secret-shaped value in the path or in any query value.
// The refusal is the stable code TEST_PATH_INVALID; the text never echoes the submitted path, a name or a value.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentToolkit.Application.Definitions;

/// <summary>Validates the path (and optional query) of a credentialed test request.</summary>
public static class TestRequestPathRule
{
    /// <summary>The stable code of every refusal of this rule.</summary>
    public const string InvalidCode = "TEST_PATH_INVALID";

    /// <summary>The longest path including its query.</summary>
    public const int MaxLength = 1024;

    /// <summary>The most query pairs.</summary>
    public const int MaxQueryPairs = 20;

    /// <summary>The longest query value.</summary>
    public const int MaxValueLength = 256;

    private static readonly Regex QueryName = new("^[A-Za-z0-9._~-]{1,64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Checks a test request path.</summary>
    /// <param name="pathAndQuery">The path with an optional <c>?query</c> (no scheme, host or fragment).</param>
    /// <param name="credentialParameterName">The name of the parameter the manifest's credential occupies (query placement), or null.</param>
    /// <returns>Null when acceptable; otherwise the stable code <see cref="InvalidCode"/> (a fixed message, never the input).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Length, leading single slash, and the forbidden characters in the whole text.
    /// 2. Split at the first "?"; validate the path segments (no empty or dot segments, valid %XX, decoded twice).
    /// 3. Validate each query pair (count, name shape, value length) and refuse a secret-like name or the credential parameter's name.
    /// 4. Ask SecretLikeContent about the path and every value (as a JSON document, so its value rules apply).
    /// </remarks>
    public static string? Check(string? pathAndQuery, string? credentialParameterName = null)
    {
        if (string.IsNullOrEmpty(pathAndQuery) || pathAndQuery.Length > MaxLength || pathAndQuery[0] != '/' || pathAndQuery.StartsWith("//", StringComparison.Ordinal))
        {
            return InvalidCode;
        }

        foreach (var c in pathAndQuery)
        {
            if (char.IsControl(c) || char.IsWhiteSpace(c) || c is '\\' or '@' or '#')
            {
                return InvalidCode;
            }
        }

        var queryStart = pathAndQuery.IndexOf('?');
        var path = queryStart < 0 ? pathAndQuery : pathAndQuery[..queryStart];
        var query = queryStart < 0 ? string.Empty : pathAndQuery[(queryStart + 1)..];

        if (!PathSegmentsAreSafe(path))
        {
            return InvalidCode;
        }

        var values = new List<string> { path };
        if (query.Length > 0 || queryStart >= 0)
        {
            var pairs = query.Split('&');
            if (query.Length == 0 || pairs.Length > MaxQueryPairs)
            {
                return InvalidCode;
            }

            foreach (var pair in pairs)
            {
                var eq = pair.IndexOf('=');
                var name = eq < 0 ? pair : pair[..eq];
                var value = eq < 0 ? string.Empty : pair[(eq + 1)..];
                if (!QueryName.IsMatch(name) || value.Length > MaxValueLength || !PercentEncodingIsValid(value))
                {
                    return InvalidCode;
                }

                if (credentialParameterName is { Length: > 0 } && string.Equals(name, credentialParameterName, StringComparison.OrdinalIgnoreCase))
                {
                    return InvalidCode;
                }

                if (NameIsSecretLike(name))
                {
                    return InvalidCode;
                }

                values.Add(SafeUnescape(value));
            }
        }

        return ContainsSecretLikeValue(values) ? InvalidCode : null;
    }

    /// <summary>Splits a checked path-and-query into its parts for display and logging of names only.</summary>
    /// <param name="pathAndQuery">A text that passed <see cref="Check"/>.</param>
    /// <returns>The path and the query parameter NAMES (never the values).</returns>
    public static (string Path, IReadOnlyList<string> QueryNames) Split(string pathAndQuery)
    {
        var queryStart = pathAndQuery.IndexOf('?');
        var path = queryStart < 0 ? pathAndQuery : pathAndQuery[..queryStart];
        var names = queryStart < 0
            ? new List<string>()
            : pathAndQuery[(queryStart + 1)..].Split('&').Select(p => p.Contains('=') ? p[..p.IndexOf('=')] : p).ToList();
        return (path, names);
    }

    /// <summary>True when every path segment is safe: no empty (except a trailing one) or dot segment, valid %XX, and no decoded dot, slash or backslash.</summary>
    private static bool PathSegmentsAreSafe(string path)
    {
        if (!PercentEncodingIsValid(path))
        {
            return false;
        }

        var segments = path.Split('/');
        for (var i = 1; i < segments.Length; i++)
        {
            var segment = segments[i];
            if (segment.Length == 0)
            {
                if (i == segments.Length - 1)
                {
                    continue; // a trailing slash
                }

                return false;
            }

            var once = SafeUnescape(segment);
            var twice = SafeUnescape(once);
            foreach (var text in new[] { segment, once, twice })
            {
                if (text is "." or ".." || text.Contains('/') || text.Contains('\\') || text.Any(char.IsControl))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>True when every "%" in the text is followed by two hexadecimal digits.</summary>
    private static bool PercentEncodingIsValid(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '%' && (i + 2 >= text.Length || !Uri.IsHexDigit(text[i + 1]) || !Uri.IsHexDigit(text[i + 2])))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>URL-decodes a path segment or query part; text that is not valid percent-encoding is returned unchanged.</summary>
    private static string SafeUnescape(string text)
    {
        try
        {
            return Uri.UnescapeDataString(text);
        }
        catch (UriFormatException)
        {
            return text;
        }
    }

    /// <summary>True when the platform's secret rules flag the query parameter name (as a JSON property name).</summary>
    private static bool NameIsSecretLike(string name)
    {
        var json = new StringBuilder("{").Append(JsonSerializer.Serialize(name)).Append(":\"x\"}").ToString();
        return SecretLikeContent.FindPaths(json).Count > 0;
    }

    /// <summary>True when any text is shaped like a credential (authorization header, private key, JWT, AWS key, connection-string password, signature parameter).</summary>
    private static bool ContainsSecretLikeValue(IReadOnlyList<string> texts)
    {
        var json = JsonSerializer.Serialize(texts);
        return SecretLikeContent.FindPaths(json).Count > 0;
    }
}
