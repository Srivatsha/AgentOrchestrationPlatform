// File: AgentTemplateLoader.cs
// The source of the platform-shipped agent templates: versioned JSON definitions EMBEDDED in this assembly (one file per template under
// Templates/Definitions, logical name AgentTemplates/<id>.template.json). Why embedded and not seeded into the database:
//   * no migration is needed, and shipping a new template version is just shipping code, reviewed like any other change;
//   * a tenant (even an Admin) cannot alter or delete shipped content, because it is not in any table the tenant can write;
//   * the definition is identical in every environment, so a template never drifts between a dev and a production database.
// A tenant gets its OWN copy only when it uses a template (AgentTemplateService), and from then on edits the copy, never the template.
// The loader is public so other test projects (the contract tests) can read the typed templates without going through HTTP or SQL.
// A malformed shipped definition is a build defect, so loading throws (and a test loads every template).

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentPlatform.AgentCatalog.Application.Templates;

/// <summary>Loads the embedded agent template definitions.</summary>
public static class AgentTemplateLoader
{
    private const string ResourcePrefix = "AgentTemplates/";
    private static readonly Lazy<IReadOnlyList<AgentTemplate>> Cache = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Gets every shipped template, ordered by template id.</summary>
    /// <returns>The typed templates (cached; the list is immutable).</returns>
    public static IReadOnlyList<AgentTemplate> LoadAll() => Cache.Value;

    /// <summary>Finds one template by its id.</summary>
    /// <param name="templateId">The slug, compared ordinally and case-sensitively (ids are lower-case).</param>
    /// <returns>The template, or null when there is none.</returns>
    public static AgentTemplate? Find(string templateId) =>
        Cache.Value.FirstOrDefault(t => string.Equals(t.TemplateId, templateId, StringComparison.Ordinal));

    /// <summary>Reads and parses every embedded definition.</summary>
    /// <returns>The templates ordered by id.</returns>
    /// <remarks>
    /// Steps:
    /// 1. List the assembly's embedded resources under the template prefix.
    /// 2. Parse each into an <see cref="AgentTemplate"/>, refusing a malformed or duplicate definition.
    /// 3. Order by template id so lists are stable.
    /// </remarks>
    private static IReadOnlyList<AgentTemplate> Load()
    {
        var assembly = typeof(AgentTemplateLoader).Assembly;
        var templates = new List<AgentTemplate>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)).OrderBy(n => n, StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            var template = Parse(reader.ReadToEnd(), name);
            if (templates.Any(t => t.TemplateId == template.TemplateId))
            {
                throw new InvalidOperationException($"Agent template '{template.TemplateId}' is defined twice.");
            }

            templates.Add(template);
        }

        return templates.OrderBy(t => t.TemplateId, StringComparer.Ordinal).ToArray();
    }

    /// <summary>Parses one definition text.</summary>
    /// <param name="json">The definition JSON.</param>
    /// <param name="source">The resource name, for error messages.</param>
    /// <returns>The typed template.</returns>
    /// <exception cref="InvalidOperationException">The definition is malformed (a shipped-content defect).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Parse the JSON object and read the scalar fields, refusing a missing id, version or name.
    /// 2. Re-serialize each schema compactly so it is stored the way the catalog stores schemas.
    /// 3. Read the limits, the required engines and each minimum tool (every tool needs a name, connector type, operation and schema).
    /// </remarks>
    public static AgentTemplate Parse(string json, string source)
    {
        try
        {
            var root = JsonNode.Parse(json)?.AsObject() ?? throw new InvalidOperationException("not an object");
            var limits = root["limits"]?.AsObject() ?? throw new InvalidOperationException("limits missing");
            var tools = (root["minimumTools"]?.AsArray() ?? new JsonArray()).Select(t =>
            {
                var o = t!.AsObject();
                return new AgentTemplateTool(
                    Text(o, "toolName"), Text(o, "connectorType"), Text(o, "operationKey"), Text(o, "sideEffect"),
                    Text(o, "description"), (o["inputSchema"] ?? throw new InvalidOperationException("tool inputSchema missing")).ToJsonString());
            }).ToArray();
            return new AgentTemplate(
                Text(root, "templateId"),
                root["templateVersion"]?.GetValue<int>() ?? throw new InvalidOperationException("templateVersion missing"),
                Text(root, "name"),
                Text(root, "description"),
                Text(root, "purpose"),
                Text(root, "category"),
                (root["requiredEngines"]?.AsArray() ?? new JsonArray()).Select(e => e!.GetValue<string>()).ToArray(),
                root["instructions"]?.GetValue<string>() ?? string.Empty,
                root["inputSchema"]?.ToJsonString(),
                root["outputSchema"]?.ToJsonString(),
                new AgentTemplateLimits(
                    limits["maxIterations"]!.GetValue<int>(), limits["maxContextTokens"]!.GetValue<int>(),
                    limits["maxToolCallsPerResponse"]!.GetValue<int>(), limits["maxToolCallsPerNode"]!.GetValue<int>()),
                root["suggestedModelAlias"]?.GetValue<string>(),
                tools,
                ReadConnectionTools(root),
                root["exampleInput"]?.ToJsonString());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException or FormatException)
        {
            throw new InvalidOperationException($"Agent template definition '{source}' is malformed: {ex.Message}", ex);
        }
    }

    /// <summary>Reads the optional connectionTools block of a definition.</summary>
    /// <param name="root">The definition object.</param>
    /// <returns>The typed block, or null when the definition has none.</returns>
    /// <remarks>
    /// Steps:
    /// 1. No block means a template without connection tools.
    /// 2. Require an engine and sane bounds (1 to 10 connections, min not above max).
    /// 3. operations is either the word allRead, or a non-empty list of operation keys; secureText is none or optional.
    /// </remarks>
    private static AgentTemplateConnectionTools? ReadConnectionTools(JsonObject root)
    {
        if (root["connectionTools"] is not JsonObject block)
        {
            return null;
        }

        var min = block["minConnections"]?.GetValue<int>() ?? throw new InvalidOperationException("minConnections missing");
        var max = block["maxConnections"]?.GetValue<int>() ?? throw new InvalidOperationException("maxConnections missing");
        if (min < 1 || max < min || max > 10)
        {
            throw new InvalidOperationException("connectionTools bounds are invalid");
        }

        var allRead = block["operations"] is JsonValue word && word.TryGetValue<string>(out var text) && text == "allRead";
        var operations = allRead
            ? Array.Empty<string>()
            : (block["operations"] as JsonArray ?? throw new InvalidOperationException("operations must be allRead or a list")).Select(o => o!.GetValue<string>()).ToArray();
        if (!allRead && operations.Length == 0)
        {
            throw new InvalidOperationException("operations is empty");
        }

        var secure = block["secureText"]?.GetValue<string>() ?? "none";
        if (secure is not ("none" or "optional"))
        {
            throw new InvalidOperationException("secureText must be none or optional");
        }

        return new AgentTemplateConnectionTools(Text(block, "engine"), min, max, allRead, operations, secure == "optional");
    }

    /// <summary>Reads a required, non-blank string member.</summary>
    /// <param name="node">The object.</param>
    /// <param name="name">The member name.</param>
    /// <returns>The text.</returns>
    private static string Text(JsonObject node, string name) =>
        node[name]?.GetValue<string>() is { Length: > 0 } text ? text : throw new InvalidOperationException($"'{name}' is missing or blank");
}
