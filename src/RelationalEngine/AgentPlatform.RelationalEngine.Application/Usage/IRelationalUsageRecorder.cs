// File: IRelationalUsageRecorder.cs
// The local usage and audit seam of the Relational engine (owner scope item 2; threat model R47, R48, section 10, E7) until the shared IAuditWriter
// (build-platform-audit) exists. The record has NO field that could hold a value: no parameter value (sensitive or not, E7), no result value or
// sample, no SQL text, no connection string, no login, no resolved address, no driver message, no object or column name. It carries ids, the
// operation key and kind, counts, bytes, duration and a code. The runtime writes the record AFTER the read completes and BEFORE it hands the result
// back (R47): if recording throws, the result is withheld with USAGE_RECORD_FAILED.

namespace AgentPlatform.RelationalEngine.Application.Usage;

/// <summary>The audit actions of the engine (threat model section 10); also the structured-log event names.</summary>
public static class RelationalAuditActions
{
    /// <summary>A query, read-table or describe-schema call completed.</summary>
    public const string QueryExecuted = "relational.query.executed";

    /// <summary>A call was refused before any customer-database command.</summary>
    public const string QueryRefused = "relational.query.refused";

    /// <summary>A call failed after connecting.</summary>
    public const string QueryFailed = "relational.query.failed";

    /// <summary>A test-connection job finished.</summary>
    public const string ConnectionTested = "relational.connection.tested";

    /// <summary>An introspection job finished.</summary>
    public const string IntrospectionCompleted = "relational.introspection.completed";

    /// <summary>A login source refused.</summary>
    public const string LoginRefused = "relational.login.refused";

    /// <summary>The target policy refused a server or address, the target was one of the platform's own databases (S1), or a login was bound to another server (W32).</summary>
    public const string TargetRefused = "relational.target.refused";

    /// <summary>SE-B09: a query test job finished (any outcome). REQUIRED and written BEFORE the result is stored.</summary>
    public const string QueryTested = "relational.query.tested";

    /// <summary>build-project-connections-b L2: a link login check job finished (any outcome). REQUIRED and written BEFORE the job is completed (so no evidence hash is stored without a record).</summary>
    public const string LinkLoginChecked = "relational.link-login.checked";

    /// <summary>Gets whether a failure code is a target refusal that belongs under <see cref="TargetRefused"/> in the audit trail (S1, W32).</summary>
    /// <param name="code">A code from RelationalErrorCodes.</param>
    /// <returns>True for TARGET_IS_PLATFORM, PLATFORM_IDENTITY_UNAVAILABLE, PLATFORM_IDENTITY_CHECK_FAILED and LOGIN_HOST_MISMATCH.</returns>
    public static bool IsTargetRefusalCode(string code) =>
        code is Domain.RelationalErrorCodes.TargetIsPlatform or Domain.RelationalErrorCodes.PlatformIdentityUnavailable
            or Domain.RelationalErrorCodes.PlatformIdentityCheckFailed or Domain.RelationalErrorCodes.LoginHostMismatch;
}

