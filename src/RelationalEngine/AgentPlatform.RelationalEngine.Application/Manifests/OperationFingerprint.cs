// File: OperationFingerprint.cs
// SE-B10 (project connections part b, D5): an operation key must keep its meaning across every published version of a Relational definition, so a project
// link that picked a key can never silently grant different SQL or a different object. This file holds two PURE pieces, with no database and no I/O:
//   * OperationFingerprint.Compute: the content fingerprint of ONE parsed operation (never the raw JSON text), over a fixed property order, as lower-case
//     hex SHA-256 of the UTF-8 canonical JSON. Display name, description and objectKind are not part of it.
//   * OperationVersionRules.Check: given the operations of every previously published version and the operations of a candidate version, returns the
//     OPERATION_KEY_REUSED violations and, for information, the readTable column additions per key (the one accepted widening under an unchanged key).
// The Platform API calls Check on every Draft save and again inside the approval and publish transactions. Nothing here reads or writes a secret or a value.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Manifests;

/// <summary>Computes the content fingerprint of a parsed Relational operation (SE-B10).</summary>
public static class OperationFingerprint
{
    /// <summary>Computes the fingerprint.</summary>
    /// <param name="spec">The parsed operation.</param>
    /// <returns>Lower-case hex SHA-256 (64 characters) of the UTF-8 canonical JSON of the content fields.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Write the fields in fixed order: kind; approvedQuery: sql (exact text), parameters in declared order (name, type, required, maxLength, precision, scale, sensitive), columns in declared order (name, sqlType, sensitive), limit, timeoutSeconds; readTable: schema, object, keyColumns, limit, timeoutSeconds; describeSchema: kind only.
    /// 2. Hash the UTF-8 bytes with SHA-256 and return lower-case hex.
    /// </remarks>
    public static string Compute(RelationalOperationSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("kind", spec.Kind);
            switch (spec.Kind)
            {
                case RelationalConstants.ApprovedQueryKind:
                    writer.WriteString("sql", spec.Sql);
                    writer.WriteStartArray("parameters");
                    foreach (var p in spec.Parameters)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("name", p.Name);
                        writer.WriteString("type", p.Type);
                        writer.WriteBoolean("required", p.Required);
                        WriteNumber(writer, "maxLength", p.MaxLength);
                        WriteNumber(writer, "precision", p.Precision);
                        WriteNumber(writer, "scale", p.Scale);
                        writer.WriteBoolean("sensitive", p.Sensitive);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    writer.WriteStartArray("columns");
                    foreach (var c in spec.Columns)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("name", c.Name);
                        writer.WriteString("sqlType", c.SqlType);
                        writer.WriteBoolean("sensitive", c.Sensitive);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    WriteNumber(writer, "limit", spec.Limit);
                    WriteNumber(writer, "timeoutSeconds", spec.TimeoutSeconds);
                    break;
                case RelationalConstants.ReadTableKind:
                    writer.WriteString("schema", spec.Schema);
                    writer.WriteString("object", spec.Object);
                    writer.WriteStartArray("keyColumns");
                    foreach (var k in spec.KeyColumns)
                    {
                        writer.WriteStringValue(k);
                    }

                    writer.WriteEndArray();
                    WriteNumber(writer, "limit", spec.Limit);
                    WriteNumber(writer, "timeoutSeconds", spec.TimeoutSeconds);
                    break;
            }

            writer.WriteEndObject();
        }

        return Convert.ToHexString(SHA256.HashData(stream.ToArray())).ToLowerInvariant();
    }

    /// <summary>Writes a nullable number as a number or null, so a missing value and zero differ.</summary>
    private static void WriteNumber(Utf8JsonWriter writer, string name, int? value)
    {
        if (value is { } v)
        {
            writer.WriteNumber(name, v);
        }
        else
        {
            writer.WriteNull(name);
        }
    }
}

/// <summary>One refusal of the key-keeps-its-meaning rule.</summary>
/// <param name="Key">The operation key.</param>
/// <param name="Code">Always OPERATION_KEY_REUSED.</param>
/// <param name="Reason">ContentChanged, ColumnSensitivityLowered; a removed key re-added with other content is ContentChanged. Fixed words, never content.</param>
public sealed record OperationKeyViolation(string Key, string Code, string Reason);

