// File: ApprovalEvidence.cs
// build-project-connections-b, slice B3b: the PURE pieces the approval side of a relational connection is computed from (no database, no I/O, no secrets, no SQL text in any output that is
// logged or audited):
//   * WriteRightsRule        the owner's read-only rule (SE-B11, owner change 2026-11-27): which warning codes mean "this login can change data", how a Connection Test job and a query test result
//                            are read as a write-rights fact, which fact is the LATEST one, and when a fact blocks the approval of a new or changed query.
//   * DefinitionChanges      which approvedQuery keys a Draft version adds or removes against the newest Published one, and which other items it adds (the counts the approved audit record carries).
//   * QueryDeclarations      the SHA-256 of a query's canonical declarations (inputs in declared order with SE-B10's field order, plus the names of the sensitive columns), so the approver's
//                            "test-run" line can match a test to the exact declarations without keeping a copy of any value (SE-B17, display only, never a gate).
//   * the records the store hands the service for the approver's view (ApprovalViewFacts and friends).
// Nothing here decides access: the approval service and the SQL stores do, using these facts.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Wizard;

/// <summary>The newest known write-rights result for a revision's login.</summary>
/// <param name="Checked">True when the write-rights probe ran and answered; false when the result says it did not (the probe failed or was not run): the login is then unknown.</param>
/// <param name="LoginCanWrite">True when a warning code of <see cref="WriteRightsRule.CanWriteCodes"/> was reported (write, alter, execute or sysadmin).</param>
/// <param name="CheckedAt">When the job that produced it finished (UTC).</param>
/// <param name="Source">Test (a Connection Test job of the revision that tested the revision's CURRENT pair and destination) or QueryTest (a query test job on the Active revision, same login and server).</param>
public sealed record WriteRightsFact(bool Checked, bool LoginCanWrite, DateTime CheckedAt, string Source);

/// <summary>The owner's read-only login rule as pure functions.</summary>
public static class WriteRightsRule
{
    /// <summary>The refusal code of an approval that adds or changes a query while the login can write or was never checked.</summary>
    public const string RefusalCode = "WRITABLE_LOGIN_NOT_ALLOWED";

    /// <summary>The fixed sentence the approver reads (the owner's wording, 2026-11-27).</summary>
    public const string RefusalMessage = "This connection's login can change data. Ask your DBA for a read-only login, then check the login again.";

    /// <summary>The marker the Runner writes into a Test's warning codes when the connection answered but the write-rights probe did not: the login's rights are unknown, so it never counts as checked.</summary>
    public const string UnknownCode = "LOGIN_RIGHTS_UNKNOWN";

    /// <summary>The warning codes that mean the login can change data or objects (the same set the Runner's query test treats as "can write": EXECUTE can write through procedures).</summary>
    public static readonly IReadOnlyList<string> CanWriteCodes = new[] { "LOGIN_CAN_WRITE", "LOGIN_CAN_ALTER", "LOGIN_CAN_EXECUTE", "LOGIN_IS_SYSADMIN" };

    /// <summary>True when any code is one of <see cref="CanWriteCodes"/>.</summary>
    /// <param name="codes">Warning codes.</param>
    /// <returns>Whether the login can change data.</returns>
    public static bool CanWrite(IEnumerable<string> codes) => codes.Any(c => CanWriteCodes.Contains(c, StringComparer.Ordinal));

    /// <summary>Reads a Completed Connection Test job as a write-rights fact.</summary>
    /// <param name="completedAt">When the job finished.</param>
    /// <param name="warningCodes">The job's comma list of warning codes, or null for none.</param>
    /// <returns>The fact: checked unless the list carries <see cref="UnknownCode"/>.</returns>
    /// <remarks>Steps: split the list on commas; the unknown marker makes the fact unchecked; otherwise it is checked and can-write follows the codes.</remarks>
    public static WriteRightsFact FromTestJob(DateTime completedAt, string? warningCodes)
    {
        var codes = string.IsNullOrWhiteSpace(warningCodes) ? Array.Empty<string>() : warningCodes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var known = !codes.Contains(UnknownCode, StringComparer.Ordinal);
        return new WriteRightsFact(known, known && CanWrite(codes), completedAt, "Test");
    }