/// <summary>One usage or audit record. Ids, counts and codes only; see the file header for what it never holds.</summary>
/// <param name="Action">One of <see cref="RelationalAuditActions"/>.</param>
/// <param name="TenantId">The run's tenant.</param>
/// <param name="ProjectId">The run's project, or null.</param>
/// <param name="RunId">The run, or null for a job.</param>
/// <param name="NodeKey">The graph node, or null.</param>
/// <param name="ActivityAttempt">The activity attempt number when known, or null.</param>
/// <param name="UserId">The run initiator (a user), or null for a trigger-started run or a service principal.</param>
/// <param name="DefinitionVersionId">The connector definition version (it identifies the SQL text), or null.</param>
/// <param name="OperationKey">The manifest operation key.</param>
/// <param name="OperationKind">approvedQuery, readTable or describeSchema.</param>
/// <param name="ToolVersionId">The pinned tool version, or null.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The connection revision.</param>
/// <param name="RowCount">Rows returned, or null when none were read.</param>
/// <param name="Truncated">True when the result was truncated.</param>
/// <param name="TruncatedBy">"rows" or "bytes", or null.</param>
/// <param name="Bytes">Bytes read, or null.</param>
/// <param name="DurationMs">Elapsed milliseconds.</param>
/// <param name="ArtifactId">The artifact holding a large result, or null.</param>
/// <param name="Outcome">OK, or the stable code of a refusal or failure.</param>
/// <param name="JobId">SE-B09: the relational job (a query test), or null. An id, never a value.</param>
/// <param name="QueryTextSha256">SE-B09: the SHA-256 digest of a tested query's text (the forensic pointer to the retained payload), or null. A <see cref="QueryTextDigest"/> can only hold 64 lower-case hex characters, so it can never carry the text or a value.</param>
/// <param name="ColumnCount">SE-B09: columns a query test returned, or null.</param>
/// <param name="LoginCanWrite">SE-B09/SE-B11: whether the write-right probe of a query test or link login check reported write rights; null when not probed.</param>
/// <param name="LinkId">build-project-connections-b L2: the project link whose login a link login check examined, or null. An id, never a value.</param>
/// <param name="LinkRevisionId">build-project-connections-b L2: the link revision whose frozen login was examined, or null. An id, never a value.</param>
/// <param name="Capability">build-capabilities-17b: the capability key (sql) of a capability action, or null for a tool call. A key, never a value.</param>
public sealed record RelationalUsageRecord(
    string Action, Guid TenantId, Guid? ProjectId, Guid? RunId, string? NodeKey, int? ActivityAttempt, Guid? UserId, Guid? DefinitionVersionId, string? OperationKey,
    string? OperationKind, Guid? ToolVersionId, Guid ConnectionId, Guid? RevisionId, int? RowCount, bool Truncated, string? TruncatedBy, long? Bytes, long DurationMs, Guid? ArtifactId, string Outcome,
    Guid? JobId = null, QueryTextDigest? QueryTextSha256 = null, int? ColumnCount = null, bool? LoginCanWrite = null, Guid? LinkId = null, Guid? LinkRevisionId = null, string? Capability = null);

/// <summary>A SHA-256 digest as 64 lower-case hex characters, and nothing else (SE-B09): the only way to put a query-text reference into a usage record, so the record still cannot carry a value or SQL.</summary>
public readonly record struct QueryTextDigest
{
    private QueryTextDigest(string hex) => Hex = hex;

    /// <summary>The 64 lower-case hex characters (empty for the default value).</summary>
    public string Hex { get; } = string.Empty;

    /// <summary>Computes the digest of a text (UTF-8).</summary>
    /// <param name="text">The text; only its digest is kept.</param>
    /// <returns>The digest.</returns>
    public static QueryTextDigest OfText(string text) => new(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant());

    /// <summary>Reads a digest from text.</summary>
    /// <param name="hex">Candidate text.</param>
    /// <param name="digest">The digest when the text is exactly 64 lower-case hex characters.</param>
    /// <returns>True when it was.</returns>
    public static bool TryParse(string? hex, out QueryTextDigest digest)
    {
        if (hex is { Length: 64 } && hex.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            digest = new QueryTextDigest(hex);
            return true;
        }

        digest = default;
        return false;
    }

    /// <summary>Returns the hex text.</summary>
    /// <returns>The digest.</returns>
    public override string ToString() => Hex;
}

/// <summary>Records usage and audit events of the engine.</summary>
public interface IRelationalUsageRecorder
{
    /// <summary>Writes one record durably enough that a crash after the call cannot lose it unrecorded.</summary>
    /// <param name="record">The record.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when the record is written; it throws when it cannot be, and the caller then withholds the result (R47).</returns>
    Task RecordAsync(RelationalUsageRecord record, CancellationToken cancellationToken);
}
