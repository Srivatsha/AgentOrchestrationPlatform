// File: RelationalToolSchemaDeriver.cs
// Derives the input schema the model sees for a tool that is pinned to an operation of a RELATIONAL definition version (the Relational twin of DefinitionToolSchemaDeriver, which
// handles HTTP operations). The schema is generated from the PUBLISHED, validated declaration only, never from a customer database:
//   * approvedQuery: one property per declared parameter (types string, integer, number, boolean, date, date-time, uuid), the required ones listed;
//   * readTable: the engine's fixed argument set (columns, filters, orderBy, limit, offset) with the declared column names as enums;
//   * describeSchema: takes no arguments, so the schema has no properties.
// All schemas are closed objects (additionalProperties false). The engine binds the real arguments again against the declaration (RelationalArgumentBinder), so this schema is guidance
// plus the Runner's top-level check, never the only guard.

using System.Text;
using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.AgentCatalog.Application.Connectors;

/// <summary>Builds the input schema of a tool over a Relational operation.</summary>
public static class RelationalToolSchemaDeriver
{
    /// <summary>Builds the JSON Schema text for one Relational operation.</summary>
    /// <param name="operation">The operation of the validated Relational manifest.</param>
    /// <returns>A closed object schema as compact JSON text.</returns>
    /// <remarks>
    /// Steps:
    /// 1. approvedQuery: a property per declared parameter with its JSON type (and a format for date, date-time, uuid; maxLength for strings); required lists the required ones.
    /// 2. readTable: columns (non-empty array of declared names), filters (up to 20), orderBy (up to 8), limit (1 to the hard cap) and offset (0 to the offset cap); nothing required.
    /// 3. describeSchema (and any other kind): an object with no properties.
    /// </remarks>
    public static string Derive(RelationalOperationSpec operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "object");
            writer.WriteBoolean("additionalProperties", false);
            writer.WriteStartObject("properties");
            if (operation.Kind == RelationalConstants.ApprovedQueryKind)
            {
                foreach (var parameter in operation.Parameters)
                {
                    WriteParameter(writer, parameter);
                }
            }
            else if (operation.Kind == RelationalConstants.ReadTableKind)
            {
                WriteReadTable(writer, operation);
            }

            writer.WriteEndObject();
            writer.WriteStartArray("required");
            if (operation.Kind == RelationalConstants.ApprovedQueryKind)
            {
                foreach (var parameter in operation.Parameters.Where(p => p.Required))
                {
                    writer.WriteStringValue(parameter.Name);
                }
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Writes one declared parameter of an approved query as a schema property.</summary>
    private static void WriteParameter(Utf8JsonWriter writer, RelationalParameterSpec parameter)
    {
        writer.WriteStartObject(parameter.Name);
        switch (parameter.Type)
        {
            case "date":
                writer.WriteString("type", "string");
                writer.WriteString("format", "date");
                break;
            case "date-time":
                writer.WriteString("type", "string");
                writer.WriteString("format", "date-time");
                break;
            case "uuid":
                writer.WriteString("type", "string");
                writer.WriteString("format", "uuid");
                break;
            case "string":
                writer.WriteString("type", "string");
                writer.WriteNumber("maxLength", parameter.MaxLength ?? RelationalLimits.MaxStringParameterLength);
                break;
            default:
                writer.WriteString("type", parameter.Type);
                break;
        }

        writer.WriteEndObject();
    }

    /// <summary>Writes the fixed argument set of a read-table operation with the declared column names as enums.</summary>
    private static void WriteReadTable(Utf8JsonWriter writer, RelationalOperationSpec operation)
    {
        writer.WriteStartObject("columns");
        writer.WriteString("type", "array");
        writer.WriteNumber("minItems", 1);
        writer.WriteStartObject("items");
        writer.WriteString("type", "string");
        WriteColumnEnum(writer, operation);
        writer.WriteEndObject();
        writer.WriteEndObject();

        writer.WriteStartObject("filters");
        writer.WriteString("type", "array");
        writer.WriteNumber("maxItems", 20);
        writer.WriteStartObject("items");
        writer.WriteString("type", "object");
        writer.WriteStartObject("properties");
        writer.WriteStartObject("column");
        writer.WriteString("type", "string");
        WriteColumnEnum(writer, operation);
        writer.WriteEndObject();
        writer.WriteStartObject("op");
        writer.WriteString("type", "string");
        writer.WriteEndObject();
        writer.WriteStartObject("value");
        writer.WriteEndObject();
        writer.WriteStartObject("values");
        writer.WriteString("type", "array");
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteStartArray("required");
        writer.WriteStringValue("column");
        writer.WriteStringValue("op");
        writer.WriteEndArray();
        writer.WriteBoolean("additionalProperties", false);
        writer.WriteEndObject();
        writer.WriteEndObject();

        writer.WriteStartObject("orderBy");
        writer.WriteString("type", "array");
        writer.WriteNumber("maxItems", 8);
        writer.WriteStartObject("items");
        writer.WriteString("type", "object");
        writer.WriteStartObject("properties");
        writer.WriteStartObject("column");
        writer.WriteString("type", "string");
        WriteColumnEnum(writer, operation);
        writer.WriteEndObject();
        writer.WriteStartObject("direction");
        writer.WriteString("type", "string");
        writer.WriteStartArray("enum");
        writer.WriteStringValue("asc");
        writer.WriteStringValue("desc");
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.WriteEndObject();
        writer.WriteStartArray("required");
        writer.WriteStringValue("column");
        writer.WriteEndArray();
        writer.WriteBoolean("additionalProperties", false);
        writer.WriteEndObject();
        writer.WriteEndObject();

        writer.WriteStartObject("limit");
        writer.WriteString("type", "integer");
        writer.WriteNumber("minimum", 1);
        writer.WriteNumber("maximum", operation.Limit is { } limit ? Math.Min(limit, RelationalLimits.HardCapRecords) : RelationalLimits.HardCapRecords);
        writer.WriteEndObject();

        writer.WriteStartObject("offset");
        writer.WriteString("type", "integer");
        writer.WriteNumber("minimum", 0);
        writer.WriteNumber("maximum", RelationalLimits.MaxOffset);
        writer.WriteEndObject();
    }

    /// <summary>Writes the enum of declared column names.</summary>
    private static void WriteColumnEnum(Utf8JsonWriter writer, RelationalOperationSpec operation)
    {
        writer.WriteStartArray("enum");
        foreach (var column in operation.Columns)
        {
            writer.WriteStringValue(column.Name);
        }

        writer.WriteEndArray();
    }
}
