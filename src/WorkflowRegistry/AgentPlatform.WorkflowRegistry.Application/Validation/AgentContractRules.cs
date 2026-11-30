// File: AgentContractRules.cs
// The promotion checks for agent contracts (ADR 0002), run by PromotionGraphValidator:
//   AGENT_INPUT_MISMATCH   an agent.invoke node whose pinned version declares an input schema, but whose InputBindings leave out a required field, add a field a closed
//                          schema forbids, or bind a field to a value of an incompatible type. Because the check runs against the schema of the PINNED VERSION as it is now,
//                          a node pinned to a version whose schema differs from what it was wired against is caught here too.
//   TRANSFORM_MAPPING_INVALID, BINDING_NODE_NOT_UPSTREAM, TRANSFORM_OUTPUT_SCHEMA_INVALID   a data.transform node whose mapping is not a well-formed JSON mapping,
//                          refers to a node that cannot have run before it, or declares an output schema the platform cannot enforce.
// WHAT IS KNOWN AND WHAT IS NOT: a binding's type is known only when its source is an upstream agent.invoke node with a pinned version (the envelope fields status,
// summary, artifacts[n].ref ... and result.* from its output schema, or { text } when it has none) or an upstream data.transform node that declares OutputSchemaJson.
// The run's trigger payload, assets, for-each items and every other node type are UNKNOWN and are always accepted: this check must not reject a workflow that would
// run. The same applies to a schema that does not say (no type, an open object): unknown, accepted. integer and number are treated as compatible with each other.
// The run-time validation of the bound input (before the model is called) is the real guarantee; this check moves the common mistakes to promotion.

using System.Text.Json;
using AgentPlatform.AgentContracts;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.Entities;

namespace AgentPlatform.WorkflowRegistry.Application.Validation;

/// <summary>Promotion rules for typed agent inputs and the data.transform node.</summary>
public static class AgentContractRules
{
    /// <summary>The issue code for a typed agent input that does not fit its bindings.</summary>
    public const string InputMismatchCode = "AGENT_INPUT_MISMATCH";

    /// <summary>The issue code for a malformed data.transform mapping.</summary>
    public const string TransformMappingInvalidCode = "TRANSFORM_MAPPING_INVALID";

    /// <summary>The issue code for a mapping that refers to a node that cannot have run before the transform.</summary>
    public const string BindingNodeNotUpstreamCode = "BINDING_NODE_NOT_UPSTREAM";

    /// <summary>The issue code for a data.transform output schema the platform cannot enforce.</summary>
    public const string TransformOutputSchemaInvalidCode = "TRANSFORM_OUTPUT_SCHEMA_INVALID";

    private const string AgentInvoke = "agent.invoke";
    private const string DataTransform = "data.transform";
    private const int MaxMappingBytes = 64 * 1024;
    private const int MaxMappingValues = 300;
    private const int MaxMappingDepth = 8;
    private const int MaxCheckDepth = 6;

