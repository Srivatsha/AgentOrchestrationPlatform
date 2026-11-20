// File: SqlIntakeRunnerStores.cs
// The Runner's SQL stores of email intake (threat model 5.5; controls EI-C04, EI-C29, EI-C30, EI-C31, EI-C33, EI-C41): raw parameterised SQL with explicit SqlDbType,
// no string-built SQL, every statement scoped by ids the Runner read itself.
//   * SqlIntakeRunnerStore: running intakes, the Active Mailbox revision with its details, cycle rows, pause, mailbox state.
//   * SqlIntakeMessageStore: the insert-first claim (a duplicate key reads the existing row; a stale or released claim is taken over with a new token and
//     Attempts + 1), the content-hash and Message-ID lookups, the atomic Stored commit (lease re-checked and the required audit written INSIDE the transaction,
//     rowcount fencing on the claim token), settle, release, abandon and the server-mark bookkeeping.
//   * SqlIntakeRateLimiter: per-tenant minute and hour windows under UPDLOCK/HOLDLOCK, so concurrent Runners share the same budget.

using System.Data;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.EmailIntake.Infrastructure;

/// <summary>Small helpers shared by the SQL stores.</summary>
internal static class Sql
{
    /// <summary>Adds a typed parameter.</summary>
    public static void Add(this SqlCommand command, string name, SqlDbType type, object? value, int size = 0)
    {
        var parameter = size > 0 ? new SqlParameter(name, type, size) : new SqlParameter(name, type);
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }

