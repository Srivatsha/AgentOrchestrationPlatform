// File: SqlIntakePlatformStores.cs
// The Platform API's SQL stores of email intake (controls EI-C03, EI-C36, EI-C37, EI-C38): raw parameterised SQL with explicit SqlDbType; every statement is scoped by
// the tenant from the validated principal (routes) or from the message row (dispatcher).
//   * SqlIntakeApiStore: intake CRUD and views, the mailbox details of a connection's Draft revision, and mailbox Test/Discover job rows (ids from the caller; the
//     revision's details are copied into the job as its snapshot, EI-R01).
//   * SqlIntakeDispatchStore: the dispatcher's outbox reads and its transitions. The outbox lists only messages of RUNNING intakes whose backoff has passed (QA-B1,
//     EI-R02), so a stopped or paused intake's backlog never fills a batch. DeliverToQueueAsync runs in ONE transaction: lock the message (UPDLOCK) while
//     Stored, insert the queue item with Reference email:<MessageId> unless (QueueId, Reference) already exists (the filtered unique index backs it; a retry
//     returns the existing item), then mark the message Delivered. The queue item insert mirrors EfQueueWriter's insert-first contract (status New, priority 0).
//     FindRunForMessageAsync reads the one run a message started (UX_RunHistory_IntakeMessage, EI-R03).

using System.Data;
using System.Text.Json;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.EmailIntake.Infrastructure;

/// <summary>The Platform API's intake store.</summary>
public sealed class SqlIntakeApiStore : IIntakeApiStore
{
    private const string ViewSelect = @"
SELECT i.IntakeId, i.ProjectId, i.Name, i.ConnectionId, i.Status, i.PausedReason, i.Folder, i.ProcessedAction, i.MoveFolder, i.FromFilter, i.SubjectContains, i.HasAttachment,
       i.PollIntervalSeconds, i.MaxMessagesPerCycle, i.AllowedKinds, i.TargetKind, COALESCE(i.TargetQueueId, i.TargetWorkflowId), i.CreatedAt, i.UpdatedAt,
       c.StartedAt, c.CompletedAt, c.ResultCode, c.Listed, c.StoredCount, c.RefusedCount, c.SkippedCount
FROM intake.Intakes i
OUTER APPLY (SELECT TOP (1) * FROM intake.IntakeCycles y WHERE y.IntakeId = i.IntakeId ORDER BY y.StartedAt DESC) c";

