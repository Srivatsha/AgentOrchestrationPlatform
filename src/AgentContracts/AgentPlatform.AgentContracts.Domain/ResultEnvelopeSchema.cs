// File: ResultEnvelopeSchema.cs
// The shared JSON Schema for the output envelope (ADR 0002, section 2.2) and the two operations built on it: composing the input schema of the built-in
// submit_result tool (the envelope with the agent's output schema placed inside "result"), and validating a submitted envelope. The agent's output schema is
// validated as its OWN document, not pasted into the envelope: its local references ("#/$defs/x") are relative to that document, so validating it
// separately keeps them correct. The model-facing tool schema is composed separately and, when the output schema uses references, nests it under $defs with
// every reference rewritten so the composed document is still self-contained. Artifact references are checked for shape here (an artifact id); whether the
// artifact belongs to the run is the Agent Runner's check, because only it can read the artifact store. Contents never enter the envelope.

using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentPlatform.AgentContracts;

/// <summary>The submit_result tool's schema and envelope validation.</summary>
public static class ResultEnvelopeSchema
{
    /// <summary>The name of the built-in tool a contract-bearing agent ends its turn with.</summary>
    public const string ToolName = "submit_result";

    /// <summary>The key under which an agent's output schema is nested when it uses references.</summary>
    private const string ResultDefinitionKey = "agentResult";

    // Stopgap: this text moves to versioned platform data in the parked build-agent-instruction-layers chunk (owner, 2026-11-26).
    /// <summary>The description the model sees for the submit_result tool.</summary>
    public const string ToolDescription =
        "Submit your final answer. Call this exactly once, when you are done; it ends your turn. Put the answer in 'result' exactly in the shape its schema requires, "
        + "give a one or two sentence 'summary', and set 'status': 'succeeded' when you did the job, "
        + "'failed' when you could not do the task at all (for example a required tool or system was unavailable and nothing was done; explain in 'issues'), "
        + "or 'needs_review' only when the work was done but a person should check it. Refer to files or data sets only by artifact reference in 'artifacts', never paste their contents.";

    /// <summary>The schema of the result for an agent with no output schema: <c>{ "text": string }</c>.</summary>
    public const string TextResultSchemaJson = "{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\"}},\"required\":[\"text\"],\"additionalProperties\":false}";

    /// <summary>The artifact reference pattern: an artifact id (a GUID), optionally written <c>artifact://&lt;guid&gt;</c>.</summary>
    public const string ArtifactRefPattern = "^(artifact://)?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$";

    /// <summary>The envelope schema with <c>result</c> left open (the agent's own schema is applied to it separately).</summary>
    public const string EnvelopeSchemaJson = """
        {
          "type": "object",
          "properties": {
            "status": { "type": "string", "enum": ["succeeded", "needs_review", "failed"], "description": "succeeded, failed (you could not do the task at all) or needs_review (the work was done but a person should check it)." },
            "result": { "description": "The answer, in the shape the agent's output schema requires. Required unless status is failed." },
            "summary": { "type": "string", "minLength": 1, "maxLength": 2000, "description": "One or two sentences for people." },
            "artifacts": {
              "type": "array", "maxItems": 50, "description": "Files or data sets you produced, by reference only.",
              "items": {
                "type": "object",
                "properties": {
                  "name": { "type": "string", "minLength": 1, "maxLength": 200 },
                  "ref": { "type": "string", "pattern": "^(artifact://)?[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$", "description": "An artifact id taken from a tool result." },
                  "rows": { "type": "integer", "minimum": 0 },
                  "format": { "type": "string", "maxLength": 50 }
                },
                "required": ["name", "ref"],
                "additionalProperties": false
              }
            },
            "evidence": {
              "type": "array", "maxItems": 50, "description": "What you looked at or did.",
              "items": {
                "type": "object",
                "properties": {
                  "kind": { "type": "string", "minLength": 1, "maxLength": 50 },
                  "ref": { "type": "string", "maxLength": 500 },
                  "note": { "type": "string", "maxLength": 1000 }
                },
                "required": ["kind"],
                "additionalProperties": false
              }
            },
            "issues": {
              "type": "array", "maxItems": 100, "description": "Problems you noticed in the data or in your own work.",
              "items": {
                "type": "object",
                "properties": {
                  "code": { "type": "string", "minLength": 1, "maxLength": 100 },
                  "message": { "type": "string", "minLength": 1, "maxLength": 1000 },
                  "field": { "type": "string", "maxLength": 200 }
                },
                "required": ["code", "message"],
                "additionalProperties": false
              }
            },
            "confidence": { "type": "number", "minimum": 0, "maximum": 1, "description": "Your own confidence from 0 to 1. Model-reported and not calibrated." }
          },
          "required": ["status", "summary"],
          "additionalProperties": false
        }
        """;

    /// <summary>Builds the input schema of the submit_result tool: the envelope with the agent's output schema inside <c>result</c>.</summary>
    /// <param name="outputSchemaJson">The agent's output schema, or null for an agent without one (then <c>result</c> is <c>{ text: string }</c>).</param>
    /// <returns>The schema as JSON text.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Start from the envelope schema.
    /// 2. If the output schema has no $ref, place it directly as <c>result</c>.
    /// 3. If it has references, nest it under $defs and make <c>result</c> a $ref to it, rewriting every reference in the nested copy so it still points inside itself.
    /// </remarks>
    public static string BuildSubmitInputSchema(string? outputSchemaJson)
    {
        var envelope = JsonNode.Parse(EnvelopeSchemaJson)!.AsObject();
        var properties = envelope["properties"]!.AsObject();
        var description = properties["result"]!["description"]!.GetValue<string>();
        var agentSchema = JsonNode.Parse(string.IsNullOrWhiteSpace(outputSchemaJson) ? TextResultSchemaJson : outputSchemaJson)!;

        if (!ContainsRef(agentSchema))
        {
            if (agentSchema is JsonObject agentObject && !agentObject.ContainsKey("description"))
            {
                agentObject["description"] = description;
            }

            properties["result"] = agentSchema;
        }
        else
        {
            RewriteRefs(agentSchema, "#/$defs/" + ResultDefinitionKey);
            envelope["$defs"] = new JsonObject { [ResultDefinitionKey] = agentSchema };
            properties["result"] = new JsonObject { ["$ref"] = "#/$defs/" + ResultDefinitionKey, ["description"] = description };
        }

        return envelope.ToJsonString();
    }

