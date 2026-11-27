// File: QueryTestService.cs
// The Platform API's side of a QUERY TEST (build-project-connections-b D4; security amendments SE-B01, SE-B03, SE-B04, SE-B07, SE-B09, SE-B16; slice B3a). A maker test-runs ONE approvedQuery
// SELECT; the RUNNER does the work in the execution zone. This service never connects to a customer database and never receives a login. It does exactly two things:
//   * REQUEST: validate the query with the same Relational manifest parser and read-only statement validator the Runner uses (400 QUERY_INVALID, Denied audit, no job), refuse a connection that
//     is archived, not owned or never approved (409), write the REQUIRED connectors.query.test-requested record BEFORE the job exists (no row, no job: 503), then insert the job row on the
//     connection's current ACTIVE revision (never a Draft: SE-B01) and its payload row in ONE transaction, under the per-hour limits counted from the job table (SE-B03).
//   * READ: only the requester, in the same tenant, on the same connection, still holding connectors.manage; rows are returned only while now < ResultPurgeAfter even if the purge has not run
//     (SE-B04); anything else is the same 404.
// The audit record and the log carry ids, the SHA-256 of the text and COUNTS only: never the SQL text, a sample value or a row.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentCatalog.Application.Connectors.Data;

/// <summary>The body of POST query-tests.</summary>
/// <param name="Sql">The query text (at most 8,000 characters).</param>
/// <param name="Parameters">The declared inputs.</param>
/// <param name="SampleValues">The test values by input name (scalars only; at most 4,000 characters in all). They live in the payload row only until the Runner claims the job.</param>
/// <param name="Columns">Result columns the maker marked sensitive (name and flag); optional.</param>
public sealed record QueryTestRequest(
    string? Sql, IReadOnlyList<QueryParameterInput>? Parameters, IReadOnlyDictionary<string, JsonElement>? SampleValues, IReadOnlyList<QueryColumnInput>? Columns = null);

/// <summary>The answer of POST query-tests: <c>{ jobId }</c>.</summary>
/// <param name="JobId">The Pending job.</param>
public sealed record QueryTestAccepted(Guid JobId);

/// <summary>One column of a query test result.</summary>
/// <param name="Name">The column name.</param>
/// <param name="SqlType">The SQL type name.</param>
/// <param name="Readable">False when no value of this column is ever read.</param>
public sealed record QueryTestColumnView(string Name, string SqlType, bool Readable);

/// <summary>The write-right facts of the test (SE-B11).</summary>
/// <param name="Checked">True when the probe ran.</param>
/// <param name="Warnings">Fixed warning codes.</param>
/// <param name="LoginCanWrite">True when the login can change data or objects.</param>
public sealed record QueryTestWriteRightsView(bool Checked, IReadOnlyList<string> Warnings, bool LoginCanWrite);

/// <summary>The answer of GET query-tests/{jobId}: <c>{ status, outcomeCode, message, columns, columnsTruncated, rows, rowCount, truncated, cellsTruncated, elapsedMs, writeRights, expired }</c>.</summary>
/// <param name="Status">Pending, Running, Completed, Failed or Expired.</param>
/// <param name="OutcomeCode">OK or the stable code; null while open.</param>
/// <param name="Message">Fixed text for the code; null for OK and while open.</param>
/// <param name="Columns">The result schema (empty when the test did not run).</param>
/// <param name="ColumnsTruncated">True when more than 50 columns exist.</param>
/// <param name="Rows">At most 10 rows of text (null for SQL NULL or an unreadable column; [redacted] for a sensitive column); empty once expired.</param>
/// <param name="RowCount">How many rows are returned.</param>
/// <param name="Truncated">True when more rows existed.</param>
/// <param name="CellsTruncated">True when a cell was cut at 200 characters.</param>
/// <param name="ElapsedMs">Elapsed milliseconds, or null.</param>
/// <param name="WriteRights">The write-right facts, or null when the test did not store them.</param>
/// <param name="Expired">True when the result time has passed (the rows are gone).</param>
public sealed record QueryTestView(
    string Status, string? OutcomeCode, string? Message, IReadOnlyList<QueryTestColumnView> Columns, bool ColumnsTruncated, IReadOnlyList<IReadOnlyList<string?>> Rows, int RowCount,
    bool Truncated, bool CellsTruncated, long? ElapsedMs, QueryTestWriteRightsView? WriteRights, bool Expired);