    private readonly Func<string> _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform connection string.</param>
    public SqlIntakeApiStore(Func<string> connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    public Task<bool> IsMailboxConnectionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) => ExistsAsync(@"
SELECT 1 FROM connectors.Connections c
JOIN connectors.ConnectorDefinitions def ON def.DefinitionId = c.DefinitionId AND def.TenantId = c.TenantId AND def.EngineType = N'Mailbox'
WHERE c.TenantId = @T AND c.ConnectionId = @C AND c.ArchivedAt IS NULL
  AND EXISTS (SELECT 1 FROM connectors.MailboxConnectionDetails d WHERE d.TenantId = c.TenantId AND d.ConnectionId = c.ConnectionId);", tenantId, connectionId, cancellationToken);

    /// <inheritdoc/>
    public Task<bool> HasActiveMailboxRevisionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) => ExistsAsync(@"
SELECT 1 FROM connectors.Connections c
JOIN connectors.ConnectionRevisions r ON r.ConnectionId = c.ConnectionId AND r.RevisionId = c.ActiveRevisionId AND r.Status = N'Active' AND r.CredentialTargetType = N'Mailbox'
JOIN connectors.MailboxConnectionDetails d ON d.TenantId = c.TenantId AND d.ConnectionId = c.ConnectionId AND d.RevisionId = r.RevisionId
JOIN connectors.ConnectorDefinitions def ON def.DefinitionId = c.DefinitionId AND def.TenantId = c.TenantId AND def.EngineType = N'Mailbox'
WHERE c.TenantId = @T AND c.ConnectionId = @C AND c.ArchivedAt IS NULL;", tenantId, connectionId, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Steps: one tenant-filtered existence check: a live link (RemovedAt IS NULL) of the connection and project whose ApprovedRevisionId names a revision that is Approved.</remarks>
    public async Task<bool> HasApprovedProjectLinkAsync(Guid tenantId, Guid projectId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT 1 FROM connectors.ProjectConnectionLinks l
JOIN connectors.ProjectConnectionLinkRevisions r ON r.RevisionId = l.ApprovedRevisionId AND r.LinkId = l.LinkId AND r.Status = N'Approved'
WHERE l.TenantId = @T AND l.ConnectionId = @C AND l.ProjectId = @P AND l.RemovedAt IS NULL;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, connectionId);
        command.Add("@P", SqlDbType.UniqueIdentifier, projectId);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <inheritdoc/>
    public Task<(bool Exists, Guid? ProjectId)> FindQueueProjectAsync(Guid tenantId, Guid queueId, CancellationToken cancellationToken) =>
        FindProjectAsync("SELECT ProjectId FROM queues.WorkQueues WHERE TenantId = @T AND QueueId = @C;", tenantId, queueId, cancellationToken);

    /// <inheritdoc/>
    public Task<(bool Exists, Guid? ProjectId)> FindWorkflowProjectAsync(Guid tenantId, Guid workflowId, CancellationToken cancellationToken) =>
        FindProjectAsync("SELECT ProjectId FROM registry.WorkflowDefinitions WHERE TenantId = @T AND WorkflowId = @C AND DeletedAt IS NULL;", tenantId, workflowId, cancellationToken);

    /// <inheritdoc/>
    public async Task InsertAsync(IntakeRow row, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
INSERT INTO intake.Intakes (IntakeId, TenantId, ProjectId, ConnectionId, Name, Status, Folder, ProcessedAction, MoveFolder, FromFilter, SubjectContains, HasAttachment,
    PollIntervalSeconds, MaxMessagesPerCycle, AllowedKinds, TargetKind, TargetQueueId, TargetWorkflowId, CreatedBy)
VALUES (@I, @T, @P, @C, @Name, N'Stopped', @Folder, @Action, @Move, @From, @Subject, @HasAttachment, @Poll, @Max, @Kinds, @TargetKind, @Queue, @Workflow, @U);";
        AddRow(command, row);
        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqlException ex) when (Sql.IsDuplicateKey(ex))
        {
            throw new IntakeConflictException("NAME_TAKEN");
        }
    }

