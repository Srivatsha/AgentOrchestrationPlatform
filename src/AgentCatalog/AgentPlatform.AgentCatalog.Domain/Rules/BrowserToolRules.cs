// File: BrowserToolRules.cs
// The rules of a browser tool's FIXED parameters and the input schema the model sees (build-browser-engine part 2; BE-C01, BE-C18, BE-C28, BE-C29). A browser tool pins a Browser
// connection (definition version, connection, operation key) exactly like a definition tool; this file is the ONE pure place that decides which values an author may fix and what
// is left for the model:
//   * a fixed name must be a declared top-level property of the operation's catalog input schema (so a name no operation declares, and therefore any secure reference outside
//     type_into, is refused: BE-C28);
//   * secureTextRef is accepted only fixed, only as {credentialScope, field}, and its scope must equal the connection's pinned credential scope (BE-C18, SECURE_TEXT_SCOPE_MISMATCH);
//     when it is fixed the model also loses the `text` property (nothing typed comes from the model, T17a);
//   * a fixed url must not carry user information (BE-C29); literal secrets in the other values are caught by the shared SecretLikeContent scan the caller already runs;
//   * the derived schema is closed (additionalProperties false) and lists what the model may still supply, in the catalog's own order.
// No I/O, no clock, no randomness: the same input always gives the same answer.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>The outcome of checking a browser tool's fixed parameters.</summary>
/// <param name="Code">A stable code (FIXED_PARAMETERS_INVALID or SECURE_TEXT_SCOPE_MISMATCH), or null when valid.</param>
/// <param name="Message">Fixed explanatory text (never a submitted value), or null when valid.</param>
/// <param name="FixedNames">The names that are fixed (empty when none or invalid).</param>
public sealed record BrowserFixedParametersResult(string? Code, string? Message, IReadOnlySet<string> FixedNames)
{
    /// <summary>True when the fixed parameters are acceptable.</summary>
    public bool IsValid => Code is null;
}

/// <summary>Rules for browser tools.</summary>
public static class BrowserToolRules
{
    /// <summary>The name of the secure reference property of type_into.</summary>
    public const string SecureTextRefName = "secureTextRef";

    /// <summary>The code of a secure reference whose scope is not the connection's pinned scope.</summary>
    public const string ScopeMismatchCode = "SECURE_TEXT_SCOPE_MISMATCH";

    /// <summary>Checks a tool's fixed parameters against the operation's catalog input schema and the connection's pinned scope.</summary>
    /// <param name="operationKey">The operation key (one of the 24).</param>
    /// <param name="fixedParametersJson">The fixed values (a JSON object text).</param>
    /// <param name="connectionScopeName">The credential scope of the connection's active revision, or null when it has none.</param>
    /// <param name="operationInputSchemaJson">The operation's catalog input schema.</param>
    /// <returns>The result; valid carries the fixed names.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The text must parse (depth 8) to an object whose names are declared top-level properties of the operation's schema.
    /// 2. url values must be absolute and carry no user information.
    /// 3. secureTextRef: only on type_into, an object with credentialScope (string) and an optional field (username or password), the scope equal to the connection's, and no fixed text beside it.
    /// </remarks>
    public static BrowserFixedParametersResult ValidateFixed(string operationKey, string fixedParametersJson, string? connectionScopeName, string operationInputSchemaJson)
    {
        var none = (IReadOnlySet<string>)new HashSet<string>(StringComparer.Ordinal);
        JsonNode? fixedNode;
        JsonNode? schemaNode;
        try
        {
            fixedNode = JsonNode.Parse(fixedParametersJson, null, new JsonDocumentOptions { MaxDepth = 8 });
            schemaNode = JsonNode.Parse(operationInputSchemaJson, null, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException)
        {
            return Invalid("The fixed parameters must be a JSON object.", none);
        }

        if (fixedNode is not JsonObject fixedObject || schemaNode?["properties"] is not JsonObject declared)
        {
            return Invalid("The fixed parameters must be a JSON object.", none);
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, value) in fixedObject)
        {
            if (!declared.ContainsKey(name))
            {
                return Invalid("A fixed parameter is not a declared parameter of this operation.", none);
            }

            if (value is null)
            {
                return Invalid("A fixed parameter cannot be null.", none);
            }

            names.Add(name);
            if (name == "url" && !IsPlainUrl(value))
            {
                return Invalid("A fixed url must be an absolute http or https address without user information.", none);
            }

            if (name == SecureTextRefName)
            {
                var secure = CheckSecureRef(operationKey, value, connectionScopeName, none);
                if (secure is not null)
                {
                    return secure;
                }
            }
        }

        if (names.Contains(SecureTextRefName) && names.Contains("text"))
        {
            return Invalid("A tool that types a secure value cannot also fix literal text.", none);
        }

        return new BrowserFixedParametersResult(null, null, names);
    }