    /// <summary>Validates a submitted envelope: the envelope shape, then the result against the agent's output schema.</summary>
    /// <param name="validator">The JSON Schema validator.</param>
    /// <param name="outputSchemaJson">The agent's output schema, or null for an agent without one (the result must then be <c>{ text: string }</c>).</param>
    /// <param name="submittedJson">The arguments the model passed to submit_result.</param>
    /// <returns>The problems, each with its path; empty when the envelope is acceptable.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Validate the whole submission against the envelope schema (status, summary, artifact, evidence and issue shapes, confidence range).
    /// 2. When the status is not failed, require a result, and validate it against the agent's output schema as its own document (paths are shown as <c>$.result...</c>).
    /// 3. A failed envelope may omit the result; when it carries one it is not held to the output schema, because a failure is not an answer.
    /// </remarks>
    public static IReadOnlyList<SchemaError> Validate(IJsonSchemaValidator validator, string? outputSchemaJson, string submittedJson)
    {
        var errors = new List<SchemaError>(validator.Validate(EnvelopeSchemaJson, submittedJson));
        if (errors.Count > 0)
        {
            return errors;
        }

        using var document = JsonDocument.Parse(submittedJson);
        var failed = document.RootElement.GetProperty("status").GetString() == AgentResultEnvelope.Statuses.Failed;
        if (failed)
        {
            return errors;
        }

        if (!document.RootElement.TryGetProperty("result", out var result))
        {
            errors.Add(new SchemaError("$", "The required property 'result' is missing (it may only be left out when status is failed)."));
            return errors;
        }

        var schema = string.IsNullOrWhiteSpace(outputSchemaJson) ? TextResultSchemaJson : outputSchemaJson;
        foreach (var problem in validator.Validate(schema, result.GetRawText()))
        {
            errors.Add(new SchemaError(
                problem.Path.StartsWith("schema", StringComparison.Ordinal) ? problem.Path : "$.result" + problem.Path.TrimStart('$'),
                problem.Message));
        }

        return errors;
    }

    /// <summary>Checks the shape of an artifact reference and reads the artifact id out of it.</summary>
    /// <param name="reference">The reference text.</param>
    /// <param name="artifactId">The id on success.</param>
    /// <returns>True for a GUID, optionally prefixed <c>artifact://</c>.</returns>
    public static bool TryReadArtifactId(string? reference, out Guid artifactId)
    {
        artifactId = Guid.Empty;
        if (string.IsNullOrEmpty(reference))
        {
            return false;
        }

        var text = reference.StartsWith("artifact://", StringComparison.Ordinal) ? reference["artifact://".Length..] : reference;
        return text.Length == 36 && Guid.TryParseExact(text, "D", out artifactId) && artifactId != Guid.Empty;
    }

    /// <summary>Formats the problems as short lines for the model's repair attempt.</summary>
    /// <param name="errors">The problems.</param>
    /// <returns>One line per problem, <c>path: message</c>, at most <see cref="JsonSchemaLimits.MaxErrors"/> lines.</returns>
    public static IReadOnlyList<string> ToLines(IEnumerable<SchemaError> errors) =>
        errors.Take(JsonSchemaLimits.MaxErrors).Select(e => e.Path + ": " + e.Message).ToList();

    /// <summary>True when any $ref string appears in the schema (outside enum, const, default and examples values).</summary>
    private static bool ContainsRef(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var member in obj)
                {
                    if (member.Key == "$ref" && member.Value is JsonValue)
                    {
                        return true;
                    }

                    if (!IsDataKeyword(member.Key) && member.Value is not null && ContainsRef(member.Value))
                    {
                        return true;
                    }
                }

                return false;
            case JsonArray array:
                return array.Any(item => item is not null && ContainsRef(item));
            default:
                return false;
        }
    }

    /// <summary>Rewrites every local $ref in a schema so it points inside the copy nested at <paramref name="prefix"/>.</summary>
    private static void RewriteRefs(JsonNode node, string prefix)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(m => m.Key).ToList())
                {
                    var value = obj[key];
                    if (key == "$ref" && value is JsonValue refValue && refValue.TryGetValue<string>(out var reference))
                    {
                        obj[key] = reference == "#" ? prefix : reference.StartsWith("#/", StringComparison.Ordinal) ? prefix + reference[1..] : reference;
                    }
                    else if (!IsDataKeyword(key) && value is not null)
                    {
                        RewriteRefs(value, prefix);
                    }
                }

                break;
            case JsonArray array:
                foreach (var item in array.Where(i => i is not null))
                {
                    RewriteRefs(item!, prefix);
                }

                break;
        }
    }

    /// <summary>True for keywords whose value is data, not a schema, so a "$ref" inside it is not a reference.</summary>
    private static bool IsDataKeyword(string key) => key is "enum" or "const" or "default" or "examples";

}
