// File: SqlRelationalJobResultStore.cs
// SQL implementation of IRelationalJobResultStore over connectors.RelationalIntrospectionJobs (threat model R42, R44, E5; connection-wizard.md 5.6.2, control W40). Every write is a CONDITIONAL
// UPDATE (no read-then-write): the claim moves Pending to Running, the completion moves Running to Completed or Failed, each filtered by the job's own tenant, connection and revision, so a double
// claim, a double completion or a foreign job id changes nothing and reports false. ClaimNextAsync is the Runner's poll: ONE autocommit statement that picks the oldest Pending job with
// UPDLOCK, READPAST (two Runners never wait on, or take, the same row) and then runs the same conditional update; no external call is made while the lock is held. It writes codes, counts, warning
// codes, the elapsed time and the metadata-only proposal text; it never writes a value read from a data row (introspection reads none, R43). The ONE exception is a QueryTest job (project connections
// part b): CompleteQueryTestAsync stores ResultJson (a few capped rows the maker asked to see) on the payload row with a purge time, and ExpireStaleAsync purges it and any sample values still held. It lives in the SqlServer adapter project because that
// is the only engine project allowed to reference the SQL driver. The platform restrictions (0052, 0055) let the Runner update a job but never create or delete one.

using System.Data;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.RelationalEngine.SqlServer.Platform;

/// <summary>Claims and completes Relational jobs.</summary>
public sealed class SqlRelationalJobResultStore : IRelationalJobResultStore
{
    private const string Claim = @"
UPDATE connectors.RelationalIntrospectionJobs
SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = @Runner
WHERE JobId = @J AND TenantId = @T AND ConnectionId = @C AND RevisionId = @R AND Status = N'Pending';";

    // One autocommit statement: the oldest Pending row is picked with UPDLOCK and READPAST and claimed in the same statement (OUTPUT ... INTO a table variable, because the table has a trigger).
    private const string ClaimNext = @"
DECLARE @picked TABLE (JobId UNIQUEIDENTIFIER, TenantId UNIQUEIDENTIFIER, ConnectionId UNIQUEIDENTIFIER, RevisionId UNIQUEIDENTIFIER, RequestedBy UNIQUEIDENTIFIER, JobKind NVARCHAR(20), LinkRevisionId UNIQUEIDENTIFIER NULL);
WITH next AS (
    SELECT TOP (1) * FROM connectors.RelationalIntrospectionJobs WITH (UPDLOCK, READPAST, ROWLOCK)
    WHERE Status = N'Pending'{TENANT}
    ORDER BY RequestedAt)
UPDATE next SET Status = N'Running', ClaimedAt = SYSUTCDATETIME(), ClaimedBy = @Runner
OUTPUT inserted.JobId, inserted.TenantId, inserted.ConnectionId, inserted.RevisionId, inserted.RequestedBy, inserted.JobKind, inserted.LinkRevisionId INTO @picked;
SELECT JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind, LinkRevisionId FROM @picked;";

    private const string Complete = @"
UPDATE connectors.RelationalIntrospectionJobs
SET Status = @Status, CompletedAt = SYSUTCDATETIME(), OutcomeCode = @Code, ObjectCount = @Objects, ColumnCount = @Columns, Truncated = @Truncated, ProposalJson = @Proposal
WHERE JobId = @J AND TenantId = @T AND ConnectionId = @C AND RevisionId = @R AND Status = N'Running' AND JobKind = N'Introspection';";

    private const string CompleteTest = @"
UPDATE connectors.RelationalIntrospectionJobs
SET Status = @Status, CompletedAt = SYSUTCDATETIME(), OutcomeCode = @Code, WarningCodes = @Warnings, ElapsedMs = @Elapsed, TestedTargetSha256 = @Tested
WHERE JobId = @J AND TenantId = @T AND ConnectionId = @C AND RevisionId = @R AND Status = N'Running' AND JobKind = N'Test';";

    // build-project-connections-b L2: ONE UPDATE completes a Running LinkLoginCheck job (Status, CompletedAt, OutcomeCode, WarningCodes, TestedTargetSha256; the elapsed time too). No proposal, counts or Truncated.
    // Guarded by the kind, the job's own ids AND its own link revision, so a job row can only ever record evidence about the link revision it was inserted for.
    private const string CompleteLinkLoginCheck = @"
UPDATE connectors.RelationalIntrospectionJobs
SET Status = @Status, CompletedAt = SYSUTCDATETIME(), OutcomeCode = @Code, WarningCodes = @Warnings, ElapsedMs = @Elapsed, TestedTargetSha256 = @Tested
WHERE JobId = @J AND TenantId = @T AND ConnectionId = @C AND RevisionId = @R AND LinkRevisionId = @L AND Status = N'Running' AND JobKind = N'LinkLoginCheck';";