/// <summary>The payload the store writes with the job (the text, its hash and the declarations are retained; the sample values only until claimed).</summary>
/// <param name="QueryText">The query text.</param>
/// <param name="QueryTextSha256">Lower-case hex SHA-256 of the UTF-8 text.</param>
/// <param name="ParametersJson">The declarations: <c>{ "parameters": [...], "columns": [{ "name", "sensitive" }] }</c>.</param>
/// <param name="SampleValuesJson">The values as <c>{ "name": value }</c>, or null.</param>
public sealed record QueryTestPayloadToStore(string QueryText, string QueryTextSha256, string ParametersJson, string? SampleValuesJson);

/// <summary>What the store reads of a query test job.</summary>
/// <param name="JobId">The job.</param>
/// <param name="RequestedBy">The requester.</param>
/// <param name="Status">Pending, Running, Completed, Failed or Expired.</param>
/// <param name="OutcomeCode">The outcome code, or null.</param>
/// <param name="ElapsedMs">Elapsed milliseconds, or null.</param>
/// <param name="ResultJson">The result document, or null when absent OR when the result time has passed (the database clock decides, so a stopped purge cannot leave rows readable).</param>
/// <param name="Expired">True when ResultPurgeAfter is set and has passed.</param>
public sealed record QueryTestJobRead(Guid JobId, Guid RequestedBy, string Status, string? OutcomeCode, long? ElapsedMs, string? ResultJson, bool Expired);

/// <summary>The job and payload persistence of query tests.</summary>
public interface IQueryTestJobStore
{
    /// <summary>ADVISORY check of the limits before the Granted audit record is written: the per-minute counts and the rolling-hour counts, read once without a lock. The insert repeats them transactionally and stays the authority.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The requester.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The limit code (TEST_RATE_LIMITED or QUERY_TEST_RATE_LIMITED) when a limit is already reached, otherwise null.</returns>
    Task<string?> CheckLimitsAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Inserts the job row (kind QueryTest) on the connection's ACTIVE revision and its payload row in ONE transaction, under the connection lock and the limits.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="userId">The requester.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="expectedRevisionId">The Active revision the audit record named; a different current Active revision is 409 CONNECTION_CHANGED.</param>
    /// <param name="jobId">The pre-generated job id (the audit record names it before the row exists).</param>
    /// <param name="payload">The payload.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    /// <exception cref="AgentCatalogNotFoundException">The connection is foreign or missing.</exception>
    /// <exception cref="AgentCatalogConflictException">CONNECTION_ARCHIVED, NOT_RELATIONAL, DEFINITION_NOT_OWNED, CONNECTION_NOT_ACTIVE, NO_DETAILS, CONNECTION_CHANGED, or an open job exists.</exception>
    /// <exception cref="ConnectorRateLimitedException">TEST_RATE_LIMITED (per minute) or QUERY_TEST_RATE_LIMITED (20 per user and 100 per tenant per rolling hour).</exception>
    Task InsertAsync(Guid tenantId, Guid userId, Guid connectionId, Guid expectedRevisionId, Guid jobId, QueryTestPayloadToStore payload, CancellationToken cancellationToken);

    /// <summary>Reads a query test job of the caller's tenant and connection.</summary>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="connectionId">The connection the route names.</param>
    /// <param name="jobId">The job.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The read, or null when the job is foreign, missing, of another connection or not a QueryTest (one answer).</returns>
    Task<QueryTestJobRead?> ReadAsync(Guid tenantId, Guid connectionId, Guid jobId, CancellationToken cancellationToken);
}

/// <summary>One audit record of a query test request.</summary>
/// <param name="TenantId">The tenant.</param>
/// <param name="UserId">The caller.</param>
/// <param name="ConnectionId">The connection.</param>
/// <param name="RevisionId">The Active revision the job names, or null when none was resolved.</param>
/// <param name="JobId">The pre-generated job id.</param>
/// <param name="QueryTextSha256">SHA-256 of the text, or null when there was no text.</param>
/// <param name="ParameterCount">How many inputs were declared.</param>
/// <param name="SampleValueCount">How many test values were sent.</param>
/// <param name="RefusalCode">Null when accepted, else the fixed refusal code.</param>
public sealed record QueryTestAuditEvent(
    Guid TenantId, Guid UserId, Guid ConnectionId, Guid? RevisionId, Guid JobId, string? QueryTextSha256, int ParameterCount, int SampleValueCount, string? RefusalCode);

