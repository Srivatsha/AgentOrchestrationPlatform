// File: SqlAuditStore.cs
// The SQL Server implementation of IAuditStore over audit.AuditEvents (migration 0050). The chain is Audit:ChainId (default 1, the one global chain).
//
// Appending (the chain). Every append runs in ONE transaction: take the chain lock (sp_getapplock, Exclusive, owner Transaction, key "audit-chain-<id>"),
// read the chain head (the newest row, else the purge anchor, else genesis), compute Sequence = head + 1 and Hash over (head hash || the row), INSERT,
// COMMIT (which also releases the lock). The lock serializes all writers of a chain, so concurrent appends cannot fork it. Throughput is therefore one
// committed transaction at a time per chain (a few hundred events per second on a local instance); the sharding path (ChainId per tenant or per shard,
// one verifier per chain) is described in docs/audit.md. A lock wait longer than Audit:ChainLockTimeoutMs fails the append with a Timeout (the caller
// decides what a failed audit means for its own decision).
//
// Purging. PurgeAsync opens a transaction, runs audit.PurgeOldEvents (which holds the same chain lock, deletes only from the old end and records the
// anchor) and, when rows went, appends the AuditPurged event in the SAME transaction through the same append code.
//
// No query here builds SQL from caller text: every filter is a parameter.

using System.Data;
using System.Runtime.CompilerServices;
using System.Text;
using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.Audit.Infrastructure;

/// <summary>Opens connections for the audit store.</summary>
public interface IAuditConnectionFactory
{
    /// <summary>Opens a connection.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>An open connection the caller disposes.</returns>
    Task<SqlConnection> OpenAsync(CancellationToken cancellationToken);
}

/// <summary>Opens connections from a connection string resolved lazily (the string may arrive from the vault after the host is built).</summary>
public sealed class ConfiguredAuditConnectionFactory : IAuditConnectionFactory
{
    private readonly Func<string?> _connectionString;

    /// <summary>Creates the factory.</summary>
    /// <param name="connectionString">Returns the current connection string, or null when none is configured.</param>
    public ConfiguredAuditConnectionFactory(Func<string?> connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">No connection string is configured.</exception>
    public async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var text = _connectionString();
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidOperationException("The audit database connection string is not configured.");
        }

        var connection = new SqlConnection(text);
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}

/// <summary>The SQL Server chain store.</summary>
public sealed class SqlAuditStore : IAuditStore
{
    private const int CommandTimeoutSeconds = 30;

    private static readonly string[] Columns =
    {
        "ChainId", "Sequence", "EventId", "OccurredAtUtc", "Category", "EventType", "Outcome", "ReasonCode", "CorrelationId", "TraceId", "TenantId", "ProjectId",
        "RunId", "WorkflowId", "WorkflowVersionId", "NodeId", "PrincipalType", "ServiceAccountId", "ClientId", "UserId", "PersonaAtTime", "TokenId", "TokenIssuer",
        "TokenAudience", "CallerIp", "ForwardedFor", "CallerHostReported", "UserAgent", "CalledMachine", "CalledProcessId", "CalledService", "CalledServiceVersion",
        "CalledEndpoint", "TargetSystem", "TargetType", "ScopeName", "Role", "LeaseId", "RequestedTtlSeconds", "GrantedTtlSeconds", "VaultProvider", "DurationMs",
        "Attributes", "PrevHash", "Hash",
    };

    private static readonly string SelectList = string.Join(", ", Columns.Select(c => c == "Role" ? "[Role]" : c));

    private readonly IAuditConnectionFactory _connections;
    private readonly AuditOptions _options;

    private int GlobalChain => _options.ChainId;

