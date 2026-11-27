// File: LinkOperationReader.cs
// Reads the operations of a published connector definition manifest for project links (build-project-connections D6). The operation KEY is the unit a link grants; a manifest's "operations"
// array carries key, displayName and either a Relational "kind" (readTable, approvedQuery) or an HTTP "http.method". Pure: no I/O. A manifest that is not valid JSON, or has no operations
// (Browser and Mailbox definitions), yields an empty list, so their links are always "all". Part B adds tables, views and queries as operations of the same connection through the same keys.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.AgentCatalog.Application.ProjectLinks;

/// <summary>Parses a manifest's operations into link operations.</summary>
public static class LinkOperationReader
{
    private static readonly AllowListStatementValidator Statements = new();

    /// <summary>Reads the operations of a manifest.</summary>
    /// <param name="manifestJson">The published manifest JSON, or null.</param>
    /// <returns>The operations in manifest order; empty when none or when the text is not a manifest.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse (a failure yields an empty list); take the "operations" array.
    /// 2. Each element with a non-empty string "key" becomes an operation; the display name falls back to the key.
    /// 3. The kind is Table (readTable), Query (approvedQuery) or Operation (HTTP, with the method in the label when present); any other relational kind text is shown as is.
    /// 4. SE-B19: the description is carried as written; for a Relational operation (parsed by the shared parser) the reads-from names are the table's own object or the query's parsed sources (a display aid for the link approver).
    /// </remarks>
    public static IReadOnlyList<ConnectionOperation> Read(string? manifestJson)
    {
        var list = new List<ConnectionOperation>();
        if (string.IsNullOrWhiteSpace(manifestJson))
        {
            return list;
        }

        try
        {
            var specs = (OperationKeyGuard.ParseOperations(manifestJson) ?? Array.Empty<RelationalOperationSpec>()).GroupBy(o => o.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            using var document = JsonDocument.Parse(manifestJson);
            if (!document.RootElement.TryGetProperty("operations", out var operations) || operations.ValueKind != JsonValueKind.Array)
            {
                return list;
            }

            foreach (var operation in operations.EnumerateArray())
            {
                if (operation.ValueKind != JsonValueKind.Object
                    || !operation.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String || key.GetString() is not { Length: > 0 } text)
                {
                    continue;
                }

                var display = operation.TryGetProperty("displayName", out var name) && name.ValueKind == JsonValueKind.String && name.GetString() is { Length: > 0 } shown ? shown : text;
                var description = operation.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String && d.GetString() is { Length: > 0 } written ? written : null;
                list.Add(new ConnectionOperation(text, display, KindOf(operation), KindLabelOf(operation), description, specs.TryGetValue(text, out var spec) ? ReadsFrom(spec) : null));
            }
        }
        catch (JsonException)
        {
            return new List<ConnectionOperation>();
        }

        return list;
    }

    /// <summary>SE-B19: the names a Relational operation reads.</summary>
    /// <param name="spec">The parsed operation.</param>
    /// <returns>A readTable's own schema.object; a query's parsed sources (empty when the statement is refused); empty for other kinds.</returns>
    private static IReadOnlyList<string> ReadsFrom(RelationalOperationSpec spec) => spec.Kind switch
    {
        RelationalConstants.ReadTableKind => new[] { spec.Schema + "." + spec.Object },
        RelationalConstants.ApprovedQueryKind when spec.Sql is { } sql =>
            Statements.Validate(sql, spec.Parameters.Select(p => new RelationalParameterDeclaration(p.Name, p.Type, p.Sensitive)).ToList(), Array.Empty<RelationalColumnDeclaration>()).ReadsFrom ?? Array.Empty<string>(),
        _ => Array.Empty<string>(),
    };

    /// <summary>D6 (project connections b): the label people see for one operation element.</summary>
    /// <param name="operation">The operation object.</param>
    /// <returns>For a readTable its objectKind: Table, View, Indexed view, Materialized view, or "Table or view" when it has none (a legacy definition); Query for an approvedQuery; else the same as <see cref="KindOf"/>.</returns>
    /// <remarks>Steps: only a readTable is refined by its objectKind property; an unknown or non-string objectKind reads as "Table or view" (the parser refuses such a manifest anyway).</remarks>
    public static string KindLabelOf(JsonElement operation)
    {
        if (operation.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() == "readTable")
        {
            var objectKind = operation.TryGetProperty("objectKind", out var ok) && ok.ValueKind == JsonValueKind.String ? ok.GetString() : null;
            return objectKind switch
            {
                "table" => "Table",
                "view" => "View",
                "indexedView" => "Indexed view",
                "materializedView" => "Materialized view",
                _ => "Table or view",
            };
        }

        return KindOf(operation);
    }

    /// <summary>The kind label of one operation element.</summary>
    /// <param name="operation">The operation object.</param>
    /// <returns>Table, Query, Operation (GET) or the relational kind text.</returns>
    private static string KindOf(JsonElement operation)
    {
        if (operation.TryGetProperty("kind", out var kind) && kind.ValueKind == JsonValueKind.String)
        {
            return kind.GetString() switch
            {
                "readTable" => "Table",
                "approvedQuery" => "Query",
                "readView" => "View",
                { Length: > 0 } other => other,
                _ => "Operation",
            };
        }

        if (operation.TryGetProperty("http", out var http) && http.ValueKind == JsonValueKind.Object
            && http.TryGetProperty("method", out var method) && method.ValueKind == JsonValueKind.String && method.GetString() is { Length: > 0 } verb)
        {
            return "Operation (" + verb + ")";
        }

        return "Operation";
    }
}