/// <summary>The readTable columns a candidate version adds under an unchanged key.</summary>
/// <param name="Key">The operation key.</param>
/// <param name="Columns">The added column names, in declared order.</param>
public sealed record OperationColumnAddition(string Key, IReadOnlyList<string> Columns);

/// <summary>The answer of the version check.</summary>
/// <param name="Violations">Refusals; empty means the candidate may be saved or approved.</param>
/// <param name="ColumnAdditions">Informational: readTable columns added per key, for the approver's view.</param>
public sealed record OperationVersionCheckResult(IReadOnlyList<OperationKeyViolation> Violations, IReadOnlyList<OperationColumnAddition> ColumnAdditions)
{
    /// <summary>True when there is no violation.</summary>
    public bool IsAllowed => Violations.Count == 0;
}

/// <summary>The pure rule of SE-B10: a key keeps its meaning across published versions.</summary>
public static class OperationVersionRules
{
    /// <summary>The violation code.</summary>
    public const string KeyReused = "OPERATION_KEY_REUSED";

    /// <summary>Reason: the fingerprint differs from the earlier published content of the key.</summary>
    public const string ContentChanged = "ContentChanged";

    /// <summary>Reason: a column that was sensitive under this key is declared not sensitive.</summary>
    public const string ColumnSensitivityLowered = "ColumnSensitivityLowered";

    /// <summary>Checks a candidate version against every previously published version.</summary>
    /// <param name="publishedVersions">The operations of every version that was ever published (PublishedAt set), oldest first.</param>
    /// <param name="candidate">The operations of the candidate version.</param>
    /// <returns>The violations and the readTable column additions.</returns>
    /// <remarks>
    /// Steps:
    /// 1. For each candidate operation find the occurrences of its key in the published versions; a key never published is free.
    /// 2. Compare the candidate fingerprint with the most recent published occurrence (a key removed in a later version and re-added is still compared with its last published content); a difference is OPERATION_KEY_REUSED.
    /// 3. For readTable only: a column that was sensitive in ANY published occurrence must not be declared not sensitive (violation); removal, retyping and addition are allowed.
    /// 4. Report the columns the candidate adds to a readTable compared with its last published occurrence.
    /// </remarks>
    public static OperationVersionCheckResult Check(IReadOnlyList<IReadOnlyList<RelationalOperationSpec>> publishedVersions, IReadOnlyList<RelationalOperationSpec> candidate)
    {
        ArgumentNullException.ThrowIfNull(publishedVersions);
        ArgumentNullException.ThrowIfNull(candidate);
        var violations = new List<OperationKeyViolation>();
        var additions = new List<OperationColumnAddition>();
        foreach (var operation in candidate)
        {
            var occurrences = publishedVersions.SelectMany(v => v).Where(o => string.Equals(o.Key, operation.Key, StringComparison.Ordinal)).ToList();
            if (occurrences.Count == 0)
            {
                continue;
            }

            var last = occurrences[^1];
            if (!string.Equals(OperationFingerprint.Compute(last), OperationFingerprint.Compute(operation), StringComparison.Ordinal))
            {
                violations.Add(new OperationKeyViolation(operation.Key, KeyReused, ContentChanged));
                continue;
            }

            if (operation.Kind != RelationalConstants.ReadTableKind)
            {
                continue;
            }

            var everSensitive = new HashSet<string>(occurrences.SelectMany(o => o.Columns).Where(c => c.Sensitive).Select(c => c.Name), StringComparer.Ordinal);
            if (operation.Columns.Any(c => !c.Sensitive && everSensitive.Contains(c.Name)))
            {
                violations.Add(new OperationKeyViolation(operation.Key, KeyReused, ColumnSensitivityLowered));
                continue;
            }

            var known = new HashSet<string>(last.Columns.Select(c => c.Name), StringComparer.Ordinal);
            var added = operation.Columns.Where(c => !known.Contains(c.Name)).Select(c => c.Name).ToList();
            if (added.Count > 0)
            {
                additions.Add(new OperationColumnAddition(operation.Key, added));
            }
        }

        return new OperationVersionCheckResult(violations, additions);
    }
}