    /// <summary>Checks every agent.invoke node's InputBindings against its pinned version's input schema.</summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <param name="agentPins">The pins resolved for this tenant, keyed by agent version id (null: nothing resolved, nothing checked).</param>
    /// <param name="validator">The JSON Schema validator (null: the shared BCL validator).</param>
    /// <returns>One issue per problem, each with the node id and the input field.</returns>
    /// <remarks>
    /// Steps:
    /// 1. For each agent.invoke node whose pin resolves and declares an input schema (a schema-less agent is never checked, and a TaskInput-only node is not judged):
    /// 2. Read InputBindings as a JSON mapping; absent means every required field is missing (unless a TaskInput is given, which is not judged); a malformed mapping is one issue.
    /// 3. Check the mapping object against the schema root: required fields present, no field a closed schema forbids, and for each field the type of its value
    ///    (a literal's own type, a single binding's source type, text for anything with bindings mixed into text) against the field's declared type.
    /// 4. Recurse into literal objects and lists (a few levels), so a nested literal is held to its own nested schema.
    /// </remarks>
    public static IEnumerable<PromotionIssue> CheckAgentInputs(
        WorkflowGraphDocument graph, IReadOnlyDictionary<Guid, ResolvedAgentPin>? agentPins, IJsonSchemaValidator? validator = null)
    {
        if (agentPins is null)
        {
            yield break;
        }

        validator ??= JsonSchemaValidator.Default;
        var byId = graph.Nodes.ToDictionary(n => n.NodeId, StringComparer.Ordinal);
        foreach (var node in graph.Nodes.Where(n => n.NodeType == AgentInvoke))
        {
            if (!node.Properties.TryGetValue("AgentVersionId", out var versionText) || !Guid.TryParse(versionText, out var versionId)
                || !agentPins.TryGetValue(versionId, out var pin) || pin.InputSchemaJson is null
                || validator.ValidateSchemaDocument(pin.InputSchemaJson).Count > 0)
            {
                continue;
            }

            node.Properties.TryGetValue("InputBindings", out var bindingsText);
            node.Properties.TryGetValue("TaskInput", out var taskInput);
            using var schemaDocument = JsonDocument.Parse(pin.InputSchemaJson);
            var schema = schemaDocument.RootElement;
            var issues = new List<PromotionIssue>();

            if (string.IsNullOrWhiteSpace(bindingsText))
            {
                if (string.IsNullOrWhiteSpace(taskInput))
                {
                    foreach (var field in RequiredNames(schema, schema))
                    {
                        issues.Add(Mismatch(node, field, $"{Name(node)} needs the input field '{field}' of its agent, but the node has no InputBindings."));
                    }
                }

                foreach (var issue in issues)
                {
                    yield return issue;
                }

                continue;
            }

            var bindingsDocument = TryParse(bindingsText);
            if (bindingsDocument is null)
            {
                yield return Mismatch(node, "$", $"{Name(node)} has InputBindings that are not valid JSON.");
                continue;
            }

            using (bindingsDocument)
            {
                if (bindingsDocument.RootElement.ValueKind != JsonValueKind.Object)
                {
                    yield return Mismatch(node, "$", $"{Name(node)} has InputBindings that are not a JSON object.");
                    continue;
                }

                CheckObject(graph, byId, agentPins, node, schema, schema, bindingsDocument.RootElement, string.Empty, 0, issues);
            }

            foreach (var issue in issues.Take(20))
            {
                yield return issue;
            }
        }
    }

