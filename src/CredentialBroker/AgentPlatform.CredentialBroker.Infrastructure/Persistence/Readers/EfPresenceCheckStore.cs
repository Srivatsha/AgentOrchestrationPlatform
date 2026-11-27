// File: EfPresenceCheckStore.cs
// The real IPresenceCheckStore (build-project-connections R3-B3; security amendments SE-R02, SE-R03): parameterised SQL over security.CredentialPresenceChecks (migration 0071) through the Broker's
// DbContext connection. The Broker's database principal is a member of app_role (the security schema grant) and runner_restrictions (migration 0071: DENY INSERT, DELETE and DENY UPDATE on the key
// columns), so it can UPDATE only Status, Result, CheckedAt and ClaimedAt: it can claim and answer a row and can never create, re-key or delete one.
//   * Claim: one atomic statement, a CTE that selects the oldest unclaimed Pending rows WITH (UPDLOCK, READPAST, ROWLOCK) and an UPDATE of the CTE that sets ClaimedAt and OUTPUTs the rows, so two
//     Brokers never take the same row and a locked row is skipped, never waited for.
//   * Stale close: Pending rows older than the limit become Failed / Unknown (a claimed row that never finished included), so the one-Pending-per-pair index is never blocked for long.
//   * Re-validation (SE-R03): both segments pass CredentialSecretNaming's one-segment rule, the tenant has a security.TenantCredentialScopes row for the pair and the requester is a user of that tenant.
//   * Complete and Fail are conditional on Status = Pending, so a row the stale close already ended is never overwritten.
// Nothing here reads or writes a vault entry name, a path or a value.

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using System.Data;
using System.Data.Common;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.Secrets.Domain;

using Microsoft.EntityFrameworkCore;

/// <summary>Claims, answers and closes queued vault presence checks.</summary>
public sealed class EfPresenceCheckStore : IPresenceCheckStore
{
    private readonly CredentialBrokerDbContext _db;

    /// <summary>Creates the store.</summary>
    /// <param name="db">The Broker's DbContext (its connection reads and updates the platform database).</param>
    public EfPresenceCheckStore(CredentialBrokerDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one UPDATE of every Pending row whose RequestedAt is older than the limit: Status Failed, Result Unknown, CheckedAt now.</remarks>
    public async Task<int> CloseStaleAsync(TimeSpan olderThan, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            @"UPDATE security.CredentialPresenceChecks SET [Status] = N'Failed', Result = N'Unknown', CheckedAt = SYSUTCDATETIME()
              WHERE [Status] = N'Pending' AND RequestedAt < DATEADD(SECOND, -@Seconds, SYSUTCDATETIME());",
            cancellationToken,
            ("@Seconds", SqlDbType.Int, (int)Math.Max(1, olderThan.TotalSeconds))).ConfigureAwait(false);

    /// <inheritdoc/>
    /// <remarks>Steps: CTE of the oldest unclaimed Pending rows with UPDLOCK, READPAST, ROWLOCK; UPDATE the CTE setting ClaimedAt; OUTPUT the claimed rows.</remarks>
    public async Task<IReadOnlyList<PresenceCheckClaim>> ClaimAsync(int batchSize, CancellationToken cancellationToken)
    {
        var rows = new List<PresenceCheckClaim>();
        await WithConnectionAsync(
            async connection =>
            {
                await using var command = connection.CreateCommand();
                command.CommandText = @"
WITH next AS (
    SELECT TOP (@Batch) CheckId, TenantId, TargetType, ScopeName, RequestedBy, RequestedAt, ClaimedAt
    FROM security.CredentialPresenceChecks WITH (UPDLOCK, READPAST, ROWLOCK)
    WHERE [Status] = N'Pending' AND ClaimedAt IS NULL
    ORDER BY RequestedAt)
UPDATE next SET ClaimedAt = SYSUTCDATETIME()
OUTPUT inserted.CheckId, inserted.TenantId, inserted.TargetType, inserted.ScopeName, inserted.RequestedBy, inserted.RequestedAt;";
                Add(command, "@Batch", SqlDbType.Int, Math.Clamp(batchSize, 1, 100));
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    rows.Add(new PresenceCheckClaim(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetGuid(4), reader.GetDateTime(5)));
                }
            },
            cancellationToken).ConfigureAwait(false);
        return rows.OrderBy(r => r.RequestedAt).ToList();
    }