    /// <summary>Creates the store.</summary>
    /// <param name="connections">Opens connections.</param>
    /// <param name="options">The settings (chain lock timeout).</param>
    public SqlAuditStore(IAuditConnectionFactory connections, AuditOptions options)
    {
        _connections = connections;
        _options = options;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Open a connection and begin a transaction.
    /// 2. Take the chain lock, read the head, seal and insert (see <see cref="AppendCoreAsync"/>).
    /// 3. Commit. Any SQL failure becomes AuditWriteException(StoreFailure); a lock timeout becomes AuditWriteException(Timeout).
    /// </remarks>
    public async Task<AuditRecord> AppendAsync(AuditRecordDraft draft, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
            var sealedRecord = await AppendCoreAsync(connection, transaction, draft, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return sealedRecord;
        }
        catch (AuditWriteException)
        {
            throw;
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException or IOException or TimeoutException)
        {
            throw new AuditWriteException(AuditWriteFailure.StoreFailure, "The audit event could not be written.", ex);
        }
    }

    /// <summary>Appends inside an open transaction: lock, head, seal, insert.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The open transaction (the lock is owned by it).</param>
    /// <param name="draft">The draft.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The sealed record (not yet committed).</returns>
    /// <exception cref="AuditWriteException">Timeout when the lock could not be taken.</exception>
    private async Task<AuditRecord> AppendCoreAsync(SqlConnection connection, SqlTransaction transaction, AuditRecordDraft draft, CancellationToken cancellationToken)
    {
        await TakeChainLockAsync(connection, transaction, GlobalChain, cancellationToken).ConfigureAwait(false);
        var (headSequence, headHash) = await ReadHeadAsync(connection, transaction, GlobalChain, cancellationToken).ConfigureAwait(false);
        var template = draft.Template with { ChainId = GlobalChain, Sequence = headSequence + 1 };
        var sealedRecord = AuditHashing.Seal(template, headHash);
        await InsertAsync(connection, transaction, sealedRecord, cancellationToken).ConfigureAwait(false);
        return sealedRecord;
    }

    /// <summary>Takes the transaction-owned exclusive chain lock.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="chainId">The chain.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task TakeChainLockAsync(SqlConnection connection, SqlTransaction transaction, int chainId, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("sp_getapplock", connection, transaction) { CommandType = CommandType.StoredProcedure, CommandTimeout = CommandTimeoutSeconds };
        command.Parameters.Add(new SqlParameter("@Resource", SqlDbType.NVarChar, 255) { Value = "audit-chain-" + chainId });
        command.Parameters.Add(new SqlParameter("@LockMode", SqlDbType.VarChar, 32) { Value = "Exclusive" });
        command.Parameters.Add(new SqlParameter("@LockOwner", SqlDbType.VarChar, 32) { Value = "Transaction" });
        command.Parameters.Add(new SqlParameter("@LockTimeout", SqlDbType.Int) { Value = _options.ChainLockTimeoutMs });
        var result = new SqlParameter("@result", SqlDbType.Int) { Direction = ParameterDirection.ReturnValue };
        command.Parameters.Add(result);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        if ((int)result.Value < 0)
        {
            throw new AuditWriteException(AuditWriteFailure.Timeout, "The audit chain lock could not be taken in time.");
        }
    }

    /// <summary>Reads the chain head: the newest row, else the purge anchor, else genesis.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="chainId">The chain.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The head sequence (0 at genesis) and its hash.</returns>
    private static async Task<(long Sequence, byte[] Hash)> ReadHeadAsync(SqlConnection connection, SqlTransaction transaction, int chainId, CancellationToken cancellationToken)
    {
        await using (var command = new SqlCommand("SELECT TOP (1) Sequence, Hash FROM audit.AuditEvents WHERE ChainId = @c ORDER BY Sequence DESC", connection, transaction) { CommandTimeout = CommandTimeoutSeconds })
        {
            command.Parameters.Add(new SqlParameter("@c", SqlDbType.Int) { Value = chainId });
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return (reader.GetInt64(0), (byte[])reader.GetValue(1));
            }
        }