    /// <inheritdoc/>
    public async Task<bool> UpdateAsync(IntakeRow row, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE intake.Intakes SET ConnectionId = @C, Name = @Name, Folder = @Folder, ProcessedAction = @Action, MoveFolder = @Move, FromFilter = @From, SubjectContains = @Subject,
    HasAttachment = @HasAttachment, PollIntervalSeconds = @Poll, MaxMessagesPerCycle = @Max, AllowedKinds = @Kinds, TargetKind = @TargetKind, TargetQueueId = @Queue,
    TargetWorkflowId = @Workflow, UpdatedAt = SYSUTCDATETIME()
WHERE TenantId = @T AND IntakeId = @I AND ProjectId = @P AND Status <> N'Running';";
        AddRow(command, row);
        try
        {
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
        }
        catch (SqlException ex) when (Sql.IsDuplicateKey(ex))
        {
            throw new IntakeConflictException("NAME_TAKEN");
        }
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
DELETE FROM intake.Intakes WHERE TenantId = @T AND IntakeId = @C AND Status <> N'Running'
  AND NOT EXISTS (SELECT 1 FROM intake.Messages m WHERE m.IntakeId = @C);";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, intakeId);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task<bool> SetStatusAsync(Guid tenantId, Guid intakeId, string status, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE intake.Intakes SET Status = @S, PausedReason = NULL, UpdatedAt = SYSUTCDATETIME() WHERE TenantId = @T AND IntakeId = @C;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, intakeId);
        command.Add("@S", SqlDbType.NVarChar, status, 20);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task<IntakeKey?> FindKeyAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT IntakeId, TenantId, ProjectId, Status, TargetKind, ConnectionId FROM intake.Intakes WHERE TenantId = @T AND IntakeId = @C;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, intakeId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new IntakeKey(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4), reader.GetGuid(5))
            : null;
    }

    /// <inheritdoc/>
    public async Task<IntakeView?> GetAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = ViewSelect + " WHERE i.TenantId = @T AND i.IntakeId = @C;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, intakeId);
        return (await ReadViewsAsync(command, cancellationToken).ConfigureAwait(false)).FirstOrDefault();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<IntakeView>> ListAsync(Guid tenantId, Guid projectId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = ViewSelect + " WHERE i.TenantId = @T AND i.ProjectId = @C ORDER BY i.Name;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, projectId);
        return await ReadViewsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<IntakeMessageView>> ListMessagesAsync(Guid tenantId, Guid intakeId, string? state, int take, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT TOP (@Take) MessageId, State, ReasonCode, SenderDomain, ReceivedAt, CreatedAt, SizeBytes, AttachmentsAccepted, AttachmentsRefused, QueueItemId, RunId
FROM intake.Messages WHERE TenantId = @T AND IntakeId = @C AND (@S IS NULL OR State = @S) ORDER BY CreatedAt DESC;";
        command.Add("@Take", SqlDbType.Int, take);
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, intakeId);
        command.Add("@S", SqlDbType.NVarChar, state, 20);
        var list = new List<IntakeMessageView>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new IntakeMessageView(
                reader.GetGuid(0), reader.GetString(1), reader.NullableString(2), reader.NullableString(3), reader.NullableDate(4), DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc),
                reader.GetInt64(6), reader.GetInt32(7), reader.GetInt32(8), reader.NullableGuid(9), reader.NullableGuid(10)));
        }

        return list;
    }

    /// <inheritdoc/>
    public async Task<MailboxDetails?> GetDetailsAsync(Guid tenantId, Guid connectionId, Guid revisionId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Protocol, ServerName, Port, SecurityMode, MailboxAddress, SendEnabled, SmtpServer, SmtpPort, SmtpSecurity, SendAsAddress FROM connectors.MailboxConnectionDetails WHERE TenantId = @T AND ConnectionId = @C AND RevisionId = @R;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, connectionId);
        command.Add("@R", SqlDbType.UniqueIdentifier, revisionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new MailboxDetails(
                reader.GetString(0), reader.NullableString(1), reader.GetInt32(2), reader.NullableString(3), reader.NullableString(4),
                reader.GetBoolean(5) ? new MailboxSendDetails(reader.NullableString(6), reader.IsDBNull(7) ? null : reader.GetInt32(7), reader.NullableString(8), reader.NullableString(9)) : null)
            : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (one transaction): find the Draft revision of a MAILBOX connection (tenant-scoped, not archived, definition engine Mailbox: details can never be attached to an
    /// HTTP or relational connection); touch the revision (the caller becomes its author, so the revision trigger records them as a contributor and supersedes a Pending
    /// submission: a details save is a contributor save and the maker-checker rule covers it); delete and re-insert its details row (the trigger allows Draft only).
    /// </remarks>
    public async Task<bool> PutDraftDetailsAsync(Guid tenantId, Guid connectionId, MailboxDetails details, Guid userId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @R UNIQUEIDENTIFIER = (SELECT TOP (1) r.RevisionId FROM connectors.ConnectionRevisions r WITH (UPDLOCK, HOLDLOCK)
    JOIN connectors.Connections c ON c.ConnectionId = r.ConnectionId AND c.TenantId = r.TenantId
    JOIN connectors.ConnectorDefinitions def ON def.DefinitionId = c.DefinitionId AND def.TenantId = c.TenantId AND def.EngineType = N'Mailbox'
    WHERE r.TenantId = @T AND r.ConnectionId = @C AND r.Status = N'Draft' AND c.ArchivedAt IS NULL);
IF @R IS NULL BEGIN COMMIT TRANSACTION; SELECT 0; RETURN; END
UPDATE connectors.ConnectionRevisions SET AuthoredBy = @U, AuthoredAt = SYSUTCDATETIME() WHERE RevisionId = @R AND Status = N'Draft';
DELETE FROM connectors.MailboxConnectionDetails WHERE TenantId = @T AND ConnectionId = @C AND RevisionId = @R;
INSERT INTO connectors.MailboxConnectionDetails (TenantId, ConnectionId, RevisionId, Protocol, ServerName, Port, SecurityMode, MailboxAddress, SendEnabled, SmtpServer, SmtpPort, SmtpSecurity, SendAsAddress)
VALUES (@T, @C, @R, @Protocol, @Server, @Port, @Security, @Mailbox, @SendEnabled, @SmtpServer, @SmtpPort, @SmtpSecurity, @SendAs);
COMMIT TRANSACTION;
SELECT 1;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, connectionId);
        command.Add("@Protocol", SqlDbType.NVarChar, details.Protocol, 10);
        command.Add("@Server", SqlDbType.NVarChar, details.Server, 253);
        command.Add("@Port", SqlDbType.Int, details.Port);
        command.Add("@Security", SqlDbType.NVarChar, details.Security, 20);
        command.Add("@Mailbox", SqlDbType.NVarChar, details.MailboxAddress, 320);
        command.Add("@SendEnabled", SqlDbType.Bit, details.Send is not null);
        command.Add("@SmtpServer", SqlDbType.NVarChar, details.Send?.SmtpServer, 253);
        command.Add("@SmtpPort", SqlDbType.Int, details.Send?.SmtpPort);
        command.Add("@SmtpSecurity", SqlDbType.NVarChar, details.Send?.SmtpSecurity, 20);
        command.Add("@SendAs", SqlDbType.NVarChar, details.Send?.SendAs, 320);
        command.Add("@U", SqlDbType.UniqueIdentifier, userId);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) == 1;
    }

    /// <inheritdoc/>
    public async Task<Guid?> FindDraftRevisionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT TOP (1) r.RevisionId FROM connectors.ConnectionRevisions r
