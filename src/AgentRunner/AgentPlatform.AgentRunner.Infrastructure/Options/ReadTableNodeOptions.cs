// File: ReadTableNodeOptions.cs
// Strongly-typed view over a "file.read_table" GraphNode's Properties bag (build-tabular-file-reading D1). Property names are exactly the ones the Runner reads:
//   ArtifactId (required, bindable, role input), Format, Sheet, HeaderRow, Delimiter, Encoding, ColumnTypes, DecimalSeparator, DateFormat, Columns, MaxRows, IfMoreRows, OnBadRow, SkipEmptyRows.
// ArtifactId is parsed STRICTLY here (SE-T18): trimmed, an optional "artifact:" prefix, GUID format D, not empty; anything else is a failed parse, which the executor answers with the same
// FILE_NOT_FOUND as every unreachable artifact. The table options are parsed by TableReadOptionsParser (TabularFiles.Domain); plain messages for a bad value come back as a Validation failure.
// The tenant, run and project are never read from the properties.

using AgentPlatform.TabularFiles.Domain;

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>The configuration of one file.read_table node.</summary>
public sealed class ReadTableNodeOptions
{
    /// <summary>The prefix an artifact reference may carry.</summary>
    public const string ArtifactPrefix = "artifact:";

    /// <summary>The artifact to read, or null when the ArtifactId property did not parse strictly.</summary>
    public Guid? ArtifactId { get; init; }

    /// <summary>The table options, best effort (defaults for what failed to parse).</summary>
    public TableReadOptions Table { get; init; } = new();

    /// <summary>The plain messages of a bad table option; empty when valid.</summary>
    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();

    /// <summary>
    /// Reads the options from a node's properties.
    /// </summary>
    /// <param name="properties">The node's (already binding-resolved) properties.</param>
    /// <returns>The options; <see cref="ArtifactId"/> is null for a value that is not one GUID.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse ArtifactId strictly through <see cref="TryParseArtifactId"/>.
    /// 2. Parse the table options with TableReadOptionsParser over the same bag (ArtifactId is not one of its keys).
    /// </remarks>
    public static ReadTableNodeOptions FromProperties(IReadOnlyDictionary<string, string> properties)
    {
        ArgumentNullException.ThrowIfNull(properties);
        Guid? artifactId = properties.TryGetValue("ArtifactId", out var text) && TryParseArtifactId(text, out var parsed) ? parsed : null;
        var bag = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in properties)
        {
            bag[key] = value;
        }

        var result = TableReadOptionsParser.Parse(bag);
        return new ReadTableNodeOptions { ArtifactId = artifactId, Table = result.Options, Errors = result.Errors };
    }

    /// <summary>Parses an artifact id strictly.</summary>
    /// <param name="text">The resolved ArtifactId text.</param>
    /// <param name="artifactId">The id when valid.</param>
    /// <returns>True for one GUID in format D (optionally prefixed with "artifact:"), trimmed, not empty.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Trim; strip one "artifact:" prefix (case-insensitive) and trim again.
    /// 2. Require GUID format D exactly (36 characters, no braces or other forms) and a non-empty GUID.
    /// </remarks>
    public static bool TryParseArtifactId(string? text, out Guid artifactId)
    {
        artifactId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var value = text.Trim();
        if (value.StartsWith(ArtifactPrefix, StringComparison.OrdinalIgnoreCase))
        {
            value = value[ArtifactPrefix.Length..].Trim();
        }

        return value.Length == 36 && Guid.TryParseExact(value, "D", out artifactId) && artifactId != Guid.Empty;
    }
}