    /// <summary>Checks every data.transform node: a well-formed JSON mapping, bindings to nodes that can have run before it, and a usable output schema.</summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <param name="validator">The JSON Schema validator (null: the shared BCL validator).</param>
    /// <returns>One issue per problem.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A blank Mapping is left to the required-property rule.
    /// 2. The mapping must be at most 64 KB, a JSON object, within 8 levels and 300 values, with every $optional wrapper well formed and every binding well formed.
    /// 3. Every nodes.&lt;id&gt; reference must name a node that can reach the transform (so it can have run first), and not the transform itself.
    /// 4. OutputSchemaJson, when given, must be an acceptable JSON Schema.
    /// </remarks>
    public static IEnumerable<PromotionIssue> CheckTransformNodes(WorkflowGraphDocument graph, IJsonSchemaValidator? validator = null)
    {
        validator ??= JsonSchemaValidator.Default;
        foreach (var node in graph.Nodes.Where(n => n.NodeType == DataTransform))
        {
            if (node.Properties.TryGetValue("OutputSchemaJson", out var outputSchema) && !string.IsNullOrWhiteSpace(outputSchema))
            {
                var problems = validator.ValidateSchemaDocument(outputSchema);
                if (problems.Count > 0)
                {
                    yield return new PromotionIssue(TransformOutputSchemaInvalidCode, $"{Name(node)} declares an OutputSchemaJson that is not usable: {problems[0].Message}", node.NodeId, "OutputSchemaJson");
                }
            }

            if (!node.Properties.TryGetValue("Mapping", out var mapping) || string.IsNullOrWhiteSpace(mapping))
            {
                continue;
            }

            if (System.Text.Encoding.UTF8.GetByteCount(mapping) > MaxMappingBytes)
            {
                yield return new PromotionIssue(TransformMappingInvalidCode, $"{Name(node)} has a Mapping larger than {MaxMappingBytes} bytes.", node.NodeId, "Mapping");
                continue;
            }

            var document = TryParse(mapping);
            if (document is null)
            {
                yield return new PromotionIssue(TransformMappingInvalidCode, $"{Name(node)} has a Mapping that is not valid JSON.", node.NodeId, "Mapping");
                continue;
            }

            using (document)
            {
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    yield return new PromotionIssue(TransformMappingInvalidCode, $"{Name(node)} has a Mapping that is not a JSON object.", node.NodeId, "Mapping");
                    continue;
                }

                var references = new List<(string Path, BindingRef Reference)>();
                var problem = WalkMapping(document.RootElement, string.Empty, 1, new Counter(), references);
                if (problem is not null)
                {
                    yield return new PromotionIssue(TransformMappingInvalidCode, $"{Name(node)} has an invalid Mapping: {problem.Value.Message}", node.NodeId, problem.Value.Path.Length == 0 ? "Mapping" : problem.Value.Path);
                    continue;
                }

                var ancestors = Ancestors(graph, node.NodeId);
                foreach (var (path, reference) in references.Where(r => r.Reference.Root == BindingRootKind.Node))
                {
                    if (reference.Id == node.NodeId || !ancestors.Contains(reference.Id!))
                    {
                        yield return new PromotionIssue(
                            BindingNodeNotUpstreamCode,
                            $"{Name(node)} reads {{{{{reference.Text}}}}} in its Mapping, but node '{reference.Id}' is not a step that runs before it.",
                            node.NodeId,
                            path);
                    }
                }
            }
        }
    }

    // ------------------------------------------------------------------ input check

    /// <summary>Checks one JSON object of bindings against an object schema.</summary>
    private static void CheckObject(
        WorkflowGraphDocument graph, IReadOnlyDictionary<string, GraphNode> byId, IReadOnlyDictionary<Guid, ResolvedAgentPin> pins, GraphNode node,
        JsonElement root, JsonElement schema, JsonElement bindings, string path, int depth, List<PromotionIssue> issues)
    {
        schema = SchemaTypes.Deref(root, schema);
        if (schema.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var present = bindings.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        foreach (var required in RequiredNames(root, schema).Where(r => !present.ContainsKey(r)))
        {
            var field = Join(path, required);
            issues.Add(Mismatch(node, field, $"{Name(node)} does not provide the required input field '{field}'."));
        }

        schema.TryGetProperty("properties", out var properties);
        var closed = schema.TryGetProperty("additionalProperties", out var additional) && additional.ValueKind == JsonValueKind.False;
        foreach (var (name, value) in present)
        {
            var field = Join(path, name);
            var propertySchema = OpenSchema;
            if (properties.ValueKind != JsonValueKind.Object || !properties.TryGetProperty(name, out propertySchema))
            {
                if (closed)
                {
                    issues.Add(Mismatch(node, field, $"{Name(node)} binds '{field}', which is not an input field of its agent (the schema does not allow other fields)."));
                    continue;
                }

                // Nothing is declared for this field: there is no type to compare, but the value is still read, so a typo in a path to an upstream result is caught.
                propertySchema = OpenSchema;
            }

            var bound = value;
            var optional = false;
            if (value.ValueKind == JsonValueKind.Object && value.TryGetProperty(MappingOptionalKey, out var wrapped) && wrapped.ValueKind == JsonValueKind.String)
            {
                optional = true;
                bound = wrapped;
            }

            var actual = ValueTypes(graph, byId, pins, node, bound, field, out var valueProblem);
            if (valueProblem is not null)
            {
                issues.Add(Mismatch(node, field, $"{Name(node)} cannot use input field '{field}': {valueProblem}"));
                continue;
            }

            var expected = SchemaTypes.TypesOf(root, propertySchema);
            if (actual is not null && expected is not null && !Compatible(actual.Types, expected))
            {
                issues.Add(Mismatch(node, field,
                    $"{Name(node)} binds input field '{field}' to {actual.Describe}, which is {Describe(actual.Types)}, but the agent expects {Describe(expected)}."));
                continue;
            }

            // A literal object or list is held to its own nested schema (a few levels deep).
            if (!optional && depth < MaxCheckDepth)
            {
                if (value.ValueKind == JsonValueKind.Object)
                {
                    CheckObject(graph, byId, pins, node, root, propertySchema, value, field, depth + 1, issues);
                }
                else if (value.ValueKind == JsonValueKind.Array
                    && SchemaTypes.Deref(root, propertySchema).TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object)
                {
                    var index = 0;
                    foreach (var element in value.EnumerateArray().Take(20))
                    {
                        var elementField = $"{field}[{index++}]";
                        var elementActual = ValueTypes(graph, byId, pins, node, element, elementField, out var elementProblem);
                        var elementExpected = SchemaTypes.TypesOf(root, items);
                        if (elementProblem is null && elementActual is not null && elementExpected is not null && !Compatible(elementActual.Types, elementExpected))
                        {
                            issues.Add(Mismatch(node, elementField,
                                $"{Name(node)} binds '{elementField}' to {elementActual.Describe}, which is {Describe(elementActual.Types)}, but the agent expects {Describe(elementExpected)}."));
                        }
                        else if (element.ValueKind == JsonValueKind.Object)
                        {
                            CheckObject(graph, byId, pins, node, root, items, element, elementField, depth + 1, issues);
                        }
                    }
                }
            }
        }
    }

    /// <summary>The schema that says nothing ({}), used for a field the agent's schema does not declare.</summary>
    private static readonly JsonElement OpenSchema = JsonDocument.Parse("{}").RootElement.Clone();

    /// <summary>The reserved key that marks a mapping leaf optional (mirrors MappingEvaluator.OptionalKey).</summary>
    private const string MappingOptionalKey = "$optional";

    /// <summary>The set of JSON types a mapping value will have, with how to describe its source in a message.</summary>
    private sealed record ValueKind(IReadOnlySet<string> Types, string Describe);

    /// <summary>Works out the types a mapping value will have, or null when they cannot be known.</summary>
    private static ValueKind? ValueTypes(
        WorkflowGraphDocument graph, IReadOnlyDictionary<string, GraphNode> byId, IReadOnlyDictionary<Guid, ResolvedAgentPin> pins, GraphNode node,
        JsonElement value, string field, out string? problem)
    {
        problem = null;
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                var text = value.GetString() ?? string.Empty;
                if (!BindingSyntax.TryRead(text, out var references, out var single, out var syntaxError))
                {
                    problem = syntaxError;
                    return null;
                }

                if (references.Count == 0)
                {
                    return new ValueKind(new HashSet<string> { "string" }, "a text value");
                }

                if (!single)
                {
                    return new ValueKind(new HashSet<string> { "string" }, "text with bindings in it");
                }

                var reference = references[0];
                if (reference.Root == BindingRootKind.Node && !byId.ContainsKey(reference.Id!))
                {
                    problem = $"{{{{{reference.Text}}}}} names node '{reference.Id}', which is not in this workflow.";
                    return null;
                }

                if (reference.Root is BindingRootKind.Index or BindingRootKind.Count)
                {
                    return new ValueKind(new HashSet<string> { "integer" }, $"{{{{{reference.Text}}}}}");
                }

                var source = SourceTypes(byId, pins, reference, out var sourceProblem);
                problem = sourceProblem;
                return source is null ? null : new ValueKind(source, $"{{{{{reference.Text}}}}}");
            case JsonValueKind.Number:
                return new ValueKind(new HashSet<string> { value.TryGetDouble(out var d) && d == Math.Floor(d) ? "integer" : "number" }, "a number");
            case JsonValueKind.True or JsonValueKind.False:
                return new ValueKind(new HashSet<string> { "boolean" }, "a true/false value");
            case JsonValueKind.Null:
                return new ValueKind(new HashSet<string> { "null" }, "null");
            case JsonValueKind.Array:
                return new ValueKind(new HashSet<string> { "array" }, "a list");
            case JsonValueKind.Object:
                // An $optional wrapper is handled by the caller; any other object is an object literal.
                return new ValueKind(new HashSet<string> { "object" }, "an object");
            default:
                return null;
        }
    }

    /// <summary>The types a reference to an upstream node's output will have, or null when unknown.</summary>
    private static IReadOnlySet<string>? SourceTypes(
        IReadOnlyDictionary<string, GraphNode> byId, IReadOnlyDictionary<Guid, ResolvedAgentPin> pins, BindingRef reference, out string? problem)
    {
        problem = null;
        if (reference.Root != BindingRootKind.Node || !byId.TryGetValue(reference.Id!, out var upstream))
        {
            return null;
        }

        if (upstream.NodeType == DataTransform)
        {
            if (!upstream.Properties.TryGetValue("OutputSchemaJson", out var declared) || string.IsNullOrWhiteSpace(declared)
                || JsonSchemaValidator.Default.ValidateSchemaDocument(declared).Count > 0)
            {
                return null;
            }

            using var document = JsonDocument.Parse(declared);
            return SchemaTypes.Navigate(document.RootElement, document.RootElement, reference.Steps, 0, out problem, reference.Text);
        }

        if (upstream.NodeType == AgentInvoke
            && upstream.Properties.TryGetValue("AgentVersionId", out var versionText) && Guid.TryParse(versionText, out var versionId) && pins.TryGetValue(versionId, out var pin))
        {
            if (reference.Steps.Count == 0)
            {
                return new HashSet<string> { "object" };
            }

            using var envelope = JsonDocument.Parse(ResultEnvelopeSchema.EnvelopeSchemaJson);
            var first = reference.Steps[0];
            if (first.Name != "result")
            {
                // Envelope fields have fixed types; other output members of the node (agentId, toolCalls, text, ...) are not typed here.
                if (first.Name is not ("status" or "summary" or "artifacts" or "evidence" or "issues" or "confidence"))
                {
                    return null;
                }

                return SchemaTypes.Navigate(envelope.RootElement, envelope.RootElement, reference.Steps, 0, out problem, reference.Text);
            }

            var resultSchemaText = string.IsNullOrWhiteSpace(pin.OutputSchemaJson) ? ResultEnvelopeSchema.TextResultSchemaJson : pin.OutputSchemaJson;
            if (JsonSchemaValidator.Default.ValidateSchemaDocument(resultSchemaText).Count > 0)
            {
                return null;
            }

            using var result = JsonDocument.Parse(resultSchemaText);
            return SchemaTypes.Navigate(result.RootElement, result.RootElement, reference.Steps.Skip(1).ToList(), 0, out problem, reference.Text);
        }

        return null;
    }

    /// <summary>Parses JSON text for a check, or returns null when it is not valid JSON.</summary>
    private static JsonDocument? TryParse(string text)
    {
        try
        {
            return JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 32 });
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The names a schema lists as required.</summary>
    private static IEnumerable<string> RequiredNames(JsonElement root, JsonElement schema)
    {
        schema = SchemaTypes.Deref(root, schema);
        return schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array
            ? required.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.String).Select(r => r.GetString()!).ToList()
            : Array.Empty<string>();
    }

    /// <summary>True when two type sets overlap (integer and number count as the same).</summary>
    private static bool Compatible(IReadOnlySet<string> actual, IReadOnlySet<string> expected)
    {
        static string Norm(string t) => t == "integer" ? "number" : t;
        var a = actual.Select(Norm).ToHashSet(StringComparer.Ordinal);
        return expected.Select(Norm).Any(a.Contains);
    }

    /// <summary>Renders a type set for a message.</summary>
    private static string Describe(IReadOnlySet<string> types) => string.Join(" or ", types.OrderBy(t => t, StringComparer.Ordinal));

    /// <summary>Builds an AGENT_INPUT_MISMATCH issue.</summary>
    private static PromotionIssue Mismatch(GraphNode node, string field, string message) => new(InputMismatchCode, message, node.NodeId, field);

    /// <summary>Joins a parent path and a member name.</summary>
    private static string Join(string path, string name) => path.Length == 0 ? name : path + "." + name;

    // ------------------------------------------------------------------ transform mapping check

    /// <summary>A counter shared across one mapping walk.</summary>
    private sealed class Counter
    {
        /// <summary>Values seen so far.</summary>
        public int Values;
    }

    /// <summary>Walks a mapping for the caps, $optional shape and binding syntax, collecting every reference with its mapping path.</summary>
    /// <returns>The first problem with its mapping path, or null when the mapping is well formed.</returns>
    private static (string Path, string Message)? WalkMapping(JsonElement element, string path, int depth, Counter counter, List<(string, BindingRef)> references)
    {
        if (depth > MaxMappingDepth)
        {
            return (path, $"it is nested more than {MaxMappingDepth} levels deep.");
        }

        if (++counter.Values > MaxMappingValues)
        {
            return (path, $"it has more than {MaxMappingValues} values.");
        }

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty(MappingOptionalKey, out var optional))
                {
                    if (element.EnumerateObject().Count() != 1 || optional.ValueKind != JsonValueKind.String)
                    {
                        return (path, $"an object with \"{MappingOptionalKey}\" must hold only that key, with a binding string as its value.");
                    }

                    return ReadText(optional.GetString()!, path, references);
                }

                foreach (var member in element.EnumerateObject())
                {
                    var problem = WalkMapping(member.Value, Join(path, member.Name), depth + 1, counter, references);
                    if (problem is not null)
                    {
                        return problem;
                    }
                }

                return null;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    var problem = WalkMapping(item, $"{path}[{index++}]", depth + 1, counter, references);
                    if (problem is not null)
                    {
                        return problem;
                    }
                }

                return null;
            case JsonValueKind.String:
                return ReadText(element.GetString()!, path, references);
            default:
                return null;
        }
    }

    /// <summary>Reads a string leaf's bindings.</summary>
    private static (string Path, string Message)? ReadText(string text, string path, List<(string, BindingRef)> references)
    {
        if (!BindingSyntax.TryRead(text, out var found, out _, out var error))
        {
            return (path, error);
        }

        references.AddRange(found.Select(f => (path, f)));
        return null;
    }

    /// <summary>The ids of every node that can reach <paramref name="nodeId"/> along the graph's edges (so can have run before it).</summary>
    internal static HashSet<string> Ancestors(WorkflowGraphDocument graph, string nodeId)
    {
        var incoming = graph.Edges.GroupBy(e => e.ToNodeId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Select(e => e.FromNodeId).ToList(), StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(nodeId);
        while (queue.Count > 0)
        {
            if (incoming.TryGetValue(queue.Dequeue(), out var parents))
            {
                foreach (var parent in parents.Where(seen.Add))
                {
                    queue.Enqueue(parent);
                }
            }
        }

        return seen;
    }

    /// <summary>Names a node the way its author sees it.</summary>
    private static string Name(GraphNode node) => $"'{(string.IsNullOrWhiteSpace(node.DisplayName) ? node.NodeId : node.DisplayName)}'";
}

