// File: BrowserDefinitionRules.cs
// What a Browser connector DEFINITION and its connections look like (build-browser-engine part 2, threat model 7.7, BE-C01, BE-C32). A Browser definition is a connector definition
// whose engine is "Browser" and whose provider is "playwright"; it declares NO operations (the 24 operations belong to the engine and the catalog, never to a manifest) and it
// declares the connection parameters through the same closed schema every definition uses. A Browser CONNECTION revision carries the start URL (its base URL), the DEPRECATED outbound host
// list (SE-D03: still accepted so old revisions stay valid, but IGNORED: pages may reach any address except the fixed protections), the session mode, downloads on or off, the evidence settings (screenshot on failure, per step, trace) and an optional credential scope of target type "Browser". This file
// holds the pure pieces both the platform (ConnectionService) and the tests share: the manifest template and the parameter check. The engine's own parser
// (BrowserConnectionSettings) applies the same rules again at run time and fails closed.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentPlatform.AgentToolkit.Application.Manifests;

/// <summary>The Browser definition and connection-parameter rules.</summary>
public static class BrowserDefinitionRules
{
    /// <summary>The engine type of a Browser definition.</summary>
    public const string EngineType = "Browser";

    /// <summary>The provider of a Browser definition.</summary>
    public const string Provider = "playwright";

    /// <summary>The credential target type of a Browser connection's scope (the Broker lease target for secure text).</summary>
    public const string CredentialTargetType = "Browser";

    private const int MaxHosts = 50;

    private static readonly string[] AllowedKeys = { "outboundHosts", "sessionMode", "acceptDownloads", "screenshotOnFailure", "screenshotPerStep", "trace" };

    /// <summary>Builds the manifest of a Browser definition (no operations; the closed connection-parameter schema).</summary>
    /// <param name="displayName">The display name (1 to 200 characters).</param>
    /// <param name="description">The description.</param>
    /// <returns>The manifest JSON text.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Set engine Browser and provider playwright, no auth block (secure text uses the Broker, not a placement) and no operations.
    /// 2. Declare the closed connection-parameter schema: host list, session mode, downloads and the three evidence settings.
    /// </remarks>
    public static string Manifest(string displayName, string description = "A browser connection.")
    {
        var manifest = new JsonObject
        {
            ["manifestVersion"] = 1,
            ["engine"] = EngineType,
            ["provider"] = Provider,
            ["version"] = "1.0.0",
            ["display"] = new JsonObject { ["name"] = displayName, ["description"] = description, ["iconKey"] = "generic" },
            ["auth"] = new JsonObject { ["type"] = "none" },
            ["connectionParameters"] = new JsonObject
            {
                ["type"] = "object",
                ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["outboundHosts"] = new JsonObject { ["type"] = "array", ["description"] = "Deprecated and ignored (no effect): pages may reach any address except the fixed protections; network egress is the enterprise network's job." },
                    ["sessionMode"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("perRun", "perNode", "run", "node") },
                    ["acceptDownloads"] = new JsonObject { ["type"] = "boolean" },
                    ["screenshotOnFailure"] = new JsonObject { ["type"] = "boolean" },
                    ["screenshotPerStep"] = new JsonObject { ["type"] = "boolean" },
                    ["trace"] = new JsonObject { ["type"] = "boolean" },
                },
            },
            ["operations"] = new JsonArray(),
        };
        return manifest.ToJsonString();
    }

    /// <summary>Checks a Browser connection revision's parameters (the array items the generic evaluator does not walk).</summary>
    /// <param name="parametersJson">The parameters object text.</param>
    /// <returns>The problems with masked paths and fixed text; empty when valid.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The text must be a JSON object holding only the known keys.
    /// 2. outboundHosts: at most 50 strings, each 1 to 253 characters, no wildcard, no scheme, port, path or user information.
    /// 3. sessionMode is one of the four spellings; the booleans are booleans.
    /// </remarks>
    public static IReadOnlyList<ManifestError> ValidateParameters(string parametersJson)
    {
        var errors = new List<ManifestError>();
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(parametersJson, new JsonDocumentOptions { MaxDepth = 8 });
        }
        catch (JsonException)
        {
            errors.Add(new ManifestError("PARAMETERS_NOT_JSON", "$", "The parameters must be a JSON object."));
            return errors;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                errors.Add(new ManifestError("PARAMETERS_NOT_JSON", "$", "The parameters must be a JSON object."));
                return errors;
            }

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!AllowedKeys.Contains(property.Name, StringComparer.Ordinal))
                {
                    errors.Add(new ManifestError("PARAMETER_UNKNOWN", "$.parameters", "A parameter is not declared by the Browser definition."));
                    continue;
                }

                switch (property.Name)
                {
                    case "outboundHosts":
                        CheckHosts(property.Value, errors);
                        break;
                    case "sessionMode":
                        if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString() is not ("perRun" or "perNode" or "run" or "node"))
                        {
                            errors.Add(new ManifestError("PARAMETER_ENUM", "$.parameters.sessionMode", "sessionMode must be perRun or perNode."));
                        }

                        break;
                    default:
                        if (property.Value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        {
                            errors.Add(new ManifestError("PARAMETER_TYPE", "$.parameters." + property.Name, "The value must be true or false."));
                        }

                        break;
                }
            }
        }

        return errors;
    }

    /// <summary>Checks the outbound host list.</summary>
    private static void CheckHosts(JsonElement value, List<ManifestError> errors)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > MaxHosts)
        {
            errors.Add(new ManifestError("PARAMETER_TYPE", "$.parameters.outboundHosts", "outboundHosts must be a list of at most 50 host names."));
            return;
        }

        var index = 0;
        foreach (var item in value.EnumerateArray())
        {
            var path = $"$.parameters.outboundHosts[{index++}]";
            var host = item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            if (string.IsNullOrWhiteSpace(host) || host.Length > 253 || host.IndexOfAny(new[] { '*', '/', ':', '@', '?', '#', ' ', '\\' }) >= 0)
            {
                errors.Add(new ManifestError("PARAMETER_HOST", path, "Each host must be a plain host name or a leading-dot suffix; no wildcard, scheme, port, path or user information."));
            }
        }
    }
}
