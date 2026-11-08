// File: SecretLikeContent.cs
// A tool definition holds only a credential target type and scope name, never a secret (spec section
// 21; this chunk's Do-not list). This rule is the guard on the two free-form fields that could carry
// one and reach the model or a connector: OperationConfigJson and InputSchemaJson. It refuses any JSON
// property whose NAME looks like a secret, at any depth, and any string VALUE shaped like an
// authorization header, private key, JWT, AWS access key, connection-string password or signed-URL
// signature. It reports paths only, never a submitted value, and masks every flagged (or very long)
// path segment because a property name can itself carry a secret. The key list extends the platform's
// shared redaction filter's key rules.
//
// False-positive choices (deliberate, heuristic errs toward refusing):
//  - Short words (pass, pwd, auth, sig, sas, signature) match only as a whole word of the name, where
//    words split on punctuation and camelCase. So "author", "bypass" and "signal" are fine, while
//    "x-auth", "db_pass" and "authMode" are flagged.
//  - "authorization" stays a substring rule (existing behaviour), so "authorization_mode" IS flagged:
//    a setting that names the authorization mechanism belongs on the credential scope, not in the tool.
//  - A name containing "token" is flagged unless its value is a JSON number or boolean, so limits such
//    as "maxTokens": 5 pass while "tokenizer": "x" or "accessToken": "x" do not.

using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>Finds secret-looking property names and values inside a JSON document.</summary>
public static class SecretLikeContent
{
    private static readonly string[] SecretKeyFragments =
    {
        "password", "passwd", "pwd", "secret", "apikey", "api_key", "api-key", "authorization",
        "credential", "privatekey", "private_key", "private-key", "connectionstring", "connection_string",
        "accesskey", "access_key", "bearer",
    };

    private static readonly HashSet<string> SecretKeyWords = new(StringComparer.Ordinal)
    {
        "pass", "pwd", "passwd", "auth", "signature", "sig", "sas",
    };

    private static readonly Regex CamelBoundary = new("(?<=[a-z0-9])(?=[A-Z])", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex WordSplit = new("[^A-Za-z0-9]+", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex Jwt = new("eyJ[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]+\\.[A-Za-z0-9_-]*", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex AwsAccessKey = new("(?<![A-Za-z0-9])(AKIA|ASIA)[A-Z0-9]{16}(?![A-Za-z0-9])", RegexOptions.Compiled, TimeSpan.FromSeconds(1));
    private static readonly Regex ConnectionPassword = new("(?:^|[;\\s])(?:password|pwd)\\s*=", RegexOptions.Compiled | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    private static readonly Regex SignatureParameter = new("[?&;]sig=", RegexOptions.Compiled | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    private const int MaxSegmentLength = 32;

    /// <summary>Lists the JSON paths whose property name or string value looks like a secret.</summary>
    /// <param name="json">A JSON document. Invalid JSON yields an empty list; JSON validity is checked separately.</param>
    /// <returns>Masked paths such as <c>$.headers.Aut…</c> (see <see cref="MaskSegment"/>); empty when nothing secret-like was found.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the document (an unparsable one returns nothing here).
    /// 2. Walk every object property and array element, building the path.
    /// 3. Flag a property when its name contains a secret fragment or whole secret word, or contains "token" with a non-numeric value.
    /// 4. Flag a string value shaped like an authorization header, PEM private key, JWT, AWS access key, connection-string password or sig= parameter.
    /// 5. Build every path from masked segments, so a secret inside a property name is never reported.
    /// </remarks>
    public static IReadOnlyList<string> FindPaths(string json)
    {
        var found = new List<string>();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException)
        {
            return found;
        }

        using (document)
        {
            Walk(document.RootElement, "$", found);
        }

        return found.Distinct().ToList();
    }

    /// <summary>Masks a property name for reporting: a flagged or over-long name keeps only its first 3 characters then an ellipsis.</summary>
    /// <param name="name">The raw property name.</param>
    /// <param name="flagged">True when the name was judged secret-like.</param>
    /// <returns>The name itself when it is short and unflagged; otherwise a truncated form.</returns>
    public static string MaskSegment(string name, bool flagged) =>
        flagged || IsSecretValue(name) || name.Length > MaxSegmentLength
            ? string.Concat(name.AsSpan(0, Math.Min(3, name.Length)), "…")
            : name;

    /// <summary>Recursively visits objects, arrays and strings, recording the path of every secret-looking name or value.</summary>
    private static void Walk(JsonElement element, string path, List<string> found)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var flagged = IsSecretKey(property.Name, property.Value.ValueKind);
                    var childPath = $"{path}.{MaskSegment(property.Name, flagged)}";
                    if (flagged)
                    {
                        found.Add(childPath);
                    }

                    Walk(property.Value, childPath, found);
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    Walk(item, $"{path}[{index++}]", found);
                }

                break;
            case JsonValueKind.String:
                if (IsSecretValue(element.GetString()))
                {
                    found.Add(path);
                }

                break;
        }
    }

    /// <summary>True when a property name looks like it names a secret, given the kind of its value.</summary>
    private static bool IsSecretKey(string name, JsonValueKind valueKind)
    {
        var lower = name.ToLowerInvariant();
        if (SecretKeyFragments.Any(fragment => lower.Contains(fragment, StringComparison.Ordinal)))
        {
            return true;
        }

        if (lower.Contains("token", StringComparison.Ordinal)
            && valueKind is not (JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
        {
            return true;
        }

        var words = WordSplit.Split(CamelBoundary.Replace(name, "-")).Where(w => w.Length > 0);
        return words.Any(word => SecretKeyWords.Contains(word.ToLowerInvariant()));
    }

    /// <summary>True when a string value looks like a credential: header, private key, JWT, AWS key, connection-string password or signed-URL signature.</summary>
    private static bool IsSecretValue(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        return value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)
            || value.Contains("PRIVATE KEY-----", StringComparison.Ordinal)
            || Jwt.IsMatch(value)
            || AwsAccessKey.IsMatch(value)
            || ConnectionPassword.IsMatch(value)
            || SignatureParameter.IsMatch(value);
    }
}