/// <summary>Reads the types a JSON Schema allows and walks a path through one, for the promotion checks. Unknown is always null, and null is always accepted.</summary>
internal static class SchemaTypes
{
    private const int MaxHops = 16;

    /// <summary>Follows local $ref chains to the schema they point at (a reference that does not resolve leaves the schema as it is).</summary>
    public static JsonElement Deref(JsonElement root, JsonElement schema)
    {
        for (var hop = 0; hop < MaxHops && schema.ValueKind == JsonValueKind.Object && schema.TryGetProperty("$ref", out var reference) && reference.ValueKind == JsonValueKind.String; hop++)
        {
            if (!TryResolve(root, reference.GetString()!, out var target))
            {
                return schema;
            }

            schema = target;
        }

        return schema;
    }

    /// <summary>The JSON types a schema allows, or null when it does not say.</summary>
    public static IReadOnlySet<string>? TypesOf(JsonElement root, JsonElement schema, int depth = 0)
    {
        schema = Deref(root, schema);
        if (schema.ValueKind != JsonValueKind.Object || depth > 6)
        {
            return null;
        }

        if (schema.TryGetProperty("type", out var type))
        {
            var names = type.ValueKind == JsonValueKind.String
                ? new[] { type.GetString()! }
                : type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!).ToArray() : Array.Empty<string>();
            return names.Length == 0 ? null : new HashSet<string>(names, StringComparer.Ordinal);
        }