/// <summary>The audit port of connectors.query.test-requested (ids, hash and counts only).</summary>
public interface IQueryTestAudit
{
    /// <summary>Records one request or its refusal. Never SQL text, a value or a row.</summary>
    /// <param name="auditEvent">The record.</param>
    /// <param name="required">True for the Granted record (a failed write stops the request).</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    Task RecordAsync(QueryTestAuditEvent auditEvent, bool required, CancellationToken cancellationToken);
}

/// <summary>The query test routes' service.</summary>
public interface IQueryTestService
{
    /// <summary>Requests a query test (connectors.manage); the Runner claims it.</summary>
    Task<QueryTestAccepted> RequestAsync(Guid connectionId, QueryTestRequest request, CancellationToken cancellationToken);

    /// <summary>Reads a test result (connectors.manage; only the requester).</summary>
    Task<QueryTestView> GetAsync(Guid connectionId, Guid jobId, CancellationToken cancellationToken);
}

/// <summary>Implements <see cref="IQueryTestService"/>.</summary>
public sealed class QueryTestService : IQueryTestService
{
    private const int MaxParametersJsonCharacters = 16_384;
    private const int MaxSampleValuesCharacters = 4_000;
    private const string TestKey = "query_test";

    private static readonly AllowListStatementValidator Statements = new();

    private readonly IConnectionDataStore _data;
    private readonly IQueryTestJobStore _jobs;
    private readonly IQueryTestAudit? _audit;
    private readonly CatalogCallerGuard _guard;
    private readonly ILogger<QueryTestService> _logger;