    private const string Expire = @"
UPDATE connectors.RelationalIntrospectionJobs
SET Status = N'Expired', CompletedAt = SYSUTCDATETIME()
WHERE Status IN (N'Pending', N'Running') AND RequestedAt < @Cutoff{TENANT};";

    // SE-B04: a result is purged once its time has passed, and the sample values of a query test that is no longer Pending (finished, failed or expired unclaimed) are never kept.
    private const string PurgeQueryTestResults = @"
UPDATE p SET ResultJson = NULL
FROM connectors.RelationalQueryTestPayloads p
WHERE p.ResultJson IS NOT NULL AND p.ResultPurgeAfter IS NOT NULL AND p.ResultPurgeAfter < SYSUTCDATETIME(){PTENANT};";

    private const string PurgeQueryTestSamples = @"
UPDATE p SET SampleValuesJson = NULL
FROM connectors.RelationalQueryTestPayloads p
INNER JOIN connectors.RelationalIntrospectionJobs j ON j.JobId = p.JobId AND j.TenantId = p.TenantId
WHERE p.SampleValuesJson IS NOT NULL AND j.Status <> N'Pending'{PTENANT};";

    // SE-B07: ONE statement takes the payload of a claimed query test job and clears its sample values (OUTPUT ... INTO, because the table has a trigger). The copy returned is the only one left.
    private const string TakePayload = @"
DECLARE @taken TABLE (JobId UNIQUEIDENTIFIER, TenantId UNIQUEIDENTIFIER, QueryText NVARCHAR(MAX), QueryTextSha256 CHAR(64), ParametersJson NVARCHAR(MAX), SampleValuesJson NVARCHAR(4000));
UPDATE p SET SampleValuesJson = NULL
OUTPUT deleted.JobId, deleted.TenantId, deleted.QueryText, deleted.QueryTextSha256, deleted.ParametersJson, deleted.SampleValuesJson INTO @taken
FROM connectors.RelationalQueryTestPayloads p
INNER JOIN connectors.RelationalIntrospectionJobs j ON j.JobId = p.JobId AND j.TenantId = p.TenantId
WHERE p.JobId = @J AND p.TenantId = @T AND j.ConnectionId = @C AND j.RevisionId = @R AND j.Status = N'Running' AND j.JobKind = N'QueryTest';
SELECT JobId, TenantId, QueryText, QueryTextSha256, ParametersJson, SampleValuesJson FROM @taken;";

    // One batch, one transaction (job row first, then the payload: the lock order everywhere). The engine's sources never call the driver's commit; the transaction lives in this fixed text.
    private const string CompleteQueryTest = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
UPDATE connectors.RelationalIntrospectionJobs
SET Status = @Status, CompletedAt = SYSUTCDATETIME(), OutcomeCode = @Code, ElapsedMs = @Elapsed
WHERE JobId = @J AND TenantId = @T AND ConnectionId = @C AND RevisionId = @R AND Status = N'Running' AND JobKind = N'QueryTest';
DECLARE @rows INT = @@ROWCOUNT;
IF @rows = 1 AND @Result IS NOT NULL
    UPDATE connectors.RelationalQueryTestPayloads SET ResultJson = @Result, ResultPurgeAfter = @PurgeAfter WHERE JobId = @J AND TenantId = @T;
COMMIT TRANSACTION;
SELECT @rows;";

    private readonly string _connectionString;
    private readonly Guid? _onlyTenant;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="onlyTenant">Optional scope: when set, ClaimNextAsync and ExpireStaleAsync touch only this tenant's jobs (QA-B06: tests that share one database with other suites must not claim or expire their jobs). Production leaves it null, so the Runner serves every tenant.</param>
    public SqlRelationalJobResultStore(string connectionString, Guid? onlyTenant = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        _onlyTenant = onlyTenant;
    }

    /// <summary>Applies the optional tenant scope to a statement and adds its parameter.</summary>
    /// <param name="command">The command to fill.</param>
    /// <param name="sql">The statement with the {TENANT} marker.</param>
    private void Scope(SqlCommand command, string sql)
    {
        command.CommandText = sql.Replace("{TENANT}", _onlyTenant is null ? string.Empty : " AND TenantId = @OnlyTenant", StringComparison.Ordinal);
        if (_onlyTenant is { } tenant)
        {
            command.Parameters.Add(new SqlParameter { ParameterName = "@OnlyTenant", SqlDbType = SqlDbType.UniqueIdentifier, Value = tenant });
        }
    }

