// File: IntrospectionProposalBuilder.cs
// Turns introspected METADATA into a proposal of read operations for a DRAFT definition version (threat model R18, R43, R44; owner scope item 2).
// Everything database-controlled is treated as untrusted text: identifiers are cut to 128 characters and have control, bidi and zero-width characters
// replaced by '?'; operation keys are DERIVED to ^[a-z][a-z0-9_]{0,63}$ (other characters become '_', collisions get a numeric suffix); descriptions come from
// a FIXED template ("Read rows from [schema].[object]"), never from database text such as extended-property comments. Only the R16 readable column types
// are proposed. The proposal is a manifest TEXT for the Platform API to turn into a Draft as the requesting user; nothing here publishes or activates.

using System.Text;
using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Discovery;

/// <summary>A proposal built from introspection.</summary>
/// <param name="ManifestJson">A Relational manifest with one readTable operation per object; a draft for review.</param>
/// <param name="ObjectCount">Objects proposed.</param>
/// <param name="ColumnCount">Columns proposed.</param>
/// <param name="Truncated">True when a bound (adapter or proposal size) cut the proposal.</param>
public sealed record IntrospectionProposal(string ManifestJson, int ObjectCount, int ColumnCount, bool Truncated);

/// <summary>Builds proposals and sanitises identifiers.</summary>
public static class IntrospectionProposalBuilder
{
    /// <summary>Cuts an identifier to 128 characters and replaces control, bidi and zero-width characters with '?'.</summary>
    /// <param name="identifier">Untrusted text.</param>
    /// <returns>The sanitised identifier (possibly empty).</returns>
    public static string SanitizeIdentifier(string? identifier)
    {
        if (string.IsNullOrEmpty(identifier))
        {
            return string.Empty;
        }

        var cut = identifier.Length <= RelationalLimits.MaxIdentifierLength ? identifier : identifier[..RelationalLimits.MaxIdentifierLength];
        var builder = new StringBuilder(cut.Length);
        foreach (var c in cut)
        {
            var bad = char.IsControl(c) || (c >= '‪' && c <= '‮') || (c >= '⁦' && c <= '⁩') || (c >= '​' && c <= '‍') || c == '⁠' || c == '﻿';
            builder.Append(bad ? '?' : c);
        }

        return builder.ToString();
    }

    /// <summary>Derives an operation key from an object name.</summary>
    /// <param name="objectName">Untrusted object name.</param>
    /// <param name="taken">Keys already used; the result is added to it.</param>
    /// <returns>A key matching ^[a-z][a-z0-9_]{0,63}$, unique among the taken keys.</returns>
    public static string DeriveKey(string objectName, ISet<string> taken)
    {
        var builder = new StringBuilder("read_");
        foreach (var c in objectName.ToLowerInvariant())
        {
            builder.Append(c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '_');
        }

        var baseKey = builder.Length > 60 ? builder.ToString(0, 60) : builder.ToString();
        var key = baseKey;
        for (var n = 2; !taken.Add(key); n++)
        {
            key = $"{baseKey}_{n}";
        }

        return key;
    }

    /// <summary>Builds the proposal.</summary>
    /// <param name="introspection">A successful introspection result.</param>
    /// <param name="maxBytes">The proposal size bound (2 MiB).</param>
    /// <returns>The proposal; it stops adding objects when the text would exceed the bound and then reports Truncated.</returns>
    /// <remarks>
    /// Steps:
    /// 1. For each object keep only readable column types; skip objects with none.
    /// 2. Derive a unique key, sanitise identifiers, add a readTable operation with the key columns, using the fixed description.
    /// 3. Stop before the serialised text exceeds the bound.
    /// </remarks>
    public static IntrospectionProposal Build(IntrospectionResult introspection, int maxBytes)
    {
        ArgumentNullException.ThrowIfNull(introspection);
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var operations = new List<string>();
        var size = 600;
        var columns = 0;
        var truncated = introspection.Truncated;
        foreach (var obj in introspection.Objects)
        {
            var readable = obj.Columns.Where(c => RelationalManifestParser.ReadableSqlTypes.Contains(c.SqlType.ToLowerInvariant())).ToList();
            if (readable.Count == 0)
            {
                continue;
            }

            // S2 (W36): the shared rule keeps system objects, padded and non-ASCII names out of every proposal, so the manifest parser never has to refuse what the builder proposed.
            if (SystemObjectRule.IsSystemObject(obj.Schema, obj.Name))
            {
                continue;
            }

            var schema = SanitizeIdentifier(obj.Schema);
            var name = SanitizeIdentifier(obj.Name);
            var key = DeriveKey(name, taken);
            var operation = OperationJson(key, schema, name, readable, obj.EffectiveKind);
            var bytes = Encoding.UTF8.GetByteCount(operation) + 1;
            if (size + bytes > maxBytes)
            {
                taken.Remove(key);
                truncated = true;
                break;
            }

            size += bytes;
            columns += readable.Count;
            operations.Add(operation);
        }

        var manifest = "{\"manifestVersion\":1,\"engine\":\"" + RelationalConstants.EngineType + "\",\"provider\":\"" + RelationalConstants.SqlServerProvider
            + "\",\"version\":\"0.1.0\",\"display\":{\"name\":\"Introspected database\",\"description\":\"Read operations proposed from database metadata; review before publishing.\",\"iconKey\":\"database\"},\"operations\":["
            + string.Join(',', operations) + "]}";
        return new IntrospectionProposal(manifest, operations.Count, columns, truncated);
    }

    /// <summary>Serialises one readTable operation.</summary>
    private static string OperationJson(string key, string schema, string name, IReadOnlyList<IntrospectedColumn> columns, string objectKind)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("key", key);
            writer.WriteString("displayName", "Read " + (name.Length > 150 ? name[..150] : name));
            writer.WriteString("description", $"Read rows from [{schema}].[{name}]");
            writer.WriteString("sideEffect", "Read");
            writer.WriteString("kind", RelationalConstants.ReadTableKind);
            writer.WriteString("objectKind", objectKind);
            writer.WritePropertyName("object");
            writer.WriteStartObject();
            writer.WriteString("schema", schema);
            writer.WriteString("name", name);
            writer.WriteEndObject();
            writer.WritePropertyName("columns");
            writer.WriteStartArray();
            foreach (var column in columns)
            {
                writer.WriteStartObject();
                writer.WriteString("name", SanitizeIdentifier(column.Name));
                writer.WriteString("type", column.SqlType.ToLowerInvariant());
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            var keys = columns.Where(c => c.IsKey).Select(c => SanitizeIdentifier(c.Name)).ToList();
            if (keys.Count > 0)
            {
                writer.WritePropertyName("keyColumns");
                writer.WriteStartArray();
                foreach (var k in keys)
                {
                    writer.WriteStringValue(k);
                }

                writer.WriteEndArray();
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }
}