    /// <inheritdoc/>
    /// <remarks>Steps: both segments must pass the one-segment rule (no database call otherwise); then one query: the tenant's registry row for the pair exists AND the requester is a user of the tenant.</remarks>
    public async Task<bool> IsValidAsync(PresenceCheckClaim claim, CancellationToken cancellationToken)
    {
        if (!CredentialSecretNaming.IsValidSegment(claim.TargetType) || !CredentialSecretNaming.IsValidSegment(claim.ScopeName))
        {
            return false;
        }

        var valid = false;
        await WithConnectionAsync(
            async connection =>
            {
                await using var command = connection.CreateCommand();
                command.CommandText = @"
SELECT CASE WHEN EXISTS (SELECT 1 FROM security.TenantCredentialScopes WHERE TenantId = @T AND TargetType = @Target AND ScopeName = @Scope)
             AND EXISTS (SELECT 1 FROM tenancy.TenantUsers WHERE TenantId = @T AND UserId = @U) THEN 1 ELSE 0 END;";
                Add(command, "@T", SqlDbType.UniqueIdentifier, claim.TenantId);
                Add(command, "@Target", SqlDbType.NVarChar, claim.TargetType, 50);
                Add(command, "@Scope", SqlDbType.NVarChar, claim.ScopeName, 40);
                Add(command, "@U", SqlDbType.UniqueIdentifier, claim.RequestedBy);
                valid = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false)) == 1;
            },
            cancellationToken).ConfigureAwait(false);
        return valid;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: UPDATE the row to Done with the result and CheckedAt now, only while it is still Pending.</remarks>
    public async Task<bool> CompleteAsync(Guid checkId, PresenceResult result, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            "UPDATE security.CredentialPresenceChecks SET [Status] = N'Done', Result = @Result, CheckedAt = SYSUTCDATETIME() WHERE CheckId = @Id AND [Status] = N'Pending';",
            cancellationToken,
            ("@Result", SqlDbType.NVarChar, result.ToString()),
            ("@Id", SqlDbType.UniqueIdentifier, checkId)).ConfigureAwait(false) == 1;

    /// <inheritdoc/>
    /// <remarks>Steps: UPDATE the row to Failed / Unknown with CheckedAt now, only while it is still Pending.</remarks>
    public async Task<bool> FailAsync(Guid checkId, CancellationToken cancellationToken) =>
        await ExecuteAsync(
            "UPDATE security.CredentialPresenceChecks SET [Status] = N'Failed', Result = N'Unknown', CheckedAt = SYSUTCDATETIME() WHERE CheckId = @Id AND [Status] = N'Pending';",
            cancellationToken,
            ("@Id", SqlDbType.UniqueIdentifier, checkId)).ConfigureAwait(false) == 1;

    /// <summary>Runs one parameterised statement and returns the affected row count.</summary>
    /// <param name="sql">The constant statement.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <param name="parameters">The parameters (name, type, value).</param>
    /// <returns>The rows affected.</returns>
    private async Task<int> ExecuteAsync(string sql, CancellationToken cancellationToken, params (string Name, SqlDbType Type, object Value)[] parameters)
    {
        var affected = 0;
        await WithConnectionAsync(
            async connection =>
            {
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                foreach (var (name, type, value) in parameters)
                {
                    Add(command, name, type, value);
                }

                affected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
        return affected;
    }

    /// <summary>Opens the context's connection for the body and closes it again.</summary>
    /// <param name="body">The work.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    private async Task WithConnectionAsync(Func<DbConnection, Task> body, CancellationToken cancellationToken)
    {
        await _db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await body(_db.Database.GetDbConnection()).ConfigureAwait(false);
        }
        finally
        {
            await _db.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Adds a typed parameter to a command.</summary>
    /// <param name="command">The command.</param>
    /// <param name="name">The parameter name.</param>
    /// <param name="type">The SQL type.</param>
    /// <param name="value">The value.</param>
    /// <param name="size">The size of a text parameter, or 0.</param>
    private static void Add(DbCommand command, string name, SqlDbType type, object value, int size = 0)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        if (parameter is Microsoft.Data.SqlClient.SqlParameter sql)
        {
            sql.SqlDbType = type;
            if (size > 0)
            {
                sql.Size = size;
            }
        }

        command.Parameters.Add(parameter);
    }
}