    /// <summary>Creates the service.</summary>
    /// <param name="data">Reads the connection state (Active revision, ownership).</param>
    /// <param name="jobs">Inserts and reads the job and payload rows.</param>
    /// <param name="guard">Resolves the caller and checks permissions.</param>
    /// <param name="logger">Log (ids only; never SQL, values or rows).</param>
    /// <param name="audit">Writes the platform audit record; null (a host without it) refuses requests (fail closed).</param>
    public QueryTestService(IConnectionDataStore data, IQueryTestJobStore jobs, CatalogCallerGuard guard, ILogger<QueryTestService> logger, IQueryTestAudit? audit = null)
    {
        _data = data;
        _jobs = jobs;
        _guard = guard;
        _logger = logger;
        _audit = audit;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. connectors.manage; no audit sink is a refusal (fail closed).
    /// 2. Build the payload and validate it exactly as the Runner will (SE-B07): same parser, same statement validator, sizes within the columns; a refusal is 400 QUERY_INVALID (or SAMPLE_VALUES_INVALID,
    ///    PARAMETERS_TOO_LARGE, SAMPLE_VALUES_TOO_LARGE: never truncated) with a Denied record and no job.
    /// 3. Read the state: foreign or missing is the one 404; archived, not relational, not owned and never approved are 409 with a Denied record (SE-B01: the job runs only on the Active revision).
    /// 4. Check the hourly and per-minute limits once, advisory and without a lock: an over-limit request writes only the Denied record and is a 429 (no Granted row for a job that cannot exist).
    ///    Then write the REQUIRED Granted record naming the Active revision and the job id BEFORE the row exists; a failed write throws and nothing is inserted (503).
    /// 5. Insert job and payload in one transaction on the Active revision; a refusal there (open job, hourly or minute limit, a changed Active revision) is followed by a Denied record with its code.
    /// </remarks>
    public async Task<QueryTestAccepted> RequestAsync(Guid connectionId, QueryTestRequest request, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        if (_audit is null)
        {
            _logger.LogError("Query test: no audit sink is configured; the request for connection {ConnectionId} is refused.", connectionId);
            throw new AgentCatalogConflictException("AUDIT_UNAVAILABLE", "This request cannot be recorded right now, so it was not accepted.");
        }

        var audit = _audit;
        var jobId = Guid.NewGuid();
        var sql = request?.Sql ?? string.Empty;
        var sha = sql.Length == 0 ? null : Sha256Hex(sql);
        var parameterCount = request?.Parameters?.Count ?? 0;
        var sampleCount = request?.SampleValues?.Count ?? 0;

        async Task Deny(string code, Guid? revisionId = null) =>
            await audit.RecordAsync(new QueryTestAuditEvent(tenantId, userId, connectionId, revisionId, jobId, sha, parameterCount, sampleCount, code), required: false, cancellationToken).ConfigureAwait(false);

        QueryTestPayloadToStore payload;
        try
        {
            payload = BuildPayload(request);
        }
        catch (AgentCatalogValidationException ex)
        {
            await Deny(ex.Code ?? "QUERY_INVALID").ConfigureAwait(false);
            throw;
        }

        var state = await _data.ReadAsync(tenantId, connectionId, cancellationToken).ConfigureAwait(false);
        if (state is null)
        {
            await Deny("NOT_FOUND").ConfigureAwait(false);
            throw new AgentCatalogNotFoundException();
        }

        var refusal =
            !string.Equals(state.Engine, RelationalConstants.EngineType, StringComparison.Ordinal) ? ("NOT_RELATIONAL", "This connection is not a SQL Server connection.")
            : state.Archived ? ("CONNECTION_ARCHIVED", "The connection is archived.")
            : state.OwnerConnectionId != state.ConnectionId ? ("DEFINITION_NOT_OWNED", "This connection uses a shared definition that the wizard did not create: edit it through the definition routes.")
            : state.ActiveRevisionId is null ? ("CONNECTION_NOT_ACTIVE", "Query tests run after the connection is approved.")
            : ((string, string)?)null;
        if (refusal is { } refused)
        {
            await Deny(refused.Item1, state.ActiveRevisionId).ConfigureAwait(false);
            throw new AgentCatalogConflictException(refused.Item1, refused.Item2);
        }

        var activeRevision = state.ActiveRevisionId!.Value;
        if (await _jobs.CheckLimitsAsync(tenantId, userId, cancellationToken).ConfigureAwait(false) is { } advisoryCode)
        {
            // Advisory (no lock): an over-limit request writes only the Denied record, never a Granted one for a job that cannot exist. The insert below repeats the counts and stays the authority.
            await Deny(advisoryCode, activeRevision).ConfigureAwait(false);
            throw new ConnectorRateLimitedException(advisoryCode);
        }

        await audit.RecordAsync(new QueryTestAuditEvent(tenantId, userId, connectionId, activeRevision, jobId, payload.QueryTextSha256, parameterCount, sampleCount, null), required: true, cancellationToken).ConfigureAwait(false);
        try
        {
            await _jobs.InsertAsync(tenantId, userId, connectionId, activeRevision, jobId, payload, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AgentCatalogNotFoundException or AgentCatalogConflictException or ConnectorRateLimitedException)
        {
            var code = ex switch
            {
                AgentCatalogNotFoundException => "NOT_FOUND",
                ConnectorRateLimitedException limited => limited.Code ?? "RATE_LIMITED",
                AgentCatalogConflictException conflict => conflict.Code ?? "CONFLICT",
                _ => "CONFLICT",
            };
            await Deny(code, activeRevision).ConfigureAwait(false);
            throw;
        }

        _logger.LogInformation("Query test: job {JobId} requested for connection {ConnectionId} (revision {RevisionId}) by {UserId} in tenant {TenantId}.", jobId, connectionId, activeRevision, userId, tenantId);
        return new QueryTestAccepted(jobId);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. connectors.manage (re-checked now: a user who lost the permission reads nothing).
    /// 2. Read the QueryTest job by tenant, connection and id; foreign, missing, another connection's, another kind: the one 404. A job whose requester is another user is the same 404 (SE-B16).
    /// 3. Parse the stored result (rows only while the database clock is before ResultPurgeAfter); a job with no result (Pending, or Failed before any result) returns its status and fixed message only.
    /// </remarks>
    public async Task<QueryTestView> GetAsync(Guid connectionId, Guid jobId, CancellationToken cancellationToken)
    {
        var (tenantId, userId) = await _guard.RequireAsync(CatalogCallerGuard.ConnectorsManage).ConfigureAwait(false);
        var row = await _jobs.ReadAsync(tenantId, connectionId, jobId, cancellationToken).ConfigureAwait(false);
        if (row is null || row.RequestedBy != userId)
        {
            throw new AgentCatalogNotFoundException();
        }

        return ToView(row);
    }

    /// <summary>Maps a job read to the view.</summary>
    /// <param name="row">The read.</param>
    /// <returns>The view.</returns>
    /// <remarks>Steps: without a result document answer status, code and the fixed text; with one, read columns, rows, counts and write rights (a document that cannot be read is treated as no result).</remarks>
    public static QueryTestView ToView(QueryTestJobRead row)
    {
        var finished = row.Status is "Completed" or "Failed";
        var fallbackMessage = row.OutcomeCode is { } code ? QueryTestMessages.For(code) : row.Status == "Expired" ? "No Runner finished this in time; try again." : null;
        var empty = new QueryTestView(
            row.Status, finished ? row.OutcomeCode : null, finished ? fallbackMessage : row.Status == "Expired" ? fallbackMessage : null, Array.Empty<QueryTestColumnView>(), false,
            Array.Empty<IReadOnlyList<string?>>(), 0, false, false, row.ElapsedMs, null, row.Expired);
        if (row.ResultJson is null)
        {
            return empty;
        }

        try
        {
            using var document = JsonDocument.Parse(row.ResultJson);
            var root = document.RootElement;
            var columns = root.TryGetProperty("columns", out var c) && c.ValueKind == JsonValueKind.Array
                ? c.EnumerateArray().Select(x => new QueryTestColumnView(Text(x, "name") ?? string.Empty, Text(x, "sqlType") ?? string.Empty, x.TryGetProperty("readable", out var r) && r.ValueKind == JsonValueKind.True)).ToList()
                : new List<QueryTestColumnView>();
            var rows = new List<IReadOnlyList<string?>>();
            if (root.TryGetProperty("rows", out var rs) && rs.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in rs.EnumerateArray())
                {
                    rows.Add(r.ValueKind == JsonValueKind.Array ? r.EnumerateArray().Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : null).ToList() : new List<string?>());
                }
            }

            QueryTestWriteRightsView? rights = null;
            if (root.TryGetProperty("writeRights", out var w) && w.ValueKind == JsonValueKind.Object)
            {
                var warnings = w.TryGetProperty("warnings", out var ws) && ws.ValueKind == JsonValueKind.Array ? ws.EnumerateArray().Select(x => x.GetString() ?? string.Empty).ToList() : new List<string>();
                rights = new QueryTestWriteRightsView(Flag(w, "checked"), warnings, Flag(w, "loginCanWrite"));
            }

            return new QueryTestView(
                row.Status, Text(root, "outcomeCode") ?? row.OutcomeCode, Text(root, "message") ?? fallbackMessage, columns, Flag(root, "columnsTruncated"), rows, rows.Count, Flag(root, "truncated"),
                Flag(root, "cellsTruncated"), root.TryGetProperty("elapsedMs", out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var ms) ? ms : row.ElapsedMs, rights, row.Expired);
        }
        catch (JsonException)
        {
            return empty;
        }
    }

    /// <summary>Builds and validates the payload (SE-B07).</summary>
    /// <param name="request">The request.</param>
    /// <returns>The payload to store.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The text must be present and at most 8,000 characters; sample values must be scalars named after declared inputs and at most 4,000 characters in all; the declarations at most 16,384 characters.
    /// 2. Build the one-operation manifest the Runner builds (a placeholder result column: the real schema comes from the reader) and run it through the shared parser with the statement validator, then the
    ///    validator again for its specific code. A refusal is 400 QUERY_INVALID with codes and masked paths, never the text.
    /// 3. Hash the text (lower-case hex SHA-256 of UTF-8).
    /// </remarks>
    private static QueryTestPayloadToStore BuildPayload(QueryTestRequest? request)
    {
        var sql = request?.Sql;
        if (string.IsNullOrWhiteSpace(sql))
        {
            throw new AgentCatalogValidationException("QUERY_INVALID", new List<ValidationDetail> { new("SQL_REQUIRED", "$.sql", QueryCheckMessages.For("SQL_REQUIRED")) });
        }

        if (sql.Length > RelationalLimits.MaxTemplateCharacters)
        {
            throw new AgentCatalogValidationException("QUERY_INVALID", new List<ValidationDetail> { new("SQL_TOO_LONG", "$.sql", QueryCheckMessages.For("SQL_TOO_LONG")) });
        }

        var declared = new JsonArray();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in request!.Parameters ?? Array.Empty<QueryParameterInput>())
        {
            var o = new JsonObject { ["name"] = p.Name, ["type"] = p.Type, ["required"] = p.Required ?? false };
            if (p.MaxLength is { } max)
            {
                o["maxLength"] = max;
            }

            if (p.Precision is { } precision)
            {
                o["precision"] = precision;
            }

            if (p.Scale is { } scale)
            {
                o["scale"] = scale;
            }

            if (p.Sensitive == true)
            {
                o["sensitive"] = true;
            }

            declared.Add(o);
            if (p.Name is not null)
            {
                names.Add(p.Name);
            }
        }

        var sensitiveColumns = new JsonArray();
        foreach (var c in request.Columns ?? Array.Empty<QueryColumnInput>())
        {
            if (c.Name is { Length: > 0 } name && c.Sensitive == true)
            {
                sensitiveColumns.Add(new JsonObject { ["name"] = name, ["sensitive"] = true });
            }
        }

        var parametersJson = new JsonObject { ["parameters"] = declared, ["columns"] = sensitiveColumns }.ToJsonString();
        if (parametersJson.Length > MaxParametersJsonCharacters)
        {
            throw new AgentCatalogValidationException("PARAMETERS_TOO_LARGE", "The declared inputs are too large for a test run.");
        }

        string? sampleJson = null;
        if (request.SampleValues is { Count: > 0 } samples)
        {
            var sample = new JsonObject();
            foreach (var (name, value) in samples)
            {
                if (!names.Contains(name) || value.ValueKind is JsonValueKind.Object or JsonValueKind.Array or JsonValueKind.Undefined)
                {
                    throw new AgentCatalogValidationException("SAMPLE_VALUES_INVALID", "Test values must be single values named after declared inputs.");
                }

                sample[name] = JsonNode.Parse(value.GetRawText());
            }

            sampleJson = sample.ToJsonString();
            if (sampleJson.Length > MaxSampleValuesCharacters)
            {
                throw new AgentCatalogValidationException("SAMPLE_VALUES_TOO_LARGE", "The test values are too large; shorten them (nothing is cut for you).");
            }
        }

        var manifest = new JsonObject
        {
            ["manifestVersion"] = 1,
            ["engine"] = RelationalConstants.EngineType,
            ["provider"] = RelationalConstants.SqlServerProvider,
            ["version"] = "query-test",
            ["display"] = new JsonObject { ["name"] = "Query test", ["description"] = "Query test", ["iconKey"] = "database" },
            ["auth"] = new JsonObject { ["type"] = "databaseLogin" },
            ["operations"] = new JsonArray(new JsonObject
            {
                ["key"] = TestKey,
                ["displayName"] = "Query test",
                ["description"] = "Query test",
                ["kind"] = RelationalConstants.ApprovedQueryKind,
                ["sql"] = sql,
                ["parameters"] = declared.DeepClone(),
                ["columns"] = new JsonArray(new JsonObject { ["name"] = "result", ["type"] = "nvarchar" }),
            }),
        };
        var declarations = (request.Parameters ?? Array.Empty<QueryParameterInput>()).Where(p => p.Name is not null).Select(p => new RelationalParameterDeclaration(p.Name!, p.Type ?? "string", p.Sensitive ?? false)).ToList();
        var parsed = RelationalManifestParser.Parse(manifest.ToJsonString(), new HashSet<string>(StringComparer.Ordinal) { RelationalConstants.SqlServerProvider }, Statements);
        if (!parsed.IsValid)
        {
            var problems = parsed.Errors.Take(100).Select(e => e.Code == RelationalErrorCodes.QueryNotReadOnly
                ? new ValidationDetail(SpecificCode(sql, declarations), "$.sql", QueryCheckMessages.For(SpecificCode(sql, declarations)))
                : new ValidationDetail(e.Code, MaskIndex(e.Path), e.Message)).ToList();
            throw new AgentCatalogValidationException("QUERY_INVALID", problems);
        }

        return new QueryTestPayloadToStore(sql, Sha256Hex(sql), parametersJson, sampleJson);
    }

    /// <summary>The validator's specific code for a refused text (QUERY_NOT_READ_ONLY when it cannot say more).</summary>
    private static string SpecificCode(string sql, IReadOnlyList<RelationalParameterDeclaration> declarations) =>
        Statements.Validate(sql, declarations, Array.Empty<RelationalColumnDeclaration>()).Code ?? RelationalErrorCodes.QueryNotReadOnly;

    /// <summary>Replaces the operation index in a manifest path ($.operations[0].sql becomes $.sql form is not needed: the one operation is the query).</summary>
    private static string MaskIndex(string path) => path.Replace("$.operations[0].", "$.", StringComparison.Ordinal);

    /// <summary>Reads a string property, or null.</summary>
    private static string? Text(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Reads a boolean property (false when absent).</summary>
    private static bool Flag(JsonElement element, string name) => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    /// <summary>Lower-case hex SHA-256 of the UTF-8 text.</summary>
    /// <param name="text">The text.</param>
    /// <returns>64 hex characters.</returns>
    public static string Sha256Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
