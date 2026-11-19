// File: SqlCredentialHostListStore.cs
// The SQL store behind the Admin routes (threat model connection-wizard.md section 5.1.3; migration 0053): list catalog scopes with the tenant's binding state, add a Pending
// entry, approve under UPDLOCK, delete. Every query is parameterised with an explicit SqlDbType; every statement filters by the caller's tenant, so an entry of another tenant
// is indistinguishable from a missing one (same NotFound). The database enforces the rest (adder <> approver CHECK, 50 per scope trigger, FK to the platform catalog).
// Error numbers mapped: 2627/2601 unique (HOST_EXISTS), 50482 limit (HOST_LIMIT_REACHED), 547 foreign key (SCOPE_UNKNOWN) or the approval CHECK (MAKER_CHECKER).

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Data.SqlClient;
using System.Data;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>SQL Server implementation of <see cref="ICredentialHostListStore"/>.</summary>
public sealed class SqlCredentialHostListStore : ICredentialHostListStore
{
    private const string EntryColumns = "EntryId, TenantId, TargetType, ScopeName, HostPattern, Port, Status, AddedBy, AddedAt, ApprovedBy, ApprovedAt, RowVersion";

    private readonly Func<string> _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">Resolves the host's platform connection string at use time.</param>
    public SqlCredentialHostListStore(Func<string> connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    /// <remarks>Steps: read the catalog scopes left-joined to this tenant's bindings with the active-connection count; read the tenant's entries; group; sort unbound-and-used first.</remarks>
    public async Task<IReadOnlyList<CredentialScopeView>> ListScopesAsync(Guid tenantId, string? targetType, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT s.TargetType, s.ScopeName,
       CASE WHEN b.ScopeName IS NULL THEN 0 ELSE 1 END AS IsBound,
       (SELECT COUNT(*) FROM connectors.ConnectionRevisions r
         WHERE r.TenantId = @TenantId AND r.Status = N'Active' AND r.CredentialTargetType = s.TargetType AND r.CredentialScopeName = s.ScopeName) AS ActiveUse
FROM registry.AllowedCredentialScopes s
LEFT JOIN security.CredentialScopeHostBindings b ON b.TenantId = @TenantId AND b.TargetType = s.TargetType AND b.ScopeName = s.ScopeName
WHERE @TargetType IS NULL OR s.TargetType = @TargetType;
SELECT " + EntryColumns + @" FROM security.CredentialScopeAllowedHosts WHERE TenantId = @TenantId ORDER BY AddedAt;";
        command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@TargetType", SqlDbType.NVarChar, 50) { Value = (object?)targetType ?? DBNull.Value });

        var scopes = new List<(string Type, string Scope, bool Bound, int Use)>();
        var entries = new List<CredentialHostEntryRecord>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                scopes.Add((reader.GetString(0), reader.GetString(1), reader.GetInt32(2) == 1, reader.GetInt32(3)));
            }

            await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (Read(reader) is { } entry)
                {
                    entries.Add(entry);
                }
            }
        }

        return scopes
            .Select(s => new CredentialScopeView(
                s.Type, s.Scope, s.Bound,
                entries.Where(e => string.Equals(e.TargetType, s.Type, StringComparison.OrdinalIgnoreCase) && string.Equals(e.ScopeName, s.Scope, StringComparison.OrdinalIgnoreCase)).ToList(),
                s.Use))
            .OrderBy(v => v.IsBound ? 1 : 0)
            .ThenByDescending(v => v.IsBound ? 0 : v.ActiveConnectionCount)
            .ThenBy(v => v.TargetType, StringComparer.Ordinal)
            .ThenBy(v => v.ScopeName, StringComparer.Ordinal)
            .ToList();
    }

    /// <inheritdoc/>
    public async Task<bool> ScopeInCatalogAsync(string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = @TargetType AND ScopeName = @ScopeName;";
        command.Parameters.Add(new SqlParameter("@TargetType", SqlDbType.NVarChar, 50) { Value = targetType });
        command.Parameters.Add(new SqlParameter("@ScopeName", SqlDbType.NVarChar, 100) { Value = scopeName });
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <inheritdoc/>
    public async Task<int> CountEntriesAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM security.CredentialScopeAllowedHosts WHERE TenantId = @TenantId AND TargetType = @TargetType AND ScopeName = @ScopeName;";
        AddScope(command, tenantId, targetType, scopeName);
        return (int)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0);
    }

    /// <inheritdoc/>
    public async Task<bool> EntryExistsAsync(Guid tenantId, string targetType, string scopeName, CredentialHostPattern pattern, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT 1 FROM security.CredentialScopeAllowedHosts
WHERE TenantId = @TenantId AND TargetType = @TargetType AND ScopeName = @ScopeName AND HostPattern = @HostPattern AND Port = @Port;";
        AddScope(command, tenantId, targetType, scopeName);
        command.Parameters.Add(new SqlParameter("@HostPattern", SqlDbType.NVarChar, 253) { Value = pattern.Name });
        command.Parameters.Add(new SqlParameter("@Port", SqlDbType.Int) { Value = pattern.Port });
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: INSERT the Pending row with the service's entry id; map unique, limit and foreign-key errors to their codes; read the row back for its row version.</remarks>
    public async Task<CredentialHostEntryRecord> InsertPendingAsync(Guid entryId, Guid tenantId, string targetType, string scopeName, CredentialHostPattern pattern, Guid addedBy, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
INSERT INTO security.CredentialScopeAllowedHosts (EntryId, TenantId, TargetType, ScopeName, HostPattern, Port, IsWildcard, Status, AddedBy)
VALUES (@EntryId, @TenantId, @TargetType, @ScopeName, @HostPattern, @Port, @IsWildcard, N'Pending', @AddedBy);
SELECT " + EntryColumns + " FROM security.CredentialScopeAllowedHosts WHERE EntryId = @EntryId;";
        AddScope(command, tenantId, targetType, scopeName);
        command.Parameters.Add(new SqlParameter("@EntryId", SqlDbType.UniqueIdentifier) { Value = entryId });
        command.Parameters.Add(new SqlParameter("@HostPattern", SqlDbType.NVarChar, 253) { Value = pattern.Name });
        command.Parameters.Add(new SqlParameter("@Port", SqlDbType.Int) { Value = pattern.Port });
        command.Parameters.Add(new SqlParameter("@IsWildcard", SqlDbType.Bit) { Value = pattern.IsWildcard });
        command.Parameters.Add(new SqlParameter("@AddedBy", SqlDbType.UniqueIdentifier) { Value = addedBy });
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) && Read(reader) is { } stored
                ? stored
                : throw new InvalidOperationException("The inserted entry could not be read back.");
        }
        catch (SqlException ex) when (ex.Number is 2627 or 2601)
        {
            throw new CredentialHostException(CredentialHostErrorKind.Conflict, "HOST_EXISTS", "That host and port are already on the list.");
        }
        catch (SqlException ex) when (ex.Number == 50482)
        {
            throw new CredentialHostException(CredentialHostErrorKind.Conflict, "HOST_LIMIT_REACHED", "A credential scope can hold at most 50 allowed hosts.");
        }
        catch (SqlException ex) when (ex.Number == 547)
        {
            throw new CredentialHostException(CredentialHostErrorKind.NotFound, "SCOPE_UNKNOWN", "That credential scope is not on this platform's list.");
        }
    }

    /// <inheritdoc/>
    public async Task<CredentialHostEntryRecord?> FindEntryAsync(Guid tenantId, Guid entryId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        return await FindAsync(connection, null, tenantId, entryId, forUpdate: false, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: begin a transaction; read the entry WITH (UPDLOCK, ROWLOCK) in the caller's tenant (NotFound); compare the row version (Conflict STALE); require Pending
    /// (Conflict ENTRY_NOT_PENDING); refuse the adder (MakerChecker); run the validator on the locked row; UPDATE to Active (the trigger binds the scope on the first approval);
    /// commit; read the row back.
    /// </remarks>
    public async Task<CredentialHostEntryRecord> ApproveAsync(Guid tenantId, Guid entryId, Guid approvedBy, string expectedRowVersion, Func<CredentialHostEntryRecord, string?> validate, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var locked = await FindAsync(connection, transaction, tenantId, entryId, forUpdate: true, cancellationToken).ConfigureAwait(false)
            ?? throw new CredentialHostException(CredentialHostErrorKind.NotFound, "ENTRY_NOT_FOUND", "The requested item was not found.");
        if (!string.Equals(locked.RowVersion, expectedRowVersion, StringComparison.OrdinalIgnoreCase))
        {
            throw new CredentialHostException(CredentialHostErrorKind.Conflict, "STALE", "The entry changed since it was read; reload and review it again.");
        }

        if (!string.Equals(locked.Status, "Pending", StringComparison.Ordinal))
        {
            throw new CredentialHostException(CredentialHostErrorKind.Conflict, "ENTRY_NOT_PENDING", "Only a Pending entry can be approved.");
        }

        if (locked.AddedBy == approvedBy)
        {
            throw new CredentialHostException(CredentialHostErrorKind.MakerChecker, "MAKER_CHECKER", "The person who added a host cannot approve it: a different person with the credential-hosts permission must.");
        }

        if (validate(locked) is { } refusal)
        {
            throw new CredentialHostException(CredentialHostErrorKind.Validation, refusal, "That host is no longer on this platform's network list, so it cannot be approved.");
        }

        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = @"UPDATE security.CredentialScopeAllowedHosts SET Status = N'Active', ApprovedBy = @ApprovedBy, ApprovedAt = SYSUTCDATETIME()
WHERE EntryId = @EntryId AND TenantId = @TenantId AND Status = N'Pending';";
            update.Parameters.Add(new SqlParameter("@ApprovedBy", SqlDbType.UniqueIdentifier) { Value = approvedBy });
            update.Parameters.Add(new SqlParameter("@EntryId", SqlDbType.UniqueIdentifier) { Value = entryId });
            update.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
            try
            {
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                {
                    throw new CredentialHostException(CredentialHostErrorKind.Conflict, "STALE", "The entry changed since it was read; reload and review it again.");
                }
            }
            catch (SqlException ex) when (ex.Number == 547)
            {
                throw new CredentialHostException(CredentialHostErrorKind.MakerChecker, "MAKER_CHECKER", "The person who added a host cannot approve it: a different person with the credential-hosts permission must.");
            }
        }

        var approved = await FindAsync(connection, transaction, tenantId, entryId, forUpdate: false, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The approved entry could not be read back.");
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return approved;
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteAsync(Guid tenantId, Guid entryId, string? expectedRowVersion, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = expectedRowVersion is null
            ? "DELETE FROM security.CredentialScopeAllowedHosts WHERE EntryId = @EntryId AND TenantId = @TenantId;"
            : "DELETE FROM security.CredentialScopeAllowedHosts WHERE EntryId = @EntryId AND TenantId = @TenantId AND RowVersion = @RowVersion;";
        command.Parameters.Add(new SqlParameter("@EntryId", SqlDbType.UniqueIdentifier) { Value = entryId });
        command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
        if (expectedRowVersion is not null)
        {
            command.Parameters.Add(new SqlParameter("@RowVersion", SqlDbType.Binary, 8) { Value = Convert.FromHexString(expectedRowVersion) });
        }

        var deleted = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        if (!deleted && expectedRowVersion is not null && await FindEntryAsync(tenantId, entryId, cancellationToken).ConfigureAwait(false) is not null)
        {
            throw new CredentialHostException(CredentialHostErrorKind.Conflict, "STALE", "The entry changed since it was read; reload and review it again.");
        }

        return deleted;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one DELETE restricted to the caller's tenant, to Status Pending and to AddedAt before the cutoff, so a row approved or re-added in between is never removed (WA-F04); the row count says whether it went.</remarks>
    public async Task<bool> DeleteExpiredPendingAsync(Guid tenantId, Guid entryId, DateTime cutoffUtc, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM security.CredentialScopeAllowedHosts WHERE EntryId = @EntryId AND TenantId = @TenantId AND Status = N'Pending' AND AddedAt < @Cutoff;";
        command.Parameters.Add(new SqlParameter("@EntryId", SqlDbType.UniqueIdentifier) { Value = entryId });
        command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@Cutoff", SqlDbType.DateTime2) { Value = cutoffUtc });
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<CredentialHostEntryRecord>> FindExpiredPendingAsync(Guid tenantId, DateTime cutoffUtc, int take, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TOP (@Take) " + EntryColumns + " FROM security.CredentialScopeAllowedHosts WHERE TenantId = @TenantId AND Status = N'Pending' AND AddedAt < @Cutoff ORDER BY AddedAt;";
        command.Parameters.Add(new SqlParameter("@Take", SqlDbType.Int) { Value = take });
        command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@Cutoff", SqlDbType.DateTime2) { Value = cutoffUtc });
        var list = new List<CredentialHostEntryRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (Read(reader) is { } entry)
            {
                list.Add(entry);
            }
        }

        return list;
    }

    /// <summary>Opens a connection with the host's platform connection string, resolved at use time.</summary>
    private async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Adds the tenant, target type and scope name parameters (explicit SQL types) to a command.</summary>
    private static void AddScope(SqlCommand command, Guid tenantId, string targetType, string scopeName)
    {
        command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@TargetType", SqlDbType.NVarChar, 50) { Value = targetType });
        command.Parameters.Add(new SqlParameter("@ScopeName", SqlDbType.NVarChar, 100) { Value = scopeName });
    }

    /// <summary>Reads one entry of the tenant, optionally WITH (UPDLOCK, ROWLOCK) inside a transaction; null when it is missing or foreign.</summary>
    private static async Task<CredentialHostEntryRecord?> FindAsync(SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid entryId, bool forUpdate, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT " + EntryColumns + " FROM security.CredentialScopeAllowedHosts" + (forUpdate ? " WITH (UPDLOCK, ROWLOCK)" : string.Empty) + " WHERE EntryId = @EntryId AND TenantId = @TenantId;";
        command.Parameters.Add(new SqlParameter("@EntryId", SqlDbType.UniqueIdentifier) { Value = entryId });
        command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    /// <summary>Maps the current row (columns in <see cref="EntryColumns"/> order) to a record; a stored pattern that no longer normalises is skipped (null).</summary>
    private static CredentialHostEntryRecord? Read(SqlDataReader reader)
    {
        var targetType = reader.GetString(2);
        var parsed = CredentialHostNormalizer.FromEntry(reader.GetString(4), reader.GetInt32(5), targetType);
        if (!parsed.IsOk)
        {
            return null;
        }

        return new CredentialHostEntryRecord(
            reader.GetGuid(0), reader.GetGuid(1), targetType, reader.GetString(3), parsed.Value!, reader.GetString(6),
            reader.GetGuid(7), reader.GetDateTime(8), reader.IsDBNull(9) ? null : reader.GetGuid(9), reader.IsDBNull(10) ? null : reader.GetDateTime(10),
            Convert.ToHexString((byte[])reader.GetValue(11)).ToLowerInvariant());
    }
}