JOIN connectors.Connections c ON c.ConnectionId = r.ConnectionId AND c.TenantId = r.TenantId
JOIN connectors.ConnectorDefinitions def ON def.DefinitionId = c.DefinitionId AND def.TenantId = c.TenantId AND def.EngineType = N'Mailbox'
WHERE r.TenantId = @T AND r.ConnectionId = @C AND r.Status = N'Draft' AND c.ArchivedAt IS NULL;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, connectionId);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid id ? id : null;
    }

    /// <inheritdoc/>
    public async Task<MailboxJobRevision?> FindJobRevisionAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT TOP (1) r.RevisionId, r.Status FROM connectors.ConnectionRevisions r
JOIN connectors.Connections c ON c.ConnectionId = r.ConnectionId AND c.TenantId = r.TenantId
JOIN connectors.ConnectorDefinitions def ON def.DefinitionId = c.DefinitionId AND def.TenantId = c.TenantId AND def.EngineType = N'Mailbox'
WHERE r.TenantId = @T AND r.ConnectionId = @C AND c.ArchivedAt IS NULL AND (r.Status = N'Draft' OR r.RevisionId = c.ActiveRevisionId)
ORDER BY CASE r.Status WHEN N'Draft' THEN 0 ELSE 1 END;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, connectionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? new MailboxJobRevision(reader.GetGuid(0), reader.GetString(1)) : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (one statement): insert the job for the given revision only while that revision still qualifies (a Draft, or the Active pointer, of a Mailbox connection
    /// that is not archived), copying the revision's mailbox details into the job's snapshot columns (EI-R01: the Runner dials and the Broker decides on them);
    /// no details row leaves the snapshot NULL (the Runner then completes the job DETAILS_MISSING).
    /// </remarks>
    public async Task<bool> InsertJobAsync(Guid tenantId, Guid connectionId, Guid revisionId, Guid jobId, string kind, Guid userId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
INSERT INTO intake.MailboxJobs (JobId, TenantId, ConnectionId, RevisionId, Kind, RequestedBy, Protocol, ServerName, Port, SecurityMode, MailboxAddress)
SELECT @J, @T, @C, r.RevisionId, @K, @U, d.Protocol, d.ServerName, d.Port, d.SecurityMode, d.MailboxAddress
FROM connectors.ConnectionRevisions r
JOIN connectors.Connections c ON c.ConnectionId = r.ConnectionId AND c.TenantId = r.TenantId
JOIN connectors.ConnectorDefinitions def ON def.DefinitionId = c.DefinitionId AND def.TenantId = c.TenantId AND def.EngineType = N'Mailbox'
LEFT JOIN connectors.MailboxConnectionDetails d ON d.TenantId = r.TenantId AND d.ConnectionId = r.ConnectionId AND d.RevisionId = r.RevisionId
WHERE r.TenantId = @T AND r.ConnectionId = @C AND r.RevisionId = @R AND c.ArchivedAt IS NULL AND (r.Status = N'Draft' OR r.RevisionId = c.ActiveRevisionId);";
        command.Add("@J", SqlDbType.UniqueIdentifier, jobId);
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, connectionId);
        command.Add("@R", SqlDbType.UniqueIdentifier, revisionId);
        command.Add("@K", SqlDbType.NVarChar, kind, 20);
        command.Add("@U", SqlDbType.UniqueIdentifier, userId);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task<MailboxJobView?> GetJobAsync(Guid tenantId, Guid connectionId, Guid jobId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT JobId, Kind, Status, ResultCode, KeywordsSupported, MoveSupported, FoldersJson FROM intake.MailboxJobs WHERE TenantId = @T AND ConnectionId = @C AND JobId = @J;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, connectionId);
        command.Add("@J", SqlDbType.UniqueIdentifier, jobId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var folders = reader.IsDBNull(6) ? null : JsonSerializer.Deserialize<List<string>>(reader.GetString(6));
        return new MailboxJobView(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.NullableString(3),
            reader.IsDBNull(4) ? null : reader.GetBoolean(4), reader.IsDBNull(5) ? null : reader.GetBoolean(5), folders);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one query over the tenant's non-archived Mailbox connection: its Active revision pointer and whether that revision's details have SendEnabled.</remarks>
    public async Task<SendTestConnectionState?> FindSendTestStateAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT c.ActiveRevisionId, CAST(ISNULL(d.SendEnabled, 0) AS BIT)
FROM connectors.Connections c
JOIN connectors.ConnectorDefinitions def ON def.DefinitionId = c.DefinitionId AND def.TenantId = c.TenantId AND def.EngineType = N'Mailbox'
LEFT JOIN connectors.MailboxConnectionDetails d ON d.TenantId = c.TenantId AND d.ConnectionId = c.ConnectionId AND d.RevisionId = c.ActiveRevisionId
WHERE c.TenantId = @T AND c.ConnectionId = @C AND c.ArchivedAt IS NULL;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, connectionId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? new SendTestConnectionState(reader.NullableGuid(0), reader.GetBoolean(1)) : null;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: the user's Email from tenancy.Users, only for a member of the tenant (TenantUsers); null otherwise.</remarks>
    public async Task<string?> FindUserEmailAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT u.Email FROM tenancy.Users u
JOIN tenancy.TenantUsers tu ON tu.UserId = u.UserId AND tu.TenantId = @T
WHERE u.UserId = @U;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@U", SqlDbType.UniqueIdentifier, userId);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (one statement): insert the SendTest job only while the given revision is STILL the connection's Active pointer (not archived) and its details are approved for sending, copying the SMTP
    /// server, port, security and Send as address, and the recipient, into the job's snapshot. The IMAP snapshot columns stay NULL.
    /// </remarks>
    public async Task<bool> InsertSendTestJobAsync(Guid tenantId, Guid connectionId, Guid revisionId, Guid jobId, Guid userId, string recipient, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
INSERT INTO intake.MailboxJobs (JobId, TenantId, ConnectionId, RevisionId, Kind, RequestedBy, SmtpServer, SmtpPort, SmtpSecurity, SendAsAddress, RecipientAddress)
SELECT @J, @T, @C, r.RevisionId, N'SendTest', @U, d.SmtpServer, d.SmtpPort, d.SmtpSecurity, d.SendAsAddress, @Rcpt
FROM connectors.ConnectionRevisions r
JOIN connectors.Connections c ON c.ConnectionId = r.ConnectionId AND c.TenantId = r.TenantId
JOIN connectors.ConnectorDefinitions def ON def.DefinitionId = c.DefinitionId AND def.TenantId = c.TenantId AND def.EngineType = N'Mailbox'
JOIN connectors.MailboxConnectionDetails d ON d.TenantId = r.TenantId AND d.ConnectionId = r.ConnectionId AND d.RevisionId = r.RevisionId AND d.SendEnabled = 1
WHERE r.TenantId = @T AND r.ConnectionId = @C AND r.RevisionId = @R AND c.ArchivedAt IS NULL AND r.RevisionId = c.ActiveRevisionId AND r.Status = N'Active'
  AND NOT EXISTS (SELECT 1 FROM intake.MailboxJobs o WHERE o.TenantId = @T AND o.ConnectionId = @C AND o.Kind = N'SendTest' AND o.Status IN (N'Pending', N'Running'));";
        command.Add("@J", SqlDbType.UniqueIdentifier, jobId);
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, connectionId);
        command.Add("@R", SqlDbType.UniqueIdentifier, revisionId);
        command.Add("@U", SqlDbType.UniqueIdentifier, userId);
        command.Add("@Rcpt", SqlDbType.NVarChar, recipient, 320);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one EXISTS over intake.MailboxJobs for the tenant and connection, kind SendTest, status Pending or Running.</remarks>
    public Task<bool> HasOpenSendTestJobAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken) =>
        ExistsAsync("SELECT 1 WHERE EXISTS (SELECT 1 FROM intake.MailboxJobs WHERE TenantId = @T AND ConnectionId = @C AND Kind = N'SendTest' AND Status IN (N'Pending', N'Running'));", tenantId, connectionId, cancellationToken);

    /// <summary>Runs an EXISTS-style query with @T and @C.</summary>
    private async Task<bool> ExistsAsync(string sql, Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, id);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <summary>Reads a nullable project of one row.</summary>
    private async Task<(bool Exists, Guid? ProjectId)> FindProjectAsync(string sql, Guid tenantId, Guid id, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@C", SqlDbType.UniqueIdentifier, id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? (true, reader.NullableGuid(0)) : (false, null);
    }

    /// <summary>Adds the row parameters.</summary>
    private static void AddRow(SqlCommand command, IntakeRow row)
    {
        command.Add("@I", SqlDbType.UniqueIdentifier, row.IntakeId);
        command.Add("@T", SqlDbType.UniqueIdentifier, row.TenantId);
        command.Add("@P", SqlDbType.UniqueIdentifier, row.ProjectId);
        command.Add("@C", SqlDbType.UniqueIdentifier, row.ConnectionId);
        command.Add("@Name", SqlDbType.NVarChar, row.Name, 200);
        command.Add("@Folder", SqlDbType.NVarChar, row.Settings.Folder, 255);
        command.Add("@Action", SqlDbType.NVarChar, row.Settings.ProcessedAction, 20);
        command.Add("@Move", SqlDbType.NVarChar, row.Settings.MoveFolder, 255);
        command.Add("@From", SqlDbType.NVarChar, row.Settings.FromFilter, 254);
        command.Add("@Subject", SqlDbType.NVarChar, row.Settings.SubjectContains, 200);
        command.Add("@HasAttachment", SqlDbType.Bit, row.Settings.HasAttachment);
        command.Add("@Poll", SqlDbType.Int, row.Settings.PollIntervalSeconds);
        command.Add("@Max", SqlDbType.Int, row.Settings.MaxMessagesPerCycle);
        command.Add("@Kinds", SqlDbType.NVarChar, row.AllowedKinds, 100);
        command.Add("@TargetKind", SqlDbType.NVarChar, row.TargetKind, 20);
        command.Add("@Queue", SqlDbType.UniqueIdentifier, row.TargetQueueId);
        command.Add("@Workflow", SqlDbType.UniqueIdentifier, row.TargetWorkflowId);
        command.Add("@U", SqlDbType.UniqueIdentifier, row.UserId);
    }

    /// <summary>Reads view rows.</summary>
    private static async Task<IReadOnlyList<IntakeView>> ReadViewsAsync(SqlCommand command, CancellationToken cancellationToken)
    {
        var list = new List<IntakeView>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var kinds = reader.NullableString(14);
            var cycle = reader.IsDBNull(19) ? null : new IntakeCycleView(
                DateTime.SpecifyKind(reader.GetDateTime(19), DateTimeKind.Utc), reader.NullableDate(20), reader.NullableString(21), reader.GetInt32(22), reader.GetInt32(23), reader.GetInt32(24), reader.GetInt32(25));
            list.Add(new IntakeView(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetGuid(3), reader.GetString(4), reader.NullableString(5), reader.GetString(6), reader.GetString(7),
                reader.NullableString(8), reader.NullableString(9), reader.NullableString(10), reader.GetBoolean(11), reader.GetInt32(12), reader.GetInt32(13),
                kinds is null ? new[] { "pdf", "png", "jpeg", "tiff", "csv", "xlsx" } : kinds.Split(','),
                reader.GetString(15), reader.GetGuid(16), DateTime.SpecifyKind(reader.GetDateTime(17), DateTimeKind.Utc), DateTime.SpecifyKind(reader.GetDateTime(18), DateTimeKind.Utc), cycle));
        }

        return list;
    }
}

