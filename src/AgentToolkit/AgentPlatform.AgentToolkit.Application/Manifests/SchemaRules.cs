// File: SchemaRules.cs
// Structural rules for the JSON Schema objects a manifest carries (connection parameters, operation output) and for the path
// templates of operations (build-connector-framework, controls C10, C12, C13, C22). There is no schema library and no retrieval of
// any kind: a schema is only read as data, so nothing can be fetched (C12). A regular expression is compiled with
// RegexOptions.NonBacktracking and a short timeout, so a hostile pattern cannot burn CPU (C13).

using System.Text.Json;
using System.Text.RegularExpressions;
using AgentPlatform.AgentCatalog.Domain.Rules;

namespace AgentPlatform.AgentToolkit.Application.Manifests;

/// <summary>Checks tenant-supplied JSON Schemas structurally. Never evaluates a remote reference.</summary>
public static class SchemaRules
{
    private const string Draft202012 = "https://json-schema.org/draft/2020-12/schema";

    /// <summary>Checks one schema object recursively for remote references, depth, property count, patterns and (optionally) secret-like property names.</summary>
    /// <param name="schema">The schema object.</param>
    /// <param name="path">The masked path of the schema in the manifest.</param>
    /// <param name="errors">Receives the problems.</param>
    /// <param name="forbidSecretProperties">True for connection parameters (C22): secret-like names, format password and writeOnly are refused.</param>
    /// <remarks>
    /// Steps:
    /// 1. Walk the schema through properties, items, additionalProperties, allOf, anyOf, oneOf and $defs, counting schema depth (at most 16).
    /// 2. Refuse $id, a $schema other than the draft 2020-12 meta-schema id, and any $ref that is not a same-document fragment (#/...).
    /// 3. Refuse more than 100 properties on one object and a pattern that is too long or does not compile non-backtracking.
    /// 4. For connection parameters, refuse secret-like property names, format password and writeOnly true.
    /// </remarks>
    public static void Check(JsonElement schema, string path, List<ManifestError> errors, bool forbidSecretProperties) =>
        Walk(schema, path, 1, errors, forbidSecretProperties);

    /// <summary>True when the pattern is within 512 characters and compiles with the non-backtracking engine.</summary>
    /// <param name="pattern">The regular expression text.</param>
    /// <returns>True when safe to use.</returns>
    public static bool IsSafePattern(string pattern)
    {
        if (pattern.Length > ConnectorLimits.MaxPattern)
        {
            return false;
        }

        try
        {
            _ = new Regex(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or RegexParseException)
        {
            return false;
        }
    }

    /// <summary>True when a property name looks like it names a secret (the platform's SecretLikeContent key rules).</summary>
    /// <param name="name">The property name.</param>
    /// <returns>True when secret-like.</returns>
    public static bool IsSecretLikeName(string name)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, string> { [name] = "x" });
        return SecretLikeContent.FindPaths(json).Count > 0;
    }

    /// <summary>One recursive step of <see cref="Check"/>.</summary>
    private static void Walk(JsonElement schema, string path, int depth, List<ManifestError> errors, bool forbidSecrets)
    {
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (depth > ConnectorLimits.MaxSchemaDepth)
        {
            errors.Add(new ManifestError("SCHEMA_TOO_DEEP", path, "A schema may be nested at most 16 levels deep."));
            return;
        }

        foreach (var property in schema.EnumerateObject())
        {
            var childPath = $"{path}.{SecretLikeContent.MaskSegment(property.Name, false)}";
            switch (property.Name)
            {
                case "$id":
                    errors.Add(new ManifestError("SCHEMA_REMOTE_REF", childPath, "$id is not allowed in a schema."));
                    break;
                case "$schema":
                    if (!(property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() == Draft202012))
                    {
                        errors.Add(new ManifestError("SCHEMA_REMOTE_REF", childPath, "$schema may only name the JSON Schema draft 2020-12 meta-schema."));
                    }

                    break;
                case "$ref":
                    if (!(property.Value.ValueKind == JsonValueKind.String && IsLocalRef(property.Value.GetString()!)))
                    {
                        errors.Add(new ManifestError("SCHEMA_REMOTE_REF", childPath, "$ref may only point inside the same document (#/...)."));
                    }

                    break;
                case "pattern":
                    if (!(property.Value.ValueKind == JsonValueKind.String && IsSafePattern(property.Value.GetString()!)))
                    {
                        errors.Add(new ManifestError("PATTERN_INVALID", childPath, "pattern is not a valid non-backtracking regular expression of at most 512 characters."));
                    }

                    break;
                case "format":
                    if (forbidSecrets && property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() == "password")
                    {
                        errors.Add(new ManifestError("SECRET_PARAMETER", childPath, "A connection parameter cannot be a password; credentials belong to a credential scope."));
                    }

                    break;
                case "writeOnly":
                    if (forbidSecrets && property.Value.ValueKind == JsonValueKind.True)
                    {
                        errors.Add(new ManifestError("SECRET_PARAMETER", childPath, "A connection parameter cannot be write-only; credentials belong to a credential scope."));
                    }

                    break;
                case "properties":
                    if (property.Value.ValueKind == JsonValueKind.Object)
                    {
                        if (property.Value.EnumerateObject().Count() > ConnectorLimits.MaxSchemaProperties)
                        {
                            errors.Add(new ManifestError("SCHEMA_TOO_MANY_PROPERTIES", childPath, "A schema object may declare at most 100 properties."));
                            break;
                        }

                        foreach (var child in property.Value.EnumerateObject())
                        {
                            var name = SecretLikeContent.MaskSegment(child.Name, false);
                            if (forbidSecrets && IsSecretLikeName(child.Name))
                            {
                                errors.Add(new ManifestError("SECRET_PARAMETER", $"{childPath}.{SecretLikeContent.MaskSegment(child.Name, true)}", "A connection parameter cannot be named like a secret; credentials belong to a credential scope."));
                            }

                            Walk(child.Value, $"{childPath}.{name}", depth + 1, errors, forbidSecrets);
                        }
                    }

                    break;
                case "$defs":
                case "definitions":
                    if (property.Value.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var child in property.Value.EnumerateObject())
                        {
                            Walk(child.Value, $"{childPath}.{SecretLikeContent.MaskSegment(child.Name, false)}", depth + 1, errors, forbidSecrets);
                        }
                    }

                    break;
                case "items":
                case "additionalProperties":
                case "not":
                    Walk(property.Value, childPath, depth + 1, errors, forbidSecrets);
                    break;
                case "allOf":
                case "anyOf":
                case "oneOf":
                    if (property.Value.ValueKind == JsonValueKind.Array)
                    {
                        var i = 0;
                        foreach (var child in property.Value.EnumerateArray())
                        {
                            Walk(child, $"{childPath}[{i++}]", depth + 1, errors, forbidSecrets);
                        }
                    }

                    break;
            }
        }
    }

    /// <summary>True for a same-document fragment reference such as #/$defs/x.</summary>
    private static bool IsLocalRef(string reference) =>
        reference.StartsWith("#/", StringComparison.Ordinal) && !reference.Contains("://", StringComparison.Ordinal) && reference.Length <= 512;
}

