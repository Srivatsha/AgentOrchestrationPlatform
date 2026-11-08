// File: SecretLikeContent.cs
// A tool definition holds only a credential target type and scope name, never a secret (spec section
// 21; this chunk's Do-not list). This rule is the guard on the one free-form field that could carry
// one, OperationConfigJson: it refuses any JSON property whose NAME looks like a secret, at any depth,
// and any string VALUE that looks like an authorization header or a private key. It reports property
// names and paths only, never a submitted value, so a rejected secret is not echoed into a response
// or a log. The key list matches the platform's shared redaction filter's key rules.

using System.Text.Json;

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>Finds secret-looking property names and values inside a JSON document.</summary>
public static class SecretLikeContent
{
    private static readonly string[] SecretKeyFragments =
    {
        "password", "passwd", "secret", "apikey", "api_key", "api-key", "authorization",
        "credential", "privatekey", "private_key", "private-key", "connectionstring", "connection_string",
        "accesskey", "access_key", "bearer",
    };

    /// <summary>Lists the JSON paths whose property name or string value looks like a secret.</summary>
    /// <param name="json">A JSON document. Invalid JSON yields an empty list; JSON validity is checked separately.</param>
    /// <returns>Paths such as <c>$.headers.Authorization</c>; empty when nothing secret-like was found.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the document (an unparsable one returns nothing here).
    /// 2. Walk every object property and array element, building the path.
    /// 3. Flag a property when its lower-cased name contains a secret fragment or ends in "token".
    /// 4. Flag a string value that starts with "Bearer " or "Basic ", or contains a PEM private-key marker.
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

        return found;
    }

    /// <summary>Recursively visits objects, arrays and strings, recording the path of every secret-looking name or value.</summary>
    private static void Walk(JsonElement element, string path, List<string> found)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    var childPath = $"{path}.{property.Name}";
                    if (IsSecretKey(property.Name))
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

    /// <summary>True when a property name looks like it names a secret.</summary>
    private static bool IsSecretKey(string name)
    {
        var lower = name.ToLowerInvariant();
        return lower.EndsWith("token", StringComparison.Ordinal)
            || SecretKeyFragments.Any(fragment => lower.Contains(fragment, StringComparison.Ordinal));
    }

    /// <summary>True when a string value looks like an authorization header or a private key.</summary>
    private static bool IsSecretValue(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        return value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            || value.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)
            || value.Contains("PRIVATE KEY-----", StringComparison.Ordinal);
    }
}