    /// <summary>Opens a connection.</summary>
    public static async Task<SqlConnection> OpenAsync(Func<string> connectionString, CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(connectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Reads a nullable string.</summary>
    public static string? NullableString(this SqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    /// <summary>Reads a nullable DateTime as UTC.</summary>
    public static DateTime? NullableDate(this SqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : DateTime.SpecifyKind(reader.GetDateTime(ordinal), DateTimeKind.Utc);

    /// <summary>Reads a nullable Guid.</summary>
    public static Guid? NullableGuid(this SqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetGuid(ordinal);

    /// <summary>True for a unique-key violation.</summary>
    public static bool IsDuplicateKey(SqlException ex) => ex.Number is 2601 or 2627;
}

/// <summary>The Runner's intake store.</summary>
public sealed class SqlIntakeRunnerStore : IIntakeRunnerStore
{
    private const string IntakeColumns = @"IntakeId, TenantId, ProjectId, ConnectionId, Status, Folder, ProcessedAction, MoveFolder, FromFilter, SubjectContains, HasAttachment,
PollIntervalSeconds, MaxMessagesPerCycle, AllowedKinds, LastCycleAt";

    private readonly Func<string> _connectionString;
    private readonly string _instance = $"{Environment.MachineName}:{Environment.ProcessId}";

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform connection string.</param>
    public SqlIntakeRunnerStore(Func<string> connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    public async Task<IReadOnlyList<RunnerIntake>> ListRunningAsync(CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT " + IntakeColumns + " FROM intake.Intakes WHERE Status = N'Running';";
        return await ReadIntakesAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<RunnerIntake?> FindAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT " + IntakeColumns + " FROM intake.Intakes WHERE TenantId = @TenantId AND IntakeId = @IntakeId;";
        command.Add("@TenantId", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@IntakeId", SqlDbType.UniqueIdentifier, intakeId);
        return (await ReadIntakesAsync(command, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
    }

    /// <inheritdoc/>
    /// <remarks>Steps: join the connection (not archived) to its ACTIVE revision (Status Active and equal to ActiveRevisionId) and that revision's mailbox details.</remarks>
    public async Task<MailboxConnectionView?> FindActiveConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT c.ConnectionId, r.RevisionId, r.CredentialTargetType, r.CredentialScopeName, d.Protocol, d.ServerName, d.Port, d.SecurityMode, d.MailboxAddress
FROM connectors.Connections c
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = c.ConnectionId AND r.RevisionId = c.ActiveRevisionId AND r.Status = N'Active' AND r.TenantId = c.TenantId
JOIN connectors.MailboxConnectionDetails d ON d.TenantId = c.TenantId AND d.ConnectionId = c.ConnectionId AND d.RevisionId = r.RevisionId
WHERE c.TenantId = @TenantId AND c.ConnectionId = @ConnectionId AND c.ArchivedAt IS NULL;";
        command.Add("@TenantId", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@ConnectionId", SqlDbType.UniqueIdentifier, connectionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) || reader.IsDBNull(2) || reader.IsDBNull(3))
        {
            return null;
        }

        return new MailboxConnectionView(
            reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3),
            new MailboxTarget(reader.GetString(4), reader.NullableString(5), reader.GetInt32(6), reader.NullableString(7), reader.NullableString(8)));
    }

    /// <inheritdoc/>
    public async Task<Guid> StartCycleAsync(RunnerIntake intake, CancellationToken cancellationToken)
    {
        var cycleId = Guid.NewGuid();
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
INSERT INTO intake.IntakeCycles (IntakeCycleId, TenantId, IntakeId, Status, RunnerInstance) VALUES (@CycleId, @TenantId, @IntakeId, N'Running', @Instance);
UPDATE intake.Intakes SET LastCycleAt = SYSUTCDATETIME() WHERE TenantId = @TenantId AND IntakeId = @IntakeId;";
        command.Add("@CycleId", SqlDbType.UniqueIdentifier, cycleId);
        command.Add("@TenantId", SqlDbType.UniqueIdentifier, intake.TenantId);
        command.Add("@IntakeId", SqlDbType.UniqueIdentifier, intake.IntakeId);
        command.Add("@Instance", SqlDbType.NVarChar, _instance, 100);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return cycleId;
    }

    /// <inheritdoc/>
    public async Task FinishCycleAsync(Guid cycleId, string resultCode, IntakeCycleCounts counts, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE intake.IntakeCycles SET Status = N'Completed', CompletedAt = SYSUTCDATETIME(), ResultCode = @Code, Listed = @Listed, StoredCount = @Stored, RefusedCount = @Refused, SkippedCount = @Skipped
WHERE IntakeCycleId = @CycleId AND Status = N'Running';";
        command.Add("@CycleId", SqlDbType.UniqueIdentifier, cycleId);
        command.Add("@Code", SqlDbType.NVarChar, resultCode.Length > 40 ? resultCode[..40] : resultCode, 40);
        command.Add("@Listed", SqlDbType.Int, counts.Listed);
        command.Add("@Stored", SqlDbType.Int, counts.Stored);
        command.Add("@Refused", SqlDbType.Int, counts.Refused);
        command.Add("@Skipped", SqlDbType.Int, counts.Skipped);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<bool> PauseAsync(Guid tenantId, Guid intakeId, string reason, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE intake.Intakes SET Status = N'Paused', PausedReason = @Reason, UpdatedAt = SYSUTCDATETIME()
WHERE TenantId = @TenantId AND IntakeId = @IntakeId AND Status = N'Running';";
        command.Add("@TenantId", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@IntakeId", SqlDbType.UniqueIdentifier, intakeId);
        command.Add("@Reason", SqlDbType.NVarChar, reason.Length > 40 ? reason[..40] : reason, 40);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task<IntakeMailboxState?> GetMailboxStateAsync(Guid intakeId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT UidValidity, HighestUid, ConsecutiveFailures FROM intake.IntakeMailboxState WHERE IntakeId = @IntakeId;";
        command.Add("@IntakeId", SqlDbType.UniqueIdentifier, intakeId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? new IntakeMailboxState(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt32(2)) : null;
    }

    /// <inheritdoc/>
    public async Task ResetMailboxStateAsync(Guid intakeId, long uidValidity, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE intake.IntakeMailboxState WITH (UPDLOCK, HOLDLOCK) SET UidValidity = @UidValidity, HighestUid = 0, UpdatedAt = SYSUTCDATETIME() WHERE IntakeId = @IntakeId;
IF @@ROWCOUNT = 0
    INSERT INTO intake.IntakeMailboxState (IntakeId, UidValidity, HighestUid) VALUES (@IntakeId, @UidValidity, 0);";
        command.Add("@IntakeId", SqlDbType.UniqueIdentifier, intakeId);
        command.Add("@UidValidity", SqlDbType.BigInt, uidValidity);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<int> RecordCycleOutcomeAsync(Guid intakeId, bool failed, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE intake.IntakeMailboxState SET ConsecutiveFailures = CASE WHEN @Failed = 1 THEN ConsecutiveFailures + 1 ELSE 0 END, UpdatedAt = SYSUTCDATETIME()
OUTPUT inserted.ConsecutiveFailures WHERE IntakeId = @IntakeId;
IF @@ROWCOUNT = 0
BEGIN
    INSERT INTO intake.IntakeMailboxState (IntakeId, UidValidity, HighestUid, ConsecutiveFailures) VALUES (@IntakeId, 0, 0, CASE WHEN @Failed = 1 THEN 1 ELSE 0 END);
    SELECT CASE WHEN @Failed = 1 THEN 1 ELSE 0 END;
END";
        command.Add("@IntakeId", SqlDbType.UniqueIdentifier, intakeId);
        command.Add("@Failed", SqlDbType.Bit, failed);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) ?? 0, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Reads intake rows.</summary>
    private static async Task<IReadOnlyList<RunnerIntake>> ReadIntakesAsync(SqlCommand command, CancellationToken cancellationToken)
    {
        var list = new List<RunnerIntake>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new RunnerIntake(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetGuid(3), reader.GetString(4),
                new IntakeSettings(reader.GetString(5), reader.GetString(6), reader.NullableString(7), reader.NullableString(8), reader.NullableString(9), reader.GetBoolean(10), reader.GetInt32(11), reader.GetInt32(12)),
                reader.NullableString(13), reader.NullableDate(14)));
        }

        return list;
    }
}

/// <summary>The intake message store.</summary>
public sealed class SqlIntakeMessageStore : IIntakeMessageStore
{
    private const string KeyPredicate = @"IntakeId = @IntakeId AND ((@Provider IS NULL AND ProviderMessageId IS NULL AND UidValidity = @UidValidity AND Uid = @Uid) OR (@Provider IS NOT NULL AND ProviderMessageId = @Provider))";

    private readonly Func<string> _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform connection string.</param>
    public SqlIntakeMessageStore(Func<string> connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. INSERT a Claimed row with the token (Attempts 1): success is Claimed.
    /// 2. A duplicate key: take over a Claimed row whose token is NULL (released) or whose claim is older than five minutes (new token, Attempts + 1): TakenOver.
    /// 3. Otherwise read the row: still Claimed (a fresh claim of another Runner) is Busy; any other state is Settled with its server-mark flag.
    /// </remarks>
    public async Task<ClaimResult> ClaimAsync(IntakeMessageKey key, Guid claimToken, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var messageId = Guid.NewGuid();
        try
        {
            await using var insert = connection.CreateCommand();
            insert.CommandText = @"
INSERT INTO intake.Messages (MessageId, TenantId, ProjectId, IntakeId, UidValidity, Uid, ProviderMessageId, State, ClaimToken, ClaimedAt, Attempts)
VALUES (@MessageId, @TenantId, @ProjectId, @IntakeId, @UidValidity, @Uid, @Provider, N'Claimed', @Token, SYSUTCDATETIME(), 1);";
            insert.Add("@MessageId", SqlDbType.UniqueIdentifier, messageId);
            insert.Add("@TenantId", SqlDbType.UniqueIdentifier, key.TenantId);
            insert.Add("@ProjectId", SqlDbType.UniqueIdentifier, key.ProjectId);
            AddKey(insert, key);
            insert.Add("@Token", SqlDbType.UniqueIdentifier, claimToken);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return new ClaimResult(ClaimKind.Claimed, messageId, 1, IntakeMessageStates.Claimed, false);
        }
        catch (SqlException ex) when (Sql.IsDuplicateKey(ex))
        {
        }

        await using (var takeover = connection.CreateCommand())
        {
            takeover.CommandText = @"
UPDATE intake.Messages SET ClaimToken = @Token, ClaimedAt = SYSUTCDATETIME(), Attempts = Attempts + 1
OUTPUT inserted.MessageId, inserted.Attempts
WHERE " + KeyPredicate + @" AND State = N'Claimed' AND (ClaimToken IS NULL OR ClaimedAt < DATEADD(SECOND, -@StaleSeconds, SYSUTCDATETIME()));";
            AddKey(takeover, key);
            takeover.Add("@Token", SqlDbType.UniqueIdentifier, claimToken);
            takeover.Add("@StaleSeconds", SqlDbType.Int, (int)IntakeLimits.StaleClaimAge.TotalSeconds);
            await using var reader = await takeover.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return new ClaimResult(ClaimKind.TakenOver, reader.GetGuid(0), reader.GetInt32(1), IntakeMessageStates.Claimed, false);
            }
        }

        await using var read = connection.CreateCommand();
        read.CommandText = "SELECT MessageId, Attempts, State, CASE WHEN ServerMarkedAt IS NULL THEN 0 ELSE 1 END FROM intake.Messages WHERE " + KeyPredicate + ";";
        AddKey(read, key);
        await using var row = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await row.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return new ClaimResult(ClaimKind.Busy, Guid.Empty, 0, IntakeMessageStates.Claimed, false);
        }

        var state = row.GetString(2);
        return new ClaimResult(state == IntakeMessageStates.Claimed ? ClaimKind.Busy : ClaimKind.Settled, row.GetGuid(0), row.GetInt32(1), state, row.GetInt32(3) == 1);
    }

    /// <inheritdoc/>
    public async Task<bool> HasStoredContentAsync(Guid intakeId, string contentSha256, Guid excludingMessageId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT CASE WHEN EXISTS (SELECT 1 FROM intake.Messages WHERE IntakeId = @IntakeId AND ContentSha256 = @Sha AND State IN (N'Stored', N'Delivered') AND MessageId <> @MessageId) THEN 1 ELSE 0 END;";
        command.Add("@IntakeId", SqlDbType.UniqueIdentifier, intakeId);
        command.Add("@Sha", SqlDbType.Char, contentSha256, 64);
        command.Add("@MessageId", SqlDbType.UniqueIdentifier, excludingMessageId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) == 1;
    }

    /// <inheritdoc/>
    public async Task<bool> HasMessageIdHeaderAsync(Guid intakeId, string messageIdHeaderSha256, Guid excludingMessageId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT CASE WHEN EXISTS (SELECT 1 FROM intake.Messages WHERE IntakeId = @IntakeId AND MessageIdHeaderSha256 = @Sha AND MessageId <> @MessageId) THEN 1 ELSE 0 END;";
        command.Add("@IntakeId", SqlDbType.UniqueIdentifier, intakeId);
        command.Add("@Sha", SqlDbType.Char, messageIdHeaderSha256, 64);
        command.Add("@MessageId", SqlDbType.UniqueIdentifier, excludingMessageId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) == 1;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Begin a transaction; take the intake's settle lock first (SerializeIntakeAsync); re-check the lease (false: roll back, return false).
    /// 2. UPDATE the row to Stored WHERE State Claimed AND ClaimToken = token (rowcount 1, else roll back and return false).
    /// 3. Insert the attachment rows; advance the watermark when no lower UID of the intake is still Claimed.
    /// 4. Write the required audit (a failure rolls back and rethrows); commit.
    /// </remarks>
    public async Task<bool> CommitStoredAsync(StoredCommit commit, Func<CancellationToken, Task<bool>> leaseStillHeld, Func<CancellationToken, Task> writeAuditBeforeCommit, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
        await SerializeIntakeAsync(connection, transaction, commit.IntakeId, cancellationToken).ConfigureAwait(false);
        if (!await leaseStillHeld(cancellationToken).ConfigureAwait(false))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return false;
        }

        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = @"
UPDATE intake.Messages SET State = N'Stored', ReasonCode = NULL, PayloadJson = @Payload, ContentSha256 = @Sha, MessageIdHeaderSha256 = @MsgIdSha, SenderAddress = @Sender,
    SenderDomain = @Domain, ReceivedAt = @ReceivedAt, SizeBytes = @Size, AttachmentsAccepted = @Accepted, AttachmentsRefused = @Refused, StoredAt = SYSUTCDATETIME()
WHERE MessageId = @MessageId AND State = N'Claimed' AND ClaimToken = @Token;";
            update.Add("@Payload", SqlDbType.NVarChar, commit.PayloadJson, -1);
            update.Add("@Sha", SqlDbType.Char, commit.ContentSha256, 64);
            update.Add("@MsgIdSha", SqlDbType.Char, commit.MessageIdHeaderSha256, 64);
            update.Add("@Sender", SqlDbType.NVarChar, Cut(commit.SenderAddress, 320), 320);
            update.Add("@Domain", SqlDbType.NVarChar, Cut(commit.SenderDomain, 253), 253);
            update.Add("@ReceivedAt", SqlDbType.DateTime2, commit.ReceivedAt?.UtcDateTime);
            update.Add("@Size", SqlDbType.BigInt, commit.SizeBytes);
            update.Add("@Accepted", SqlDbType.Int, commit.Attachments.Count);
            update.Add("@Refused", SqlDbType.Int, commit.RefusedAttachmentCount);
            update.Add("@MessageId", SqlDbType.UniqueIdentifier, commit.MessageId);
            update.Add("@Token", SqlDbType.UniqueIdentifier, commit.ClaimToken);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }
        }

        var ordinal = 0;
        foreach (var attachment in commit.Attachments)
        {
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = @"
INSERT INTO intake.MessageAttachments (MessageId, ArtifactId, TenantId, Ordinal, FileName, ContentType, SizeBytes, Sha256)
SELECT @MessageId, @ArtifactId, m.TenantId, @Ordinal, @FileName, @ContentType, @Size, @Sha FROM intake.Messages m WHERE m.MessageId = @MessageId;";
            insert.Add("@MessageId", SqlDbType.UniqueIdentifier, commit.MessageId);
            insert.Add("@ArtifactId", SqlDbType.UniqueIdentifier, attachment.ArtifactId);
            insert.Add("@Ordinal", SqlDbType.Int, ++ordinal);
            insert.Add("@FileName", SqlDbType.NVarChar, Cut(attachment.FileName, 120), 120);
            insert.Add("@ContentType", SqlDbType.NVarChar, attachment.ContentType, 100);
            insert.Add("@Size", SqlDbType.BigInt, attachment.SizeBytes);
            insert.Add("@Sha", SqlDbType.Char, attachment.Sha256, 64);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await AdvanceWatermarkAsync(connection, transaction, commit.IntakeId, commit.Uid, cancellationToken).ConfigureAwait(false);
        try
        {
            await writeAuditBeforeCommit(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc/>
    public async Task<bool> SettleAsync(Guid messageId, Guid claimToken, Guid intakeId, long uid, string state, string reason, string? contentSha256, string? senderDomain, long sizeBytes, DateTimeOffset? receivedAt, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);
        await SerializeIntakeAsync(connection, transaction, intakeId, cancellationToken).ConfigureAwait(false);
        await using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = @"
UPDATE intake.Messages SET State = @State, ReasonCode = @Reason, ContentSha256 = COALESCE(@Sha, ContentSha256), SenderDomain = COALESCE(@Domain, SenderDomain), SizeBytes = @Size,
    ReceivedAt = COALESCE(@ReceivedAt, ReceivedAt)
WHERE MessageId = @MessageId AND State = N'Claimed' AND ClaimToken = @Token;";
            update.Add("@State", SqlDbType.NVarChar, state, 20);
            update.Add("@Reason", SqlDbType.NVarChar, reason, 40);
            update.Add("@Sha", SqlDbType.Char, contentSha256, 64);
            update.Add("@Domain", SqlDbType.NVarChar, Cut(senderDomain, 253), 253);
            update.Add("@Size", SqlDbType.BigInt, sizeBytes);
            update.Add("@ReceivedAt", SqlDbType.DateTime2, receivedAt?.UtcDateTime);
            update.Add("@MessageId", SqlDbType.UniqueIdentifier, messageId);
            update.Add("@Token", SqlDbType.UniqueIdentifier, claimToken);
            if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                return false;
            }
        }

        await AdvanceWatermarkAsync(connection, transaction, intakeId, uid, cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <inheritdoc/>
    public async Task ReleaseClaimAsync(Guid messageId, Guid claimToken, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE intake.Messages SET ClaimToken = NULL WHERE MessageId = @MessageId AND ClaimToken = @Token AND State = N'Claimed';";
        command.Add("@MessageId", SqlDbType.UniqueIdentifier, messageId);
        command.Add("@Token", SqlDbType.UniqueIdentifier, claimToken);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task AbandonClaimAsync(Guid messageId, Guid claimToken, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
DELETE FROM intake.Messages WHERE MessageId = @MessageId AND ClaimToken = @Token AND State = N'Claimed' AND Attempts = 1;
IF @@ROWCOUNT = 0
    UPDATE intake.Messages SET ClaimToken = NULL, Attempts = Attempts - 1 WHERE MessageId = @MessageId AND ClaimToken = @Token AND State = N'Claimed';";
        command.Add("@MessageId", SqlDbType.UniqueIdentifier, messageId);
        command.Add("@Token", SqlDbType.UniqueIdentifier, claimToken);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task MarkServerDoneAsync(Guid messageId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE intake.Messages SET ServerMarkedAt = SYSUTCDATETIME() WHERE MessageId = @MessageId AND ServerMarkedAt IS NULL AND State <> N'Claimed';";
        command.Add("@MessageId", SqlDbType.UniqueIdentifier, messageId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<UnmarkedMessage>> ListUnmarkedAsync(Guid intakeId, long uidValidity, int take, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT TOP (@Take) MessageId, Uid, ProviderMessageId, State, ReasonCode FROM intake.Messages
WHERE IntakeId = @IntakeId AND UidValidity = @UidValidity AND ServerMarkedAt IS NULL AND State <> N'Claimed' AND (ReasonCode IS NULL OR ReasonCode <> N'FILTERED')
ORDER BY Uid;";
        command.Add("@Take", SqlDbType.Int, take);
        command.Add("@IntakeId", SqlDbType.UniqueIdentifier, intakeId);
        command.Add("@UidValidity", SqlDbType.BigInt, uidValidity);
        var list = new List<UnmarkedMessage>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new UnmarkedMessage(reader.GetGuid(0), reader.GetInt64(1), reader.NullableString(2), reader.GetString(3), reader.NullableString(4)));
        }

        return list;
    }

    /// <summary>Serialises the settling transactions of ONE intake (QA-L1): an update lock on the intake's mailbox-state row, taken first, gives every commit and settle
    /// the same lock order, so two Runners that both believe they hold the lease (clock skew) wait for each other instead of deadlocking on each other's message rows
    /// in the watermark check (a deadlock victim would release its claim and write the attachments again on the retry).</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The transaction the lock belongs to (held until it ends).</param>
    /// <param name="intakeId">The intake.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    private static async Task SerializeIntakeAsync(SqlConnection connection, SqlTransaction transaction, Guid intakeId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT COUNT(*) FROM intake.IntakeMailboxState WITH (UPDLOCK, HOLDLOCK) WHERE IntakeId = @IntakeId;";
        command.Add("@IntakeId", SqlDbType.UniqueIdentifier, intakeId);
        await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Advances the watermark to <paramref name="uid"/> when no lower UID of the intake's current UIDVALIDITY is still Claimed.</summary>
    private static async Task AdvanceWatermarkAsync(SqlConnection connection, SqlTransaction transaction, Guid intakeId, long uid, CancellationToken cancellationToken)
    {
        if (uid <= 0)
        {
            return;
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = @"
UPDATE s SET HighestUid = @Uid, UpdatedAt = SYSUTCDATETIME()
FROM intake.IntakeMailboxState s
WHERE s.IntakeId = @IntakeId AND s.HighestUid < @Uid
  AND NOT EXISTS (SELECT 1 FROM intake.Messages m WHERE m.IntakeId = s.IntakeId AND m.UidValidity = s.UidValidity AND m.ProviderMessageId IS NULL AND m.State = N'Claimed' AND m.Uid < @Uid);";
        command.Add("@IntakeId", SqlDbType.UniqueIdentifier, intakeId);
        command.Add("@Uid", SqlDbType.BigInt, uid);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Adds the identity parameters.</summary>
    private static void AddKey(SqlCommand command, IntakeMessageKey key)
    {
        command.Add("@IntakeId", SqlDbType.UniqueIdentifier, key.IntakeId);
        command.Add("@UidValidity", SqlDbType.BigInt, key.UidValidity);
        command.Add("@Uid", SqlDbType.BigInt, key.Uid);
        command.Add("@Provider", SqlDbType.NVarChar, key.ProviderMessageId, 400);
    }

    /// <summary>Cuts a value to a column width.</summary>
    private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];
}

/// <summary>Per-tenant intake limits in SQL (EI-C41).</summary>
public sealed class SqlIntakeRateLimiter : IIntakeRateLimiter
{
    private readonly Func<string> _connectionString;
    private readonly EmailIntakeOptions _options;
    private readonly TimeProvider _time;

    /// <summary>Creates the limiter.</summary>
    /// <param name="connectionString">The platform connection string.</param>
    /// <param name="options">The options (limits).</param>
    /// <param name="time">The clock.</param>
    public SqlIntakeRateLimiter(Func<string> connectionString, EmailIntakeOptions options, TimeProvider? time = null)
    {
        _connectionString = connectionString;
        _options = options;
        _time = time ?? TimeProvider.System;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Window starts: the current minute and the current hour (UTC).
    /// 2. In one transaction that first takes the tenant's exclusive application lock (QA-N4: concurrent first consumes of a window are serialised, so two callers
    ///    can never both see "no row" and race to insert it, and the read-check-write cannot over-grant), with UPDLOCK, HOLDLOCK on the reads as well: read both
    ///    counters; over either limit: nothing consumed, false.
    /// 3. Otherwise add one message and the bytes to both windows (insert when missing); delete this tenant's windows older than two hours; true.
    /// </remarks>
    public async Task<bool> TryConsumeAsync(Guid tenantId, long bytes, CancellationToken cancellationToken)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var minute = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, DateTimeKind.Utc);
        var hour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @Resource NVARCHAR(255) = CONCAT(N'intake-rate:', CONVERT(NVARCHAR(36), @TenantId));
DECLARE @Lock INT;
EXEC @Lock = sp_getapplock @Resource = @Resource, @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000;
IF @Lock < 0
BEGIN
    ROLLBACK TRANSACTION;
    THROW 51000, N'The intake rate counter lock was not granted in time.', 1;
END
DECLARE @MinuteMessages INT = (SELECT Messages FROM intake.TenantRateCounters WITH (UPDLOCK, HOLDLOCK) WHERE TenantId = @TenantId AND WindowKind = N'minute' AND WindowStart = @Minute);
DECLARE @HourBytes BIGINT = (SELECT Bytes FROM intake.TenantRateCounters WITH (UPDLOCK, HOLDLOCK) WHERE TenantId = @TenantId AND WindowKind = N'hour' AND WindowStart = @Hour);
IF ISNULL(@MinuteMessages, 0) + 1 > @MaxMessages OR ISNULL(@HourBytes, 0) + @Bytes > @MaxBytes
BEGIN
    COMMIT TRANSACTION;
    SELECT 0;
    RETURN;
END
IF @MinuteMessages IS NULL
    INSERT INTO intake.TenantRateCounters (TenantId, WindowKind, WindowStart, Messages, Bytes) VALUES (@TenantId, N'minute', @Minute, 1, @Bytes);
ELSE
    UPDATE intake.TenantRateCounters SET Messages = Messages + 1, Bytes = Bytes + @Bytes WHERE TenantId = @TenantId AND WindowKind = N'minute' AND WindowStart = @Minute;
IF @HourBytes IS NULL
    INSERT INTO intake.TenantRateCounters (TenantId, WindowKind, WindowStart, Messages, Bytes) VALUES (@TenantId, N'hour', @Hour, 1, @Bytes);
ELSE
    UPDATE intake.TenantRateCounters SET Messages = Messages + 1, Bytes = Bytes + @Bytes WHERE TenantId = @TenantId AND WindowKind = N'hour' AND WindowStart = @Hour;
DELETE FROM intake.TenantRateCounters WHERE TenantId = @TenantId AND WindowStart < DATEADD(HOUR, -2, @Hour);
COMMIT TRANSACTION;
SELECT 1;";
        command.Add("@TenantId", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@Minute", SqlDbType.DateTime2, minute);
        command.Add("@Hour", SqlDbType.DateTime2, hour);
        command.Add("@Bytes", SqlDbType.BigInt, Math.Max(0, bytes));
        command.Add("@MaxMessages", SqlDbType.Int, _options.TenantMessagesPerMinute);
        command.Add("@MaxBytes", SqlDbType.BigInt, _options.TenantBytesPerHour);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) == 1;
    }
}