    /// <summary>Derives the closed input schema the model sees: the operation's properties minus the fixed names (and minus text when a secure reference is fixed).</summary>
    /// <param name="operationInputSchemaJson">The operation's catalog input schema.</param>
    /// <param name="fixedNames">The fixed names.</param>
    /// <returns>The schema JSON text.</returns>
    public static string DeriveSchema(string operationInputSchemaJson, IReadOnlySet<string> fixedNames)
    {
        var schema = JsonNode.Parse(operationInputSchemaJson)!.AsObject();
        var secure = fixedNames.Contains(SecureTextRefName);
        var properties = new JsonObject();
        if (schema["properties"] is JsonObject declared)
        {
            foreach (var (name, value) in declared)
            {
                if (fixedNames.Contains(name) || (secure && (name == "text" || name == "field")))
                {
                    continue;
                }

                properties[name] = value?.DeepClone();
            }
        }

        var required = new JsonArray();
        if (schema["required"] is JsonArray declaredRequired)
        {
            foreach (var item in declaredRequired)
            {
                var name = item?.GetValue<string>();
                if (name is not null && properties.ContainsKey(name))
                {
                    required.Add(name);
                }
            }
        }

        var derived = new JsonObject { ["type"] = "object", ["additionalProperties"] = false, ["properties"] = properties, ["required"] = required };
        if (schema["$defs"] is JsonObject definitions)
        {
            derived["$defs"] = definitions.DeepClone(); // the target and other shared shapes the remaining properties refer to
        }

        return derived.ToJsonString();
    }

    /// <summary>Tells whether the fixed secure reference (when there is one) names exactly the given scope (the publish-time repeat of BE-C18).</summary>
    /// <param name="fixedParametersJson">The fixed values text, or null.</param>
    /// <param name="scopeName">The tool version's pinned credential scope, or null.</param>
    /// <returns>True when there is no secure reference, or its scope equals <paramref name="scopeName"/>.</returns>
    public static bool SecureRefMatchesScope(string? fixedParametersJson, string? scopeName)
    {
        if (fixedParametersJson is null)
        {
            return true;
        }

        try
        {
            if (JsonNode.Parse(fixedParametersJson, null, new JsonDocumentOptions { MaxDepth = 8 }) is JsonObject obj && obj[SecureTextRefName] is { } reference)
            {
                var scope = reference is JsonObject o && o["credentialScope"] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;
                return scope is not null && scopeName is not null && string.Equals(scope, scopeName, StringComparison.Ordinal);
            }
        }
        catch (JsonException)
        {
            return false;
        }

        return true;
    }

    /// <summary>Returns the fixed JSON without the secure reference, for the literal-secret scan (the reference holds a scope NAME and the word "password", never a value).</summary>
    /// <param name="fixedParametersJson">The fixed values text.</param>
    /// <returns>The text without secureTextRef; the input when it does not parse as an object.</returns>
    public static string WithoutSecureRef(string fixedParametersJson)
    {
        try
        {
            if (JsonNode.Parse(fixedParametersJson, null, new JsonDocumentOptions { MaxDepth = 8 }) is JsonObject obj)
            {
                obj.Remove(SecureTextRefName);
                return obj.ToJsonString();
            }
        }
        catch (JsonException)
        {
            // the caller's own parse reports it
        }

        return fixedParametersJson;
    }

    /// <summary>Checks the fixed secure reference.</summary>
    private static BrowserFixedParametersResult? CheckSecureRef(string operationKey, JsonNode value, string? connectionScopeName, IReadOnlySet<string> none)
    {
        if (!string.Equals(operationKey, "type_into", StringComparison.Ordinal) || value is not JsonObject reference)
        {
            return Invalid("A secure reference is accepted only by type_into, as an object.", none);
        }

        foreach (var (name, _) in reference)
        {
            if (name is not ("credentialScope" or "field"))
            {
                return Invalid("A secure reference holds only credentialScope and field.", none);
            }
        }

        var scope = reference["credentialScope"] is JsonValue s && s.TryGetValue<string>(out var text) ? text : null;
        if (string.IsNullOrWhiteSpace(scope) || connectionScopeName is null || !string.Equals(scope, connectionScopeName, StringComparison.Ordinal))
        {
            return new BrowserFixedParametersResult(ScopeMismatchCode, "The secure reference must name the credential scope of the tool's connection.", none);
        }

        if (reference["field"] is { } field && !(field is JsonValue f && f.TryGetValue<string>(out var fieldText) && fieldText is "username" or "password"))
        {
            return Invalid("The secure reference field must be username or password.", none);
        }

        return null;
    }

    /// <summary>True for an absolute http(s) URL string with no user information.</summary>
    private static bool IsPlainUrl(JsonNode value) =>
        value is JsonValue v && v.TryGetValue<string>(out var text) && Uri.TryCreate(text, UriKind.Absolute, out var uri)
        && (uri.Scheme is "http" or "https") && string.IsNullOrEmpty(uri.UserInfo);

    /// <summary>Builds an invalid result.</summary>
    private static BrowserFixedParametersResult Invalid(string message, IReadOnlySet<string> none) => new("FIXED_PARAMETERS_INVALID", message, none);
}