        await using (var command = new SqlCommand("SELECT TOP (1) PurgedThroughSequence, PurgedThroughHash FROM audit.AuditPurgeAnchors WHERE ChainId = @c ORDER BY PurgedThroughSequence DESC", connection, transaction) { CommandTimeout = CommandTimeoutSeconds })
        {
            command.Parameters.Add(new SqlParameter("@c", SqlDbType.Int) { Value = chainId });
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return (reader.GetInt64(0), (byte[])reader.GetValue(1));
            }
        }

        return (0, AuditHashing.Genesis);
    }

    /// <summary>Inserts one sealed record.</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="transaction">The transaction.</param>
    /// <param name="r">The record.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private static async Task InsertAsync(SqlConnection connection, SqlTransaction transaction, AuditRecord r, CancellationToken cancellationToken)
    {
        var names = string.Join(", ", Columns.Select(c => c == "Role" ? "[Role]" : c));
        var parameters = string.Join(", ", Columns.Select(c => "@" + c));
        await using var command = new SqlCommand($"INSERT INTO audit.AuditEvents ({names}) VALUES ({parameters})", connection, transaction) { CommandTimeout = CommandTimeoutSeconds };
        var p = command.Parameters;
        p.Add(new SqlParameter("@ChainId", SqlDbType.Int) { Value = r.ChainId });
        p.Add(new SqlParameter("@Sequence", SqlDbType.BigInt) { Value = r.Sequence });
        p.Add(new SqlParameter("@EventId", SqlDbType.UniqueIdentifier) { Value = r.EventId });
        p.Add(new SqlParameter("@OccurredAtUtc", SqlDbType.DateTime2) { Scale = 7, Value = r.OccurredAtUtc });
        Text(p, "Category", r.Category, 40);
        Text(p, "EventType", r.EventType, 100);
        Text(p, "Outcome", r.Outcome, 10);
        Text(p, "ReasonCode", r.ReasonCode, 60);
        Text(p, "CorrelationId", r.CorrelationId, 100);
        Text(p, "TraceId", r.TraceId, 64);
        Id(p, "TenantId", r.TenantId);
        Id(p, "ProjectId", r.ProjectId);
        Id(p, "RunId", r.RunId);
        Id(p, "WorkflowId", r.WorkflowId);
        Id(p, "WorkflowVersionId", r.WorkflowVersionId);
        Text(p, "NodeId", r.NodeId, 100);
        Text(p, "PrincipalType", r.PrincipalType, 10);
        Id(p, "ServiceAccountId", r.ServiceAccountId);
        Text(p, "ClientId", r.ClientId, 128);
        Id(p, "UserId", r.UserId);
        Text(p, "PersonaAtTime", r.PersonaAtTime, 200);
        Text(p, "TokenId", r.TokenId, 100);
        Text(p, "TokenIssuer", r.TokenIssuer, 200);
        Text(p, "TokenAudience", r.TokenAudience, 200);
        Text(p, "CallerIp", r.CallerIp, 45);
        Text(p, "ForwardedFor", r.ForwardedFor, 45);
        Text(p, "CallerHostReported", r.CallerHostReported, 255);
        Text(p, "UserAgent", r.UserAgent, 256);
        Text(p, "CalledMachine", r.CalledMachine, 255);
        Num(p, "CalledProcessId", r.CalledProcessId);
        Text(p, "CalledService", r.CalledService, 100);
        Text(p, "CalledServiceVersion", r.CalledServiceVersion, 50);
        Text(p, "CalledEndpoint", r.CalledEndpoint, 300);
        Text(p, "TargetSystem", r.TargetSystem, 100);
        Text(p, "TargetType", r.TargetType, 50);
        Text(p, "ScopeName", r.ScopeName, 100);
        Text(p, "Role", r.Role, 100);
        Id(p, "LeaseId", r.LeaseId);
        Num(p, "RequestedTtlSeconds", r.RequestedTtlSeconds);
        Num(p, "GrantedTtlSeconds", r.GrantedTtlSeconds);
        Text(p, "VaultProvider", r.VaultProvider, 50);
        Num(p, "DurationMs", r.DurationMs);
        p.Add(new SqlParameter("@Attributes", SqlDbType.NVarChar, -1) { Value = r.AttributesJson });
        p.Add(new SqlParameter("@PrevHash", SqlDbType.Binary, 32) { Value = r.PrevHash });
        p.Add(new SqlParameter("@Hash", SqlDbType.Binary, 32) { Value = r.Hash });
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Build a parameterized WHERE from the filters (tenant, category, event type, time window, client, user, outcome, run, project, principal type, cursor).
    /// 2. Read one more row than the page size (page size clamped to 1..200) to learn whether another page exists, newest first.
    /// 3. The next cursor is the last returned row's sequence.
    /// </remarks>
    public async Task<AuditPage> QueryAsync(AuditQuery query, CancellationToken cancellationToken)
    {
        var size = Math.Clamp(query.PageSize, 1, AuditQuery.MaxPageSize);
        var where = new StringBuilder("WHERE ChainId = @chain");
        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand { Connection = connection, CommandTimeout = CommandTimeoutSeconds };
        command.Parameters.Add(new SqlParameter("@chain", SqlDbType.Int) { Value = GlobalChain });
        void Filter(string clause, string name, SqlDbType type, object value, int width = 0)
        {
            where.Append(" AND ").Append(clause);
            command.Parameters.Add(width > 0 ? new SqlParameter(name, type, width) { Value = value } : new SqlParameter(name, type) { Value = value });
        }

        if (query.TenantId is { } tenant)
        {
            Filter("TenantId = @tenant", "@tenant", SqlDbType.UniqueIdentifier, tenant);
        }

        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            Filter("Category = @category", "@category", SqlDbType.NVarChar, query.Category, 40);
        }

        if (!string.IsNullOrWhiteSpace(query.EventType))
        {
            Filter("EventType = @eventType", "@eventType", SqlDbType.NVarChar, query.EventType, 100);
        }

        if (query.FromUtc is { } from)
        {
            where.Append(" AND OccurredAtUtc >= @from");
            command.Parameters.Add(new SqlParameter("@from", SqlDbType.DateTime2) { Scale = 7, Value = from });
        }

        if (query.ToUtc is { } to)
        {
            where.Append(" AND OccurredAtUtc < @to");
            command.Parameters.Add(new SqlParameter("@to", SqlDbType.DateTime2) { Scale = 7, Value = to });
        }

        if (!string.IsNullOrWhiteSpace(query.ClientId))
        {
            Filter("ClientId = @clientId", "@clientId", SqlDbType.NVarChar, query.ClientId, 128);
        }

        if (query.UserId is { } user)
        {
            Filter("UserId = @userId", "@userId", SqlDbType.UniqueIdentifier, user);
        }

        if (query.Outcome is { } outcome)
        {
            Filter("Outcome = @outcome", "@outcome", SqlDbType.NVarChar, outcome.ToString(), 10);
        }

        if (query.RunId is { } run)
        {
            Filter("RunId = @runId", "@runId", SqlDbType.UniqueIdentifier, run);
        }

        if (query.ProjectId is { } project)
        {
            Filter("ProjectId = @projectId", "@projectId", SqlDbType.UniqueIdentifier, project);
        }

        if (query.PrincipalType is { } principalType)
        {
            Filter("PrincipalType = @principalType", "@principalType", SqlDbType.NVarChar, principalType.ToString(), 10);
        }

        if (query.BeforeSequence is { } before)
        {
            Filter("Sequence < @before", "@before", SqlDbType.BigInt, before);
        }

        command.CommandText = $"SELECT TOP ({size + 1}) {SelectList} FROM audit.AuditEvents {where} ORDER BY Sequence DESC";
        var rows = new List<AuditRecord>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                rows.Add(Map(reader));
            }
        }

        var more = rows.Count > size;
        var items = more ? rows.Take(size).ToList() : rows;
        return new AuditPage(items, more ? items[^1].Sequence : null);
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<AuditRecord> ReadChainAsync(int chainId, long? fromSequence, long? toSequence, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(
            $"SELECT {SelectList} FROM audit.AuditEvents WHERE ChainId = @c AND (@from IS NULL OR Sequence >= @from) AND (@to IS NULL OR Sequence <= @to) ORDER BY Sequence",
            connection) { CommandTimeout = 0 };
        command.Parameters.Add(new SqlParameter("@c", SqlDbType.Int) { Value = chainId });
        command.Parameters.Add(new SqlParameter("@from", SqlDbType.BigInt) { Value = (object?)fromSequence ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@to", SqlDbType.BigInt) { Value = (object?)toSequence ?? DBNull.Value });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return Map(reader);
        }
    }

    /// <inheritdoc/>
    public async Task<AuditAnchor?> GetAnchorAsync(int chainId, CancellationToken cancellationToken)
    {
        await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand("SELECT TOP (1) PurgedThroughSequence, PurgedThroughHash FROM audit.AuditPurgeAnchors WHERE ChainId = @c ORDER BY PurgedThroughSequence DESC", connection) { CommandTimeout = CommandTimeoutSeconds };
        command.Parameters.Add(new SqlParameter("@c", SqlDbType.Int) { Value = chainId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? new AuditAnchor(chainId, reader.GetInt64(0), (byte[])reader.GetValue(1)) : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Open a transaction; run audit.PurgeOldEvents (chain lock, old-end delete, anchor row, 30-day floor).
    /// 2. When nothing was purged, commit and return without an event.
    /// 3. Otherwise build the AuditPurged draft and append it in the same transaction (the chain lock is still held by it).
    /// 4. Commit: the deletion, the anchor and the purge event become visible together.
    /// </remarks>
    public async Task<(AuditPurgeResult Result, AuditRecord? PurgeEvent)> PurgeAsync(DateTime cutoffUtc, Func<AuditPurgeResult, AuditRecordDraft> buildEvent, CancellationToken cancellationToken)
    {
        try
        {
            await using var connection = await _connections.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
            await using var command = new SqlCommand("audit.PurgeOldEvents", connection, transaction) { CommandType = CommandType.StoredProcedure, CommandTimeout = 0 };
            command.Parameters.Add(new SqlParameter("@ChainId", SqlDbType.Int) { Value = GlobalChain });
            command.Parameters.Add(new SqlParameter("@CutoffUtc", SqlDbType.DateTime2) { Scale = 7, Value = cutoffUtc });
            var rows = new SqlParameter("@RowsPurged", SqlDbType.BigInt) { Direction = ParameterDirection.Output };
            var from = new SqlParameter("@FromUtc", SqlDbType.DateTime2) { Scale = 7, Direction = ParameterDirection.Output };
            var to = new SqlParameter("@ToUtc", SqlDbType.DateTime2) { Scale = 7, Direction = ParameterDirection.Output };
            var anchorSeq = new SqlParameter("@AnchorSequence", SqlDbType.BigInt) { Direction = ParameterDirection.Output };
            var anchorHash = new SqlParameter("@AnchorHash", SqlDbType.Binary, 32) { Direction = ParameterDirection.Output };
            command.Parameters.AddRange(new[] { rows, from, to, anchorSeq, anchorHash });
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            var count = rows.Value is long l ? l : 0;
            if (count == 0)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return (new AuditPurgeResult(0, null, null, null, null), null);
            }

            var result = new AuditPurgeResult(
                count,
                from.Value as DateTime?,
                to.Value as DateTime?,
                anchorSeq.Value as long?,
                Convert.ToHexString((byte[])anchorHash.Value).ToLowerInvariant());
            var purgeEvent = await AppendCoreAsync(connection, transaction, buildEvent(result), cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (result, purgeEvent);
        }
        catch (AuditWriteException)
        {
            throw;
        }
        catch (Exception ex) when (ex is SqlException or InvalidOperationException or IOException or TimeoutException)
        {
            throw new AuditWriteException(AuditWriteFailure.StoreFailure, "The audit purge failed.", ex);
        }
    }

    /// <summary>Reads one audit.AuditEvents row into a record (every stored column, the hash pair included, so the verifier can recompute the chain).</summary>
    /// <param name="r">The reader positioned on the row.</param>
    /// <returns>The record.</returns>
    private static AuditRecord Map(SqlDataReader r) => new()
    {
        ChainId = r.GetInt32(r.GetOrdinal("ChainId")),
        Sequence = r.GetInt64(r.GetOrdinal("Sequence")),
        EventId = r.GetGuid(r.GetOrdinal("EventId")),
        OccurredAtUtc = DateTime.SpecifyKind(r.GetDateTime(r.GetOrdinal("OccurredAtUtc")), DateTimeKind.Utc),
        Category = r.GetString(r.GetOrdinal("Category")),
        EventType = r.GetString(r.GetOrdinal("EventType")),
        Outcome = r.GetString(r.GetOrdinal("Outcome")),
        ReasonCode = Str(r, "ReasonCode"),
        CorrelationId = Str(r, "CorrelationId"),
        TraceId = Str(r, "TraceId"),
        TenantId = Gid(r, "TenantId"),
        ProjectId = Gid(r, "ProjectId"),
        RunId = Gid(r, "RunId"),
        WorkflowId = Gid(r, "WorkflowId"),
        WorkflowVersionId = Gid(r, "WorkflowVersionId"),
        NodeId = Str(r, "NodeId"),
        PrincipalType = r.GetString(r.GetOrdinal("PrincipalType")),
        ServiceAccountId = Gid(r, "ServiceAccountId"),
        ClientId = Str(r, "ClientId"),
        UserId = Gid(r, "UserId"),
        PersonaAtTime = Str(r, "PersonaAtTime"),
        TokenId = Str(r, "TokenId"),
        TokenIssuer = Str(r, "TokenIssuer"),
        TokenAudience = Str(r, "TokenAudience"),
        CallerIp = Str(r, "CallerIp"),
        ForwardedFor = Str(r, "ForwardedFor"),
        CallerHostReported = Str(r, "CallerHostReported"),
        UserAgent = Str(r, "UserAgent"),
        CalledMachine = Str(r, "CalledMachine"),
        CalledProcessId = Int(r, "CalledProcessId"),
        CalledService = Str(r, "CalledService"),
        CalledServiceVersion = Str(r, "CalledServiceVersion"),
        CalledEndpoint = Str(r, "CalledEndpoint"),
        TargetSystem = Str(r, "TargetSystem"),
        TargetType = Str(r, "TargetType"),
        ScopeName = Str(r, "ScopeName"),
        Role = Str(r, "Role"),
        LeaseId = Gid(r, "LeaseId"),
        RequestedTtlSeconds = Int(r, "RequestedTtlSeconds"),
        GrantedTtlSeconds = Int(r, "GrantedTtlSeconds"),
        VaultProvider = Str(r, "VaultProvider"),
        DurationMs = Int(r, "DurationMs"),
        AttributesJson = r.GetString(r.GetOrdinal("Attributes")),
        PrevHash = (byte[])r.GetValue(r.GetOrdinal("PrevHash")),
        Hash = (byte[])r.GetValue(r.GetOrdinal("Hash")),
    };

    /// <summary>Reads a nullable text column by name.</summary>
    /// <param name="r">The reader.</param>
    /// <param name="name">The column.</param>
    /// <returns>The value, or null for DBNull.</returns>
    private static string? Str(SqlDataReader r, string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : r.GetString(r.GetOrdinal(name));

    /// <summary>Reads a nullable uniqueidentifier column by name.</summary>
    /// <param name="r">The reader.</param>
    /// <param name="name">The column.</param>
    /// <returns>The value, or null for DBNull.</returns>
    private static Guid? Gid(SqlDataReader r, string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : r.GetGuid(r.GetOrdinal(name));

    /// <summary>Reads a nullable int column by name.</summary>
    /// <param name="r">The reader.</param>
    /// <param name="name">The column.</param>
    /// <returns>The value, or null for DBNull.</returns>
    private static int? Int(SqlDataReader r, string name) => r.IsDBNull(r.GetOrdinal(name)) ? null : r.GetInt32(r.GetOrdinal(name));

    /// <summary>Adds a typed NVARCHAR parameter of the column's width (DBNull for null), so values are never concatenated into the SQL text.</summary>
    /// <param name="p">The command's parameters.</param>
    /// <param name="name">The column name (the parameter is @name).</param>
    /// <param name="value">The value, already cleaned and truncated by the draft factory.</param>
    /// <param name="size">The column width.</param>
    private static void Text(SqlParameterCollection p, string name, string? value, int size) =>
        p.Add(new SqlParameter("@" + name, SqlDbType.NVarChar, size) { Value = (object?)value ?? DBNull.Value });

    /// <summary>Adds a typed UNIQUEIDENTIFIER parameter (DBNull for null).</summary>
    /// <param name="p">The command's parameters.</param>
    /// <param name="name">The column name (the parameter is @name).</param>
    /// <param name="value">The id, or null.</param>
    private static void Id(SqlParameterCollection p, string name, Guid? value) =>
        p.Add(new SqlParameter("@" + name, SqlDbType.UniqueIdentifier) { Value = (object?)value ?? DBNull.Value });

    /// <summary>Adds a typed INT parameter (DBNull for null).</summary>
    /// <param name="p">The command's parameters.</param>
    /// <param name="name">The column name (the parameter is @name).</param>
    /// <param name="value">The number, or null.</param>
    private static void Num(SqlParameterCollection p, string name, int? value) =>
        p.Add(new SqlParameter("@" + name, SqlDbType.Int) { Value = (object?)value ?? DBNull.Value });
}