/// <summary>The dispatcher's store.</summary>
public sealed class SqlIntakeDispatchStore : IIntakeDispatchStore
{
    private readonly Func<string> _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform connection string.</param>
    public SqlIntakeDispatchStore(Func<string> connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: Stored messages joined to their intake, only where the intake is Running (QA-B1: a Stopped or Paused intake's backlog never fills the batch) and the
    /// message's backoff has passed (EI-R02); numbered per tenant oldest first and ordered by that number, then by age (EI-R11: round-robin by tenant, so the batch
    /// holds every waiting tenant's oldest message before any tenant's second one, and one tenant's backlog can never crowd the others out); READPAST skips rows
    /// another transaction holds.
    /// </remarks>
    public async Task<IReadOnlyList<DispatchCandidate>> ListStoredAsync(int take, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
WITH eligible AS (
    SELECT m.MessageId, m.TenantId, m.IntakeId, m.PayloadJson, m.DispatchAttempts, m.StoredAt,
           ROW_NUMBER() OVER (PARTITION BY m.TenantId ORDER BY m.StoredAt, m.MessageId) AS TenantRank
    FROM intake.Messages m WITH (READPAST)
    JOIN intake.Intakes i ON i.TenantId = m.TenantId AND i.IntakeId = m.IntakeId AND i.Status = N'Running'
    WHERE m.State = N'Stored' AND (m.NextDispatchAt IS NULL OR m.NextDispatchAt <= SYSUTCDATETIME()))
SELECT TOP (@Take) MessageId, TenantId, IntakeId, PayloadJson, DispatchAttempts
FROM eligible
ORDER BY TenantRank, StoredAt, MessageId;";
        command.Add("@Take", SqlDbType.Int, take);
        var list = new List<DispatchCandidate>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(new DispatchCandidate(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.GetString(3), reader.GetInt32(4)));
        }

        return list;
    }

    /// <inheritdoc/>
    public async Task<DispatchTarget?> GetTargetAsync(Guid tenantId, Guid intakeId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT i.Status, i.ProjectId, i.TargetKind, COALESCE(i.TargetQueueId, i.TargetWorkflowId),
       CAST(CASE WHEN q.QueueId IS NOT NULL OR w.WorkflowId IS NOT NULL THEN 1 ELSE 0 END AS BIT), COALESCE(q.ProjectId, w.ProjectId)
FROM intake.Intakes i
LEFT JOIN queues.WorkQueues q ON i.TargetKind = N'Queue' AND q.QueueId = i.TargetQueueId AND q.TenantId = i.TenantId
LEFT JOIN registry.WorkflowDefinitions w ON i.TargetKind = N'Workflow' AND w.WorkflowId = i.TargetWorkflowId AND w.TenantId = i.TenantId AND w.DeletedAt IS NULL
WHERE i.TenantId = @T AND i.IntakeId = @I;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@I", SqlDbType.UniqueIdentifier, intakeId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new DispatchTarget(reader.GetString(0), reader.GetGuid(1), reader.GetString(2), reader.GetGuid(3), reader.GetBoolean(4), reader.NullableGuid(5))
            : null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (one transaction, XACT_ABORT): lock the message row while Stored (else return nothing); read an existing item with (QueueId, Reference); insert one
    /// (status New, priority 0) when none; mark the message Delivered with the item id.
    /// </remarks>
    public async Task<Guid?> DeliverToQueueAsync(Guid messageId, Guid queueId, string reference, string payloadJson, Guid newItemId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF NOT EXISTS (SELECT 1 FROM intake.Messages WITH (UPDLOCK, ROWLOCK) WHERE MessageId = @M AND State = N'Stored')
BEGIN
    COMMIT TRANSACTION;
    SELECT CAST(NULL AS UNIQUEIDENTIFIER);
    RETURN;
END
DECLARE @Item UNIQUEIDENTIFIER = (SELECT ItemId FROM queues.QueueItems WITH (UPDLOCK, HOLDLOCK) WHERE QueueId = @Q AND Reference = @Ref);
IF @Item IS NULL
BEGIN
    SET @Item = @NewItem;
    INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, Reference, InputMetadata)
    VALUES (@Item, @Q, 1, 0, @Payload, @Ref, N'{""v"":1,""source"":""email"",""addedAt"":""' + CONVERT(NVARCHAR(30), SYSUTCDATETIME(), 126) + N'Z""}');
END
UPDATE intake.Messages SET State = N'Delivered', QueueItemId = @Item, DeliveredAt = SYSUTCDATETIME() WHERE MessageId = @M AND State = N'Stored';
COMMIT TRANSACTION;
SELECT @Item;";
        command.Add("@M", SqlDbType.UniqueIdentifier, messageId);
        command.Add("@Q", SqlDbType.UniqueIdentifier, queueId);
        command.Add("@Ref", SqlDbType.NVarChar, reference, 400);
        command.Add("@Payload", SqlDbType.NVarChar, payloadJson, -1);
        command.Add("@NewItem", SqlDbType.UniqueIdentifier, newItemId);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is Guid id ? id : null;
    }

    /// <inheritdoc/>
    public async Task<Guid?> FindQueueItemAsync(Guid queueId, string reference, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT ItemId FROM queues.QueueItems WHERE QueueId = @Q AND Reference = @Ref;";
        command.Add("@Q", SqlDbType.UniqueIdentifier, queueId);
        command.Add("@Ref", SqlDbType.NVarChar, reference, 400);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid id ? id : null;
    }

    /// <inheritdoc/>
    public async Task<Guid?> FindRunForMessageAsync(Guid tenantId, Guid messageId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RunId FROM execution.RunHistory WHERE TenantId = @T AND IntakeMessageId = @M;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@M", SqlDbType.UniqueIdentifier, messageId);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid id ? id : null;
    }

    /// <inheritdoc/>
    public async Task DeferAsync(Guid messageId, TimeSpan delay, bool countAttempt, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
UPDATE intake.Messages SET NextDispatchAt = DATEADD(SECOND, @Seconds, SYSUTCDATETIME()), DispatchAttempts = DispatchAttempts + @Count
WHERE MessageId = @M AND State = N'Stored';";
        command.Add("@M", SqlDbType.UniqueIdentifier, messageId);
        command.Add("@Seconds", SqlDbType.Int, (int)Math.Clamp(delay.TotalSeconds, 1, 86400));
        command.Add("@Count", SqlDbType.Int, countAttempt ? 1 : 0);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (one statement, EI-R11): every Stored message of the tenant whose intake targets a workflow gets NextDispatchAt = now + delay, unless it already waits
    /// longer (a backoff is never shortened); DispatchAttempts is not touched (a wait is not a failure). Queue-bound messages are not touched.
    /// </remarks>
    public async Task<int> DeferTenantRunsAsync(Guid tenantId, TimeSpan delay, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
DECLARE @Until DATETIME2 = DATEADD(SECOND, @Seconds, SYSUTCDATETIME());
UPDATE m SET NextDispatchAt = @Until
FROM intake.Messages m
JOIN intake.Intakes i ON i.TenantId = m.TenantId AND i.IntakeId = m.IntakeId AND i.TargetKind = N'Workflow'
WHERE m.TenantId = @T AND m.State = N'Stored' AND (m.NextDispatchAt IS NULL OR m.NextDispatchAt < @Until);";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@Seconds", SqlDbType.Int, (int)Math.Clamp(delay.TotalSeconds, 1, 86400));
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<bool> MarkDeliveredRunAsync(Guid messageId, Guid runId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE intake.Messages SET State = N'Delivered', RunId = @R, DeliveredAt = SYSUTCDATETIME() WHERE MessageId = @M AND State = N'Stored';";
        command.Add("@M", SqlDbType.UniqueIdentifier, messageId);
        command.Add("@R", SqlDbType.UniqueIdentifier, runId);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task MarkFailedAndPauseAsync(Guid messageId, Guid tenantId, Guid intakeId, string reason, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
UPDATE intake.Messages SET State = N'Failed', ReasonCode = @Reason WHERE MessageId = @M AND State = N'Stored';
UPDATE intake.Intakes SET Status = N'Paused', PausedReason = @Reason, UpdatedAt = SYSUTCDATETIME() WHERE TenantId = @T AND IntakeId = @I AND Status = N'Running';
COMMIT TRANSACTION;";
        command.Add("@M", SqlDbType.UniqueIdentifier, messageId);
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@I", SqlDbType.UniqueIdentifier, intakeId);
        command.Add("@Reason", SqlDbType.NVarChar, reason.Length > 40 ? reason[..40] : reason, 40);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
