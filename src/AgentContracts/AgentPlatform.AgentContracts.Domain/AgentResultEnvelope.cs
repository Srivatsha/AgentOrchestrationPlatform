// File: AgentResultEnvelope.cs
// The typed model of the one output envelope every contract-bearing agent returns (ADR 0002, section 2.2): a status that drives workflow branches, the
// result that matches the agent's output schema, a short summary, artifact references (never contents), evidence, issues and an optional model-reported
// confidence. It is parsed only AFTER the submitted JSON passed ResultEnvelopeSchema validation, so the parser may assume the shape.

using System.Text.Json;

namespace AgentPlatform.AgentContracts;

/// <summary>One artifact the agent produced, by reference.</summary>
/// <param name="Name">A human label, such as a file name.</param>
/// <param name="Ref">The artifact reference: an artifact id (a GUID), optionally written <c>artifact://&lt;guid&gt;</c>. Contents never travel in the envelope.</param>
/// <param name="Rows">Optional row count for a data set.</param>
/// <param name="Format">Optional format label such as csv.</param>
public sealed record EnvelopeArtifact(string Name, string Ref, long? Rows, string? Format);

/// <summary>One thing the agent looked at or did, for audit and step details.</summary>
/// <param name="Kind">The kind, such as screenshot, trace, query or source.</param>
/// <param name="Ref">Optional reference (an artifact reference or a source label).</param>
/// <param name="Note">Optional note.</param>
public sealed record EnvelopeEvidence(string Kind, string? Ref, string? Note);

/// <summary>One problem the agent reports about its own work.</summary>
/// <param name="Code">A stable code such as FIELD_MISSING.</param>
/// <param name="Message">What is wrong.</param>
/// <param name="Field">Optional field the problem concerns.</param>
public sealed record EnvelopeIssue(string Code, string Message, string? Field);

/// <summary>The agent's answer.</summary>
/// <param name="Status">succeeded, needs_review or failed (see <see cref="Statuses"/>).</param>
/// <param name="ResultJson">The result as raw JSON text matching the agent's output schema; null only when the status is failed and none was given.</param>
/// <param name="Summary">One or two sentences for people and step details.</param>
/// <param name="Artifacts">Artifact references.</param>
/// <param name="Evidence">Evidence records.</param>
/// <param name="Issues">Issues the agent reports.</param>
/// <param name="Confidence">The model's own confidence from 0 to 1. Model-reported and not calibrated: never a probability to rely on.</param>
public sealed record AgentResultEnvelope(
    string Status,
    string? ResultJson,
    string Summary,
    IReadOnlyList<EnvelopeArtifact> Artifacts,
    IReadOnlyList<EnvelopeEvidence> Evidence,
    IReadOnlyList<EnvelopeIssue> Issues,
    double? Confidence)
{
    /// <summary>The three allowed status values.</summary>
    public static class Statuses
    {
        /// <summary>The agent did its job.</summary>
        public const string Succeeded = "succeeded";

        /// <summary>The agent is unsure and wants a person to look. A successful step: authors branch on it explicitly (there is no automatic routing).</summary>
        public const string NeedsReview = "needs_review";

        /// <summary>The agent could not do its job.</summary>
        public const string Failed = "failed";
    }

    /// <summary>Builds the envelope an agent without an output schema is given: succeeded, with the answer text as <c>result.text</c>.</summary>
    /// <param name="text">The agent's final answer text.</param>
    /// <returns>The synthesized envelope.</returns>
    public static AgentResultEnvelope FromText(string text) => new(
        Statuses.Succeeded,
        JsonSerializer.Serialize(new { text }),
        text.Length <= 300 ? text : text[..300] + "...",
        Array.Empty<EnvelopeArtifact>(),
        Array.Empty<EnvelopeEvidence>(),
        Array.Empty<EnvelopeIssue>(),
        null);

    /// <summary>Reads an envelope from JSON that has already passed envelope validation.</summary>
    /// <param name="json">The submitted JSON.</param>
    /// <returns>The envelope.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read status and summary (both required by the schema).
    /// 2. Keep result as raw text, and read the three lists and the confidence when present.
    /// </remarks>
    public static AgentResultEnvelope Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        return new AgentResultEnvelope(
            root.GetProperty("status").GetString()!,
            root.TryGetProperty("result", out var result) ? result.GetRawText() : null,
            root.GetProperty("summary").GetString()!,
            List(root, "artifacts", a => new EnvelopeArtifact(
                a.GetProperty("name").GetString()!,
                a.GetProperty("ref").GetString()!,
                a.TryGetProperty("rows", out var rows) && rows.TryGetInt64(out var r) ? r : null,
                Text(a, "format"))),
            List(root, "evidence", e => new EnvelopeEvidence(e.GetProperty("kind").GetString()!, Text(e, "ref"), Text(e, "note"))),
            List(root, "issues", i => new EnvelopeIssue(i.GetProperty("code").GetString()!, i.GetProperty("message").GetString()!, Text(i, "field"))),
            root.TryGetProperty("confidence", out var confidence) && confidence.TryGetDouble(out var c) ? c : null);
    }

    /// <summary>Writes the envelope as the JSON object a node exposes as its output fields (status, result, summary, artifacts, evidence, issues, confidence).</summary>
    /// <param name="writer">The writer; the members are written into the open object.</param>
    /// <remarks>
    /// Steps:
    /// 1. Write status and summary, then result (raw) when there is one, else null.
    /// 2. Write artifacts, evidence and issues as arrays (empty when none), and confidence when given.
    /// </remarks>
    public void WriteMembers(Utf8JsonWriter writer)
    {
        writer.WriteString("status", Status);
        writer.WritePropertyName("result");
        if (ResultJson is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            using var result = JsonDocument.Parse(ResultJson);
            result.RootElement.WriteTo(writer);
        }

        writer.WriteString("summary", Summary);
        writer.WriteStartArray("artifacts");
        foreach (var artifact in Artifacts)
        {
            writer.WriteStartObject();
            writer.WriteString("name", artifact.Name);
            writer.WriteString("ref", artifact.Ref);
            if (artifact.Rows is { } rows)
            {
                writer.WriteNumber("rows", rows);
            }

            if (artifact.Format is not null)
            {
                writer.WriteString("format", artifact.Format);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("evidence");
        foreach (var item in Evidence)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", item.Kind);
            if (item.Ref is not null)
            {
                writer.WriteString("ref", item.Ref);
            }

            if (item.Note is not null)
            {
                writer.WriteString("note", item.Note);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("issues");
        foreach (var issue in Issues)
        {
            writer.WriteStartObject();
            writer.WriteString("code", issue.Code);
            writer.WriteString("message", issue.Message);
            if (issue.Field is not null)
            {
                writer.WriteString("field", issue.Field);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        if (Confidence is { } confidence)
        {
            writer.WriteNumber("confidence", confidence);
        }
    }

    /// <summary>Reads an optional string member.</summary>
    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Reads an optional array member, mapping each element.</summary>
    private static IReadOnlyList<T> List<T>(JsonElement root, string name, Func<JsonElement, T> map) =>
        root.TryGetProperty(name, out var array) && array.ValueKind == JsonValueKind.Array
            ? array.EnumerateArray().Select(map).ToList()
            : Array.Empty<T>();
}