    /// <summary>Reads a query test's result document as a write-rights fact.</summary>
    /// <param name="completedAt">When the job finished.</param>
    /// <param name="resultJson">The stored result document (version 1).</param>
    /// <returns>The fact, or null when the document has no writeRights object or cannot be read.</returns>
    /// <remarks>Steps: parse; read writeRights.checked and warnings; can-write is the stored flag OR any warning in the can-write set (never trust a "false" flag over a warning).</remarks>
    public static WriteRightsFact? FromQueryTestResult(DateTime completedAt, string resultJson)
    {
        try
        {
            using var document = JsonDocument.Parse(resultJson);
            if (!document.RootElement.TryGetProperty("writeRights", out var rights) || rights.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var isChecked = rights.TryGetProperty("checked", out var c) && c.ValueKind == JsonValueKind.True;
            var flag = rights.TryGetProperty("loginCanWrite", out var f) && f.ValueKind == JsonValueKind.True;
            var warnings = rights.TryGetProperty("warnings", out var w) && w.ValueKind == JsonValueKind.Array
                ? w.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList()
                : new List<string>();
            return new WriteRightsFact(isChecked, isChecked && (flag || CanWrite(warnings)), completedAt, "QueryTest");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Picks the LATEST fact: the one whose job finished last (ties go to the first listed, which the store lists Test jobs before query tests).</summary>
    /// <param name="facts">The candidates (nulls are skipped).</param>
    /// <returns>The newest, or null when there is none.</returns>
    public static WriteRightsFact? Newest(IEnumerable<WriteRightsFact?> facts) =>
        facts.Where(f => f is not null).Select(f => f!).OrderByDescending(f => f.CheckedAt).FirstOrDefault();

    /// <summary>True when the fact refuses the approval of a new or changed query: no result, an unchecked one, or one that reports the login can change data.</summary>
    /// <param name="fact">The newest fact, or null.</param>
    /// <returns>Whether the approval is refused.</returns>
    public static bool Blocks(WriteRightsFact? fact) => fact is null || !fact.Checked || fact.LoginCanWrite;

    /// <summary>The digest of the credential pair and destination of a revision, in the form a Connection Test records (SE-B11).</summary>
    /// <param name="revision">The revision (credential target type and scope name).</param>
    /// <param name="details">The revision's relational details (server, port, database).</param>
    /// <returns>The same value <see cref="WriteRightsTarget.Hash"/> gives the Runner for the target it tested.</returns>
    public static string TargetHash(ConnectionRevisionRecord revision, RelationalDetailsRecord details)
    {
        ArgumentNullException.ThrowIfNull(revision);
        ArgumentNullException.ThrowIfNull(details);
        return WriteRightsTarget.Hash(revision.CredentialTargetType, revision.CredentialScopeName, details.Server, details.Port, details.Database);
    }

    /// <summary>True when the revision uses another credential pair or server, port or database than the Active revision (fail-closed: no Active revision or no Active details counts as changed).</summary>
    /// <param name="bundle">The submission bundle.</param>
    /// <returns>Whether the login or destination changes with this approval.</returns>
    /// <remarks>Steps: no relational details on the revision is not a relational login change (false); no Active revision or details is a change; otherwise compare the two target digests.</remarks>
    public static bool TargetChanged(SubmissionBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (bundle.RelationalDetails is null)
        {
            return false;
        }

        if (bundle.ActiveRevision is null || bundle.ActiveRelationalDetails is null)
        {
            return true;
        }

        return !string.Equals(TargetHash(bundle.Revision, bundle.RelationalDetails), TargetHash(bundle.ActiveRevision, bundle.ActiveRelationalDetails), StringComparison.Ordinal);
    }

    /// <summary>True when the definition this approval activates (the Draft version, else the Published one) contains at least one approvedQuery operation.</summary>
    /// <param name="bundle">The submission bundle.</param>
    /// <returns>Whether any query would run through the activated login.</returns>
    public static bool HasQueries(SubmissionBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        var operations = OperationKeyGuard.ParseOperations((bundle.DraftVersion ?? bundle.PublishedVersion)?.ManifestJson);
        return operations is not null && operations.Any(o => o.Kind == RelationalConstants.ApprovedQueryKind);
    }

    /// <summary>The owner's read-only rule as ONE decision, used by the in-transaction check and the approver's view alike.</summary>
    /// <param name="bundle">The submission bundle (carrying the bound write-rights evidence).</param>
    /// <param name="changes">What the Draft version adds and removes.</param>
    /// <returns>True when the approval is refused with <see cref="RefusalCode"/>.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The rule applies when the Draft adds or changes a query, OR when the resulting definition has queries and the revision changes the credential pair or server/port/database against the Active revision
    ///    (a swap to a writable login with unchanged queries is blocked too, fail-closed).
    /// 2. When it applies, the approval is refused unless the bound evidence says the login was checked and cannot write.
    /// </remarks>
    public static bool Refuses(SubmissionBundle bundle, DefinitionChangeSet changes)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(changes);
        var applies = changes.ChangesQueries || (HasQueries(bundle) && TargetChanged(bundle));
        return applies && Blocks(bundle.WriteRights);
    }
}

/// <summary>What a Draft definition version adds and removes against the newest Published one.</summary>
/// <param name="QueriesAdded">Keys of approvedQuery operations that are new (or carry other content than the published one, which the key rule refuses anyway).</param>
/// <param name="QueriesRemoved">Keys of approvedQuery operations the Published version has and the Draft lacks.</param>
/// <param name="ItemsAdded">How many readTable or describeSchema operations are new.</param>
/// <param name="RemovedKeys">Keys of every kind the Draft removes.</param>
/// <param name="ColumnAdditionKeys">Keys of readTable operations that gain columns under an unchanged key (the one accepted widening).</param>
public sealed record DefinitionChangeSet(
    IReadOnlyList<string> QueriesAdded, IReadOnlyList<string> QueriesRemoved, int ItemsAdded, IReadOnlyList<string> RemovedKeys, IReadOnlyList<string> ColumnAdditionKeys)
{
    /// <summary>True when the Draft adds or changes a query (the owner's rule applies).</summary>
    public bool ChangesQueries => QueriesAdded.Count > 0;

    /// <summary>No changes.</summary>
    public static DefinitionChangeSet None { get; } = new(Array.Empty<string>(), Array.Empty<string>(), 0, Array.Empty<string>(), Array.Empty<string>());
}

/// <summary>Computes <see cref="DefinitionChangeSet"/> from a bundle.</summary>
public static class DefinitionChanges
{
    /// <summary>Compares the Draft version's operations with the newest Published version's.</summary>
    /// <param name="bundle">The submission bundle.</param>
    /// <returns>The change set (none for a manifest that is not a Relational manifest, or a bundle without a Draft version).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse both manifests with the shared Relational parser (a manifest that does not parse, or is not Relational, yields no change set).
    /// 2. For each Draft operation: a key the Published version lacks is added (a query, or another item); a query key present with another fingerprint counts as an added query.
    /// 3. Each Published key the Draft lacks is removed (queries are listed apart).
    /// 4. readTable operations with the same fingerprint that gain column names are listed as column additions.
    /// </remarks>
    public static DefinitionChangeSet Compute(SubmissionBundle bundle)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        if (bundle.DraftVersion is null)
        {
            return DefinitionChangeSet.None;
        }

        var after = OperationKeyGuard.ParseOperations(bundle.DraftVersion.ManifestJson);
        if (after is null)
        {
            return DefinitionChangeSet.None;
        }

        var before = OperationKeyGuard.ParseOperations(bundle.PublishedVersion?.ManifestJson) ?? Array.Empty<RelationalOperationSpec>();
        var beforeByKey = before.ToDictionary(o => o.Key, StringComparer.Ordinal);
        var queriesAdded = new List<string>();
        var itemsAdded = 0;
        var columnAdditions = new List<string>();
        foreach (var op in after)
        {
            var isQuery = op.Kind == RelationalConstants.ApprovedQueryKind;
            if (!beforeByKey.TryGetValue(op.Key, out var old))
            {
                if (isQuery)
                {
                    queriesAdded.Add(op.Key);
                }
                else
                {
                    itemsAdded++;
                }

                continue;
            }

            if (isQuery && !string.Equals(OperationFingerprint.Compute(old), OperationFingerprint.Compute(op), StringComparison.Ordinal))
            {
                queriesAdded.Add(op.Key);
            }
            else if (op.Kind == RelationalConstants.ReadTableKind && op.Columns.Select(c => c.Name).Except(old.Columns.Select(c => c.Name), StringComparer.Ordinal).Any())
            {
                columnAdditions.Add(op.Key);
            }
        }

        var afterKeys = new HashSet<string>(after.Select(o => o.Key), StringComparer.Ordinal);
        var removed = before.Where(o => !afterKeys.Contains(o.Key)).ToList();
        return new DefinitionChangeSet(
            queriesAdded, removed.Where(o => o.Kind == RelationalConstants.ApprovedQueryKind).Select(o => o.Key).ToList(), itemsAdded, removed.Select(o => o.Key).ToList(), columnAdditions);
    }
}

/// <summary>Hashes a query's declarations so a query test can be matched to them (SE-B17).</summary>
public static class QueryDeclarations
{
    /// <summary>Hashes the declarations of a parsed approvedQuery.</summary>
    /// <param name="spec">The parsed operation.</param>
    /// <returns>Lower-case hex SHA-256 of the canonical JSON: inputs in declared order (name, type, required, maxLength, precision, scale, sensitive) then the sorted names of the sensitive columns.</returns>
    public static string Hash(RelationalOperationSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        return Write(
            spec.Parameters.Select(p => new DeclaredInput(p.Name, p.Type, p.Required, p.MaxLength, p.Precision, p.Scale, p.Sensitive)).ToList(),
            spec.Columns.Where(c => c.Sensitive).Select(c => c.Name));
    }