        if (schema.TryGetProperty("const", out var constant))
        {
            return new HashSet<string> { KindOf(constant) };
        }

        if (schema.TryGetProperty("enum", out var values) && values.ValueKind == JsonValueKind.Array && values.GetArrayLength() > 0)
        {
            return values.EnumerateArray().Select(KindOf).ToHashSet(StringComparer.Ordinal);
        }

        foreach (var combinator in new[] { "anyOf", "oneOf" })
        {
            if (schema.TryGetProperty(combinator, out var branches) && branches.ValueKind == JsonValueKind.Array)
            {
                var union = new HashSet<string>(StringComparer.Ordinal);
                foreach (var branch in branches.EnumerateArray())
                {
                    var branchTypes = TypesOf(root, branch, depth + 1);
                    if (branchTypes is null)
                    {
                        return null;
                    }

                    union.UnionWith(branchTypes);
                }

                return union;
            }
        }

        if (schema.TryGetProperty("properties", out _))
        {
            return new HashSet<string> { "object" };
        }

        if (schema.TryGetProperty("items", out _))
        {
            return new HashSet<string> { "array" };
        }

        return null;
    }

    /// <summary>Walks a path through a schema and returns the types at its end.</summary>
    /// <param name="root">The schema document root (for references).</param>
    /// <param name="schema">The schema to start from.</param>
    /// <param name="steps">The path.</param>
    /// <param name="from">The first step to take.</param>
    /// <param name="problem">Why the path cannot exist, when the schema is closed and says so.</param>
    /// <param name="reference">The reference text, for the message.</param>
    /// <returns>The types at the end, or null when they cannot be known (or the path cannot exist, in which case <paramref name="problem"/> is set).</returns>
    public static IReadOnlySet<string>? Navigate(JsonElement root, JsonElement schema, IReadOnlyList<BindingStep> steps, int from, out string? problem, string reference)
    {
        problem = null;
        var current = schema;
        for (var i = from; i < steps.Count; i++)
        {
            current = Deref(root, current);
            if (current.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var types = TypesOf(root, current);
            var step = steps[i];
            if (step.Name is not null)
            {
                if (types is not null && !types.Contains("object"))
                {
                    problem = $"{{{{{reference}}}}} reads '{step.Name}', but the value there is {string.Join(" or ", types)}, not an object.";
                    return null;
                }

                if (current.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(step.Name, out var next))
                {
                    current = next;
                    continue;
                }

                if (current.TryGetProperty("additionalProperties", out var additional))
                {
                    if (additional.ValueKind == JsonValueKind.Object)
                    {
                        current = additional;
                        continue;
                    }

                    if (additional.ValueKind == JsonValueKind.False && current.TryGetProperty("properties", out _))
                    {
                        problem = $"{{{{{reference}}}}} reads '{step.Name}', which the upstream schema does not have.";
                        return null;
                    }
                }

                return null;
            }

            if (types is not null && !types.Contains("array"))
            {
                problem = $"{{{{{reference}}}}} reads element [{step.Index}], but the value there is {string.Join(" or ", types)}, not a list.";
                return null;
            }

            if (current.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object)
            {
                current = items;
                continue;
            }

            return null;
        }

        return TypesOf(root, current);
    }

    /// <summary>The JSON type name of a value.</summary>
    private static string KindOf(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => "string",
        JsonValueKind.Number => "number",
        JsonValueKind.True or JsonValueKind.False => "boolean",
        JsonValueKind.Array => "array",
        JsonValueKind.Object => "object",
        _ => "null",
    };

    /// <summary>Resolves a local reference ("#" or "#/a/b").</summary>
    private static bool TryResolve(JsonElement root, string reference, out JsonElement target)
    {
        target = root;
        if (reference == "#")
        {
            return true;
        }

        if (!reference.StartsWith("#/", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var raw in reference[2..].Split('/'))
        {
            var step = Uri.UnescapeDataString(raw).Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (target.ValueKind == JsonValueKind.Object && target.TryGetProperty(step, out var next))
            {
                target = next;
            }
            else
            {
                return false;
            }
        }

        return true;
    }
}