    /// <inheritdoc/>
    /// <remarks>One conditional UPDATE; one row affected means this caller holds the claim.</remarks>
    public async Task<bool> TryClaimAsync(RelationalJobTarget target, string runnerId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(runnerId);
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = Claim;
        AddIds(command, target);
        AddRunner(command, runnerId);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Run ONE autocommit statement that picks the oldest Pending job with UPDLOCK, READPAST (a row another Runner is claiming is skipped, not waited on) and moves it to Running.
    /// 2. Read the ids and kind the statement returned; no row means nothing was pending. No external call and no explicit transaction are involved.
    /// </remarks>
    public async Task<RelationalJobTarget?> ClaimNextAsync(string runnerId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runnerId);
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        Scope(command, ClaimNext);
        AddRunner(command, runnerId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new RelationalJobTarget(reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetGuid(0), reader.GetGuid(4), reader.GetString(5), reader.IsDBNull(6) ? null : reader.GetGuid(6))
            : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. A proposal makes the job Completed; any other outcome makes it Failed with its code and no proposal.
    /// 2. One conditional UPDATE guarded by Status = Running, the Introspection kind and the job's own tenant, connection and revision.
    /// </remarks>
    public async Task<bool> CompleteAsync(RelationalJobTarget target, DiscoveryOutcome outcome, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(outcome);
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = Complete;
        AddIds(command, target);
        var ok = outcome.IsOk;
        command.Parameters.Add(new SqlParameter { ParameterName = "@Status", SqlDbType = SqlDbType.NVarChar, Size = 20, Value = ok ? "Completed" : "Failed" });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Code", SqlDbType = SqlDbType.NVarChar, Size = 40, Value = Cut(outcome.OutcomeCode, 40) });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Objects", SqlDbType = SqlDbType.Int, Value = ok ? outcome.ObjectCount : DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Columns", SqlDbType = SqlDbType.Int, Value = ok ? outcome.ColumnCount : DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Truncated", SqlDbType = SqlDbType.Bit, Value = ok ? outcome.Proposal!.Truncated : DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Proposal", SqlDbType = SqlDbType.NVarChar, Size = -1, Value = ok ? outcome.Proposal!.ManifestJson : DBNull.Value });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    /// <remarks>One conditional UPDATE guarded by Status = Running, the Test kind and the job's own ids; OK is Completed, any other code is Failed; warning codes are a comma list of fixed engine codes; the tested-target hash (SE-B11) is stored with it (NULL when the Runner could not pin the target).</remarks>
    public async Task<bool> CompleteTestAsync(RelationalJobTarget target, ConnectionTestResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(result);
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = CompleteTest;
        AddIds(command, target);
        command.Parameters.Add(new SqlParameter { ParameterName = "@Status", SqlDbType = SqlDbType.NVarChar, Size = 20, Value = result.IsOk ? "Completed" : "Failed" });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Code", SqlDbType = SqlDbType.NVarChar, Size = 40, Value = Cut(result.ResultCode, 40) });
        var warnings = result.WarningCodes.Count == 0 ? null : Cut(string.Join(',', result.WarningCodes), 200);
        command.Parameters.Add(new SqlParameter { ParameterName = "@Warnings", SqlDbType = SqlDbType.NVarChar, Size = 200, Value = (object?)warnings ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Elapsed", SqlDbType = SqlDbType.Int, Value = (int)Math.Min(result.ElapsedMs, int.MaxValue) });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Tested", SqlDbType = SqlDbType.Char, Size = 64, Value = (object?)result.TestedTargetSha256 ?? DBNull.Value });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. A job without a link revision on its target cannot be completed (false): the row's own LinkRevisionId guards the statement.
    /// 2. One conditional UPDATE guarded by Status = Running, the LinkLoginCheck kind, the job's own tenant, connection, revision and link revision; OK is Completed, any other code is Failed.
    /// 3. Warning codes are a comma list of fixed engine codes; the evidence hash is stored with them (NULL when the Runner could not pin the target or the connection did not open).
    /// </remarks>
    public async Task<bool> CompleteLinkLoginCheckAsync(RelationalJobTarget target, ConnectionTestResult result, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(result);
        if (target.LinkRevisionId is not { } linkRevisionId)
        {
            return false;
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = CompleteLinkLoginCheck;
        AddIds(command, target);
        command.Parameters.Add(new SqlParameter { ParameterName = "@L", SqlDbType = SqlDbType.UniqueIdentifier, Value = linkRevisionId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Status", SqlDbType = SqlDbType.NVarChar, Size = 20, Value = result.IsOk ? "Completed" : "Failed" });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Code", SqlDbType = SqlDbType.NVarChar, Size = 40, Value = Cut(result.ResultCode, 40) });
        var warnings = result.WarningCodes.Count == 0 ? null : Cut(string.Join(',', result.WarningCodes), 200);
        command.Parameters.Add(new SqlParameter { ParameterName = "@Warnings", SqlDbType = SqlDbType.NVarChar, Size = 200, Value = (object?)warnings ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Elapsed", SqlDbType = SqlDbType.Int, Value = (int)Math.Min(result.ElapsedMs, int.MaxValue) });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Tested", SqlDbType = SqlDbType.Char, Size = 64, Value = (object?)result.TestedTargetSha256 ?? DBNull.Value });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. One UPDATE of every Pending or Running job requested before the cut-off (the returned count).
    /// 2. SE-B04: null ResultJson of every query test payload past its ResultPurgeAfter.
    /// 3. SE-B04: null SampleValuesJson of every query test payload whose job is no longer Pending, so an expired, never-claimed job keeps no sample values.
    /// </remarks>
    public async Task<int> ExpireStaleAsync(TimeSpan olderThan, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        int expired;
        await using (var command = connection.CreateCommand())
        {
            Scope(command, Expire);
            command.Parameters.Add(new SqlParameter { ParameterName = "@Cutoff", SqlDbType = SqlDbType.DateTime2, Value = DateTime.UtcNow - olderThan });
            expired = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var statement in new[] { PurgeQueryTestResults, PurgeQueryTestSamples })
        {
            await using var purge = connection.CreateCommand();
            purge.CommandText = statement.Replace("{PTENANT}", _onlyTenant is null ? string.Empty : " AND p.TenantId = @OnlyTenant", StringComparison.Ordinal);
            if (_onlyTenant is { } tenant)
            {
                purge.Parameters.Add(new SqlParameter { ParameterName = "@OnlyTenant", SqlDbType = SqlDbType.UniqueIdentifier, Value = tenant });
            }

            await purge.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return expired;
    }

    /// <inheritdoc/>
    /// <remarks>One statement: select the payload of the Running QueryTest job (tenant, connection and revision filtered) and clear SampleValuesJson, returning the old values. No row is a missing payload or a job that is not a claimed QueryTest.</remarks>
    public async Task<QueryTestPayload?> TakeQueryTestPayloadAsync(RelationalJobTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = TakePayload;
        AddIds(command, target);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new QueryTestPayload(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetString(5))
            : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. One batch with its own transaction: update the job row first (Running to Completed or Failed, guarded by kind and ids), then, when it changed and a result is given, the payload's ResultJson and ResultPurgeAfter.
    /// 2. A job that was not Running changes nothing and nothing is stored (the batch reports the job rows changed).
    /// </remarks>
    public async Task<bool> CompleteQueryTestAsync(RelationalJobTarget target, QueryTestOutcome outcome, DateTime purgeAfter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(outcome);
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = CompleteQueryTest;
        AddIds(command, target);
        command.Parameters.Add(new SqlParameter { ParameterName = "@Status", SqlDbType = SqlDbType.NVarChar, Size = 20, Value = outcome.IsOk ? "Completed" : "Failed" });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Code", SqlDbType = SqlDbType.NVarChar, Size = 40, Value = Cut(outcome.OutcomeCode, 40) });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Elapsed", SqlDbType = SqlDbType.Int, Value = (int)Math.Min(outcome.ElapsedMs, int.MaxValue) });
        command.Parameters.Add(new SqlParameter { ParameterName = "@Result", SqlDbType = SqlDbType.NVarChar, Size = -1, Value = (object?)outcome.ResultJson ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter { ParameterName = "@PurgeAfter", SqlDbType = SqlDbType.DateTime2, Value = purgeAfter });
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) == 1;
    }

    /// <summary>Cuts text to a maximum length.</summary>
    private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;

    /// <summary>Adds the Runner instance id parameter.</summary>
    private static void AddRunner(SqlCommand command, string runnerId) =>
        command.Parameters.Add(new SqlParameter { ParameterName = "@Runner", SqlDbType = SqlDbType.NVarChar, Size = 100, Value = Cut(runnerId, 100) });

    /// <summary>Adds the four job ids as typed parameters.</summary>
    private static void AddIds(SqlCommand command, RelationalJobTarget target)
    {
        command.Parameters.Add(new SqlParameter { ParameterName = "@J", SqlDbType = SqlDbType.UniqueIdentifier, Value = target.JobId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@T", SqlDbType = SqlDbType.UniqueIdentifier, Value = target.TenantId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@C", SqlDbType = SqlDbType.UniqueIdentifier, Value = target.ConnectionId });
        command.Parameters.Add(new SqlParameter { ParameterName = "@R", SqlDbType = SqlDbType.UniqueIdentifier, Value = target.RevisionId });
    }
}