    /// <summary>Hashes the declarations a query test retained in its payload (ParametersJson).</summary>
    /// <param name="parametersJson">The retained document: <c>{ "parameters": [...], "columns": [{ "name", "sensitive": true }] }</c>.</param>
    /// <returns>The same hash <see cref="Hash(RelationalOperationSpec)"/> gives for equal declarations, or null when the document cannot be read.</returns>
    /// <remarks>Steps: read each parameter with the same defaults the test request wrote (required false, optional numbers, sensitive false) and the sensitive column names; hash them in the canonical form.</remarks>
    public static string? HashPayload(string parametersJson)
    {
        try
        {
            using var document = JsonDocument.Parse(parametersJson);
            var root = document.RootElement;
            var inputs = new List<DeclaredInput>();
            if (root.TryGetProperty("parameters", out var parameters) && parameters.ValueKind == JsonValueKind.Array)
            {
                foreach (var p in parameters.EnumerateArray())
                {
                    inputs.Add(new DeclaredInput(
                        Text(p, "name") ?? string.Empty, Text(p, "type") ?? "string", Flag(p, "required"), Number(p, "maxLength"), Number(p, "precision"), Number(p, "scale"), Flag(p, "sensitive")));
                }
            }

            var sensitive = new List<string>();
            if (root.TryGetProperty("columns", out var columns) && columns.ValueKind == JsonValueKind.Array)
            {
                sensitive.AddRange(columns.EnumerateArray().Where(c => Flag(c, "sensitive")).Select(c => Text(c, "name") ?? string.Empty));
            }

            return Write(inputs, sensitive);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Lower-case hex SHA-256 of a text, UTF-8 (the form QueryTextSha256 is stored in).</summary>
    /// <param name="text">The text.</param>
    /// <returns>64 hex characters.</returns>
    public static string Sha256Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>One declared input of a query in the canonical form that is hashed.</summary>
    /// <param name="Name">The input name.</param>
    /// <param name="Type">The declared type.</param>
    /// <param name="Required">Whether the input is required.</param>
    /// <param name="MaxLength">The maximum length, or null.</param>
    /// <param name="Precision">The numeric precision, or null.</param>
    /// <param name="Scale">The numeric scale, or null.</param>
    /// <param name="Sensitive">Whether the input is marked sensitive.</param>
    private sealed record DeclaredInput(string Name, string Type, bool Required, int? MaxLength, int? Precision, int? Scale, bool Sensitive);

    /// <summary>Writes the canonical JSON of the declarations and hashes it.</summary>
    /// <param name="inputs">The inputs in declared order.</param>
    /// <param name="sensitiveColumns">The names of the sensitive columns (sorted ordinally here).</param>
    /// <returns>Lower-case hex SHA-256 of the canonical JSON.</returns>
    /// <remarks>Steps: write the parameters array (name, type, required, optional numbers, sensitive) in order, then the sorted sensitive column names; hash the UTF-8 bytes.</remarks>
    private static string Write(IReadOnlyList<DeclaredInput> inputs, IEnumerable<string> sensitiveColumns)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("parameters");
            foreach (var p in inputs)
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
            writer.WriteStartArray("sensitiveColumns");
            foreach (var name in sensitiveColumns.OrderBy(n => n, StringComparer.Ordinal))
            {
                writer.WriteStringValue(name);
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Convert.ToHexString(SHA256.HashData(stream.ToArray())).ToLowerInvariant();
    }

    /// <summary>Writes a number property, or null when the value is missing.</summary>
    /// <param name="writer">The JSON writer.</param>
    /// <param name="name">The property name.</param>
    /// <param name="value">The value, or null.</param>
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

    /// <summary>Reads a string property, or null when absent or not a string.</summary>
    /// <param name="element">The object.</param>
    /// <param name="name">The property name.</param>
    /// <returns>The text, or null.</returns>
    private static string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Reads a boolean property; absent or not true is false.</summary>
    /// <param name="element">The object.</param>
    /// <param name="name">The property name.</param>
    /// <returns>Whether the property is the JSON value true.</returns>
    private static bool Flag(JsonElement element, string name) => element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>Reads an integer property, or null when absent or not an int.</summary>
    /// <param name="element">The object.</param>
    /// <param name="name">The property name.</param>
    /// <returns>The number, or null.</returns>
    private static int? Number(JsonElement element, string name) => element.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : null;
}

/// <summary>One query test that finished OK on the connection, as the approver's "test-run" line needs it.</summary>
/// <param name="QueryTextSha256">The hash of the exact text that was run.</param>
/// <param name="DeclarationsSha256">The hash of the declarations the test was run with, or null when they could not be read.</param>
/// <param name="CompletedAt">When it finished (UTC).</param>
public sealed record QueryTestEvidence(string QueryTextSha256, string? DeclarationsSha256, DateTime CompletedAt);

/// <summary>A tool pinned to a version that holds a key the submission removes (SE-B18): it keeps running.</summary>
/// <param name="Name">The tool's name.</param>
/// <param name="Version">The tool version number it pins.</param>
public sealed record PinnedToolRef(string Name, int Version);

/// <summary>The extra facts the approver's view needs beyond the bundle (read together by the store).</summary>
/// <param name="QueryTests">Query tests that finished OK on this connection, newest first (at most 500).</param>
/// <param name="LinkCounts">For each asked key, how many live links (Pending or Approved revision, Selected, listing the key) there are.</param>
/// <param name="PinnedTools">For each removed key, the published tools pinned to it (name and version).</param>
public sealed record ApprovalViewFacts(
    IReadOnlyList<QueryTestEvidence> QueryTests, IReadOnlyDictionary<string, int> LinkCounts, IReadOnlyDictionary<string, IReadOnlyList<PinnedToolRef>> PinnedTools)
{
    /// <summary>No facts.</summary>
    public static ApprovalViewFacts Empty { get; } = new(Array.Empty<QueryTestEvidence>(), new Dictionary<string, int>(), new Dictionary<string, IReadOnlyList<PinnedToolRef>>());
}