/// <summary>The path-template rules of C10: a template is a path, never a URL.</summary>
public static class PathTemplateRule
{
    private const string SegmentCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~:!$&'()*+,;=";
    private static readonly Regex PlaceholderName = new("^[A-Za-z_][A-Za-z0-9_]{0,63}$", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>Checks a path template and lists its placeholders.</summary>
    /// <param name="template">The template, for example /users/{id}.</param>
    /// <param name="placeholders">The placeholder names found (valid only when the result is null).</param>
    /// <returns>Null when the template is acceptable; otherwise fixed text naming the rule broken (never the template).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse anything that does not start with exactly one /, is longer than 1,024, or holds backslash, @, ?, #, %, whitespace or control characters.
    /// 2. Split on / and refuse empty, . and .. segments.
    /// 3. A segment is either literal characters from a safe set or exactly one {name} placeholder; a partial placeholder is refused.
    /// </remarks>
    public static string? Check(string template, out IReadOnlyCollection<string> placeholders)
    {
        var found = new List<string>();
        placeholders = found;
        if (template.Length is 0 or > 1024 || template[0] != '/' || template.StartsWith("//", StringComparison.Ordinal))
        {
            return "The path must start with exactly one / and be at most 1,024 characters; absolute URLs and //host are not allowed.";
        }

        if (template.Any(c => c is '\\' or '@' or '?' or '#' or '%' || char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            return "The path must not contain backslash, @, ?, #, %, spaces or control characters; declare query parameters separately.";
        }

        if (template == "/")
        {
            return null;
        }

        foreach (var segment in template[1..].Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                return "The path must not have empty, . or .. segments.";
            }

            if (segment[0] == '{' || segment.Contains('{') || segment.Contains('}'))
            {
                if (segment[0] != '{' || segment[^1] != '}' || segment.Count(c => c == '{') != 1 || segment.Count(c => c == '}') != 1
                    || !PlaceholderName.IsMatch(segment[1..^1]))
                {
                    return "A placeholder must be a whole path segment written {name}.";
                }

                found.Add(segment[1..^1]);
                continue;
            }

            if (segment.Any(c => !SegmentCharacters.Contains(c)))
            {
                return "A path segment may contain only letters, digits and - . _ ~ : ! $ & ' ( ) * + , ; =.";
            }
        }

        return null;
    }
}
