// File: SqlConnectionApprovalStore.cs
// SQL Server persistence of the ONE APPROVAL per connection (build-connection-wizard, connection-wizard.md section 5.5 points 4 to 6, controls W18 and W19): connectors.ConnectionSubmissions
// and the atomic approval. The approval is ONE transaction that locks, in the migrations' order, the connection (UPDLOCK, HOLDLOCK), then the owned definition version, then the revision,
// compares the revision's row version, hands the LOCKED rows to the service's validation callback (hashes, maker-checker, validators), and only then publishes the version, supersedes
// the old Active revision, activates the new one, moves the pointer and marks the submission Approved. The SQL triggers repeat the author and contributor rules, so a path that skips the
// service still cannot let a contributor approve. Every statement filters by the caller's tenant (same not-found for a foreign id, C2). Parameterized SQL only.
// build-project-connections-b (slice B3b): the approval also locks the definition row (UPDLOCK, HOLDLOCK) after the connection, so the bundle it hands to the validation callback carries the manifests of
// every ever-published version (SE-B10: PublishedAt IS NOT NULL) read under that lock; the bundle carries the newest write-rights result for the revision being activated (SE-B11); and
// ReadViewFactsAsync reads the approver's extra facts (finished query tests, link counts, tools pinned to a removed key). Nothing here reads a query result, a value or a secret.
// build-simple-approvals: the triggers now repeat only the "approver is not the submitter or author" rule, read against tenancy.TenantApprovalSettings (the contributor rule is gone). A submission
// may carry the first project link of the connection (connectors.ConnectionSubmissionLinks): it is inserted with the submission, approved in the approval's own transaction, and withdrawn by a trigger
// when the submission is withdrawn or superseded.

using System.Security.Cryptography;
using System.Text;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Submissions and the atomic approval over SQL Server.</summary>
public sealed class SqlConnectionApprovalStore : IConnectionApprovalStore
{
    private const string SubmissionSelect = @"
        SELECT SubmissionId, ConnectionId, RevisionId, DefinitionVersionId, ManifestSha256, RevisionSha256, SubmittedBy, SubmittedAt, Status, DecidedBy, DecidedAt
        FROM connectors.ConnectionSubmissions ";

    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlConnectionApprovalStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    public async Task<SubmissionBundle?> ReadDraftBundleAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        return await LoadDraftBundleAsync(connection, null, tenantId, connectionId, @lock: false, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<SubmissionBundle?> ReadSubmissionBundleAsync(Guid tenantId, Guid submissionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var submission = await ReadSubmissionAsync(connection, null, tenantId, submissionId, cancellationToken).ConfigureAwait(false);
        return submission is null ? null : await LoadSubmissionBundleAsync(connection, null, tenantId, submission, @lock: false, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<Guid?> FindLatestSubmissionIdAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null, "SELECT TOP 1 SubmissionId FROM connectors.ConnectionSubmissions WHERE ConnectionId = @C AND TenantId = @T ORDER BY SubmittedAt DESC;", ("@C", connectionId), ("@T", tenantId));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Lock the connection (UPDLOCK, HOLDLOCK) in the caller's tenant; an archived one is a conflict. Re-read the Draft bundle under the lock (no Draft is a not-found).
    /// 2. The definition must be owned (409 DEFINITION_NOT_OWNED).
    /// 3. When a replace id is given but the locked Pending submission is not that one (or none is Pending): 409 SUBMISSION_CHANGED (rolls back; the service writes the Error records, SE-1).
    ///    When a submission is Pending: if it is the one the caller chose to replace and <paramref name="mayReplace"/> still accepts it over its LOCKED rows, mark it Superseded (decided by the
    ///    caller) in this transaction; otherwise 409 SUBMISSION_ALREADY_PENDING naming who submitted it (display name only).
    /// 4. The caller's verify callback must still accept the locked rows (the hashes it audited): otherwise 409 SUBMISSION_STALE (and the replacement rolls back with it).
    /// 5. Insert the Pending submission with the hashes the callback computes from the locked rows.
    /// </remarks>
    public Task<SubmissionRecord> InsertSubmissionAsync(
        Guid tenantId, Guid userId, Guid connectionId, Guid submissionId, Func<SubmissionBundle, bool> verify, Func<SubmissionBundle, SubmissionHashes> hash,
        Guid? replaceSubmissionId, Func<SubmissionBundle, bool> mayReplace, CancellationToken cancellationToken, NewLinkRequest? link = null) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await LockConnectionAsync(connection, transaction, tenantId, connectionId, cancellationToken).ConfigureAwait(false);
            var bundle = await LoadDraftBundleAsync(connection, transaction, tenantId, connectionId, @lock: true, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
            if (!bundle.DefinitionOwned)
            {
                throw new AgentCatalogConflictException("DEFINITION_NOT_OWNED", "This connection uses a shared definition: submit it through the definition and connection routes, not the wizard.");
            }

            var pendingRecord = await ReadPendingAsync(connection, transaction, tenantId, connectionId, cancellationToken).ConfigureAwait(false);
            if (replaceSubmissionId is not null && pendingRecord?.SubmissionId != replaceSubmissionId)
            {
                // SE-1: the submission the caller planned to replace is no longer the waiting one: roll back so no claim of a replacement stands.
                throw new AgentCatalogConflictException("SUBMISSION_CHANGED", "The waiting submission changed while you were submitting. Reload and try again.");
            }

            if (pendingRecord is not null)
            {
                var replaceable = false;
                if (replaceSubmissionId == pendingRecord.SubmissionId)
                {
                    var lockedPending = await LoadSubmissionBundleAsync(connection, transaction, tenantId, pendingRecord, @lock: true, cancellationToken).ConfigureAwait(false);
                    replaceable = lockedPending is not null && mayReplace(lockedPending);
                }

                if (!replaceable)
                {
                    var submitter = await DisplayNameAsync(connection, transaction, tenantId, pendingRecord.SubmittedBy, cancellationToken).ConfigureAwait(false) ?? "Another person";
                    throw new AgentCatalogConflictException(
                        "SUBMISSION_ALREADY_PENDING", $"{submitter} already submitted this connection and it is still pending. Ask {submitter}, or a tenant Admin, to submit again or withdraw it.");
                }

                await using var supersede = SqlCatalogSupport.Command(
                    connection, transaction,
                    "UPDATE connectors.ConnectionSubmissions SET Status = N'Superseded', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE SubmissionId = @S AND TenantId = @T AND Status = N'Pending';",
                    ("@U", userId), ("@S", pendingRecord.SubmissionId), ("@T", tenantId));
                if (await supersede.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                {
                    throw new AgentCatalogConflictException("SUBMISSION_ALREADY_PENDING", "This connection is already waiting for approval: try again.");
                }
            }

            if (!verify(bundle))
            {
                throw new AgentCatalogConflictException("SUBMISSION_STALE", "The connection changed while it was being submitted: review it and submit again.");
            }

            var hashes = hash(bundle);
            await using (var insert = SqlCatalogSupport.Command(
                connection, transaction,
                @"INSERT INTO connectors.ConnectionSubmissions (SubmissionId, TenantId, ConnectionId, RevisionId, DefinitionVersionId, ManifestSha256, RevisionSha256, SubmittedBy)
                  VALUES (@S, @T, @C, @R, @V, @M, @H, @U);",
                ("@S", submissionId), ("@T", tenantId), ("@C", connectionId), ("@R", bundle.Revision.RevisionId), ("@V", bundle.DraftVersion?.DefinitionVersionId),
                ("@M", hashes.ManifestSha256), ("@H", hashes.RevisionSha256), ("@U", userId)))
            {
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (link is not null)
            {
                // build-simple-approvals: the first project link and its Pending revision, in the same transaction, tied to this submission.
                try
                {
                    await SqlProjectConnectionLinkStore.InsertLinkWithFirstRevisionAsync(connection, transaction, link with { ConnectionId = connectionId, TenantId = tenantId, UserId = userId }, cancellationToken).ConfigureAwait(false);
                }
                catch (SqlException ex) when (SqlProjectConnectionLinkStore.Translate(ex) is { } refusal)
                {
                    throw new AgentCatalogConflictException(refusal.Code, refusal.Message);
                }

                await using var tie = SqlCatalogSupport.Command(
                    connection, transaction,
                    "INSERT INTO connectors.ConnectionSubmissionLinks (SubmissionId, TenantId, LinkId, RevisionId) VALUES (@S, @T, @L, @R);",
                    ("@S", submissionId), ("@T", tenantId), ("@L", link.LinkId), ("@R", link.RevisionId));
                await tie.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return await ReadSubmissionAsync(connection, transaction, tenantId, submissionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
        }, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>Steps: join the tie row to the link, its revision, the project name and the revision's operation keys, all filtered by the caller's tenant; no tie row is null.</remarks>
    public async Task<SubmissionLinkView?> FindSubmissionLinkAsync(Guid tenantId, Guid submissionId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        Guid linkId, revisionId;
        Guid? projectId, assetId;
        string? projectName, targetType, scopeName;
        string status, dataScope;
        await using (var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT l.LinkId, r.RevisionId, l.ProjectId, p.Name, r.[Status], r.CredentialAssetId, r.CredentialTargetType, r.CredentialScopeName, r.DataScope
              FROM connectors.ConnectionSubmissionLinks sl
              INNER JOIN connectors.ProjectConnectionLinkRevisions r ON r.RevisionId = sl.RevisionId AND r.TenantId = sl.TenantId
              INNER JOIN connectors.ProjectConnectionLinks l ON l.LinkId = sl.LinkId AND l.TenantId = sl.TenantId
              LEFT JOIN projects.Projects p ON p.ProjectId = l.ProjectId AND p.TenantId = l.TenantId
              WHERE sl.SubmissionId = @S AND sl.TenantId = @T;",
            ("@S", submissionId), ("@T", tenantId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            linkId = reader.GetGuid(0);
            revisionId = reader.GetGuid(1);
            projectId = reader.IsDBNull(2) ? null : reader.GetGuid(2);
            projectName = reader.IsDBNull(3) ? null : reader.GetString(3);
            status = reader.GetString(4);
            assetId = reader.IsDBNull(5) ? null : reader.GetGuid(5);
            targetType = reader.IsDBNull(6) ? null : reader.GetString(6);
            scopeName = reader.IsDBNull(7) ? null : reader.GetString(7);
            dataScope = reader.GetString(8);
        }

        var keys = new List<string>();
        await using (var operations = SqlCatalogSupport.Command(
            connection, null, "SELECT OperationKey FROM connectors.ProjectConnectionLinkOperations WHERE RevisionId = @R AND TenantId = @T ORDER BY OperationKey;", ("@R", revisionId), ("@T", tenantId)))
        await using (var reader = await operations.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                keys.Add(reader.GetString(0));
            }
        }

        return new SubmissionLinkView(linkId, revisionId, projectId, projectName, status, assetId, targetType, scopeName, dataScope, keys);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Find the submission (tenant filtered) to learn its connection; lock the connection, then the definition row (SE-B10: the bundle then reads every ever-published manifest under that lock), then the definition version it names, then re-read the submission and the revision.
    /// 2. The revision must be the submitted Draft and its row version must equal the If-Match token (stale conflict).
    /// 3. Run the service's validation over the locked bundle (status, maker-checker, recomputed hashes versus the echo, validators). It throws on any refusal and nothing has changed.
    /// 4. Publish the version (publisher = approver, the manifest hash computed here), supersede the old Active revision, activate the revision, move ActiveRevisionId and mark the
    ///    submission Approved by the approver. The triggers refuse an approver who is the submitter or the author while the tenant requires a second person, and roll everything back.
    /// 5. When the submission carries a tied first project link (connectors.ConnectionSubmissionLinks), approve its Pending revision in the same transaction with the link store's own approval core,
    ///    after the connection is Active; any refusal rolls back the whole approval.
    /// </remarks>
    public Task ApproveAsync(
        Guid tenantId, Guid approverId, Guid submissionId, byte[] expectedRowVersion, Action<SubmissionBundle> validate, CancellationToken cancellationToken,
        Func<ApprovalSnapshot, string?>? linkValidate = null) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            var first = await ReadSubmissionAsync(connection, transaction, tenantId, submissionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
            var activeRevisionId = await LockConnectionAsync(connection, transaction, tenantId, first.ConnectionId, cancellationToken).ConfigureAwait(false);
            await LockDefinitionAsync(connection, transaction, tenantId, first.ConnectionId, cancellationToken).ConfigureAwait(false);
            var submission = await ReadSubmissionAsync(connection, transaction, tenantId, submissionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
            var bundle = await LoadSubmissionBundleAsync(connection, transaction, tenantId, submission, @lock: true, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();

            if (string.Equals(submission.Status, "Pending", StringComparison.Ordinal)
                && !SqlCatalogSupport.RowVersionMatches(bundle.Revision.RowVersion, expectedRowVersion))
            {
                throw new AgentCatalogConflictException(SqlCatalogSupport.StaleVersionMessage);
            }

            validate(bundle);

            if (!string.Equals(bundle.Revision.Status, "Draft", StringComparison.Ordinal))
            {
                throw new AgentCatalogConflictException("SUBMISSION_STALE", "The revision is no longer a draft.");
            }

            if (bundle.DraftVersion is { } version)
            {
                if (!string.Equals(version.Status, "Draft", StringComparison.Ordinal))
                {
                    throw new AgentCatalogConflictException("SUBMISSION_STALE", "The definition version is no longer a draft.");
                }

                var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version.ManifestJson))).ToLowerInvariant();
                await using var publish = SqlCatalogSupport.Command(
                    connection, transaction,
                    @"UPDATE connectors.ConnectorDefinitionVersions
                      SET Status = N'Published', PublishedBy = @U, PublishedAt = SYSUTCDATETIME(), ManifestSha256 = @H, StatusChangedBy = @U, StatusChangedAt = SYSUTCDATETIME()
                      WHERE DefinitionVersionId = @V AND Status = N'Draft';",
                    ("@U", approverId), ("@H", sha), ("@V", version.DefinitionVersionId));
                if (await publish.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                {
                    throw new AgentCatalogConflictException("SUBMISSION_STALE", "The definition version is no longer a draft.");
                }
            }

            if (activeRevisionId is { } previous)
            {
                await using var supersede = SqlCatalogSupport.Command(
                    connection, transaction, "UPDATE connectors.ConnectionRevisions SET Status = N'Superseded' WHERE RevisionId = @P AND Status = N'Active';", ("@P", previous));
                await supersede.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var activate = SqlCatalogSupport.Command(
                connection, transaction,
                "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @U, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R AND Status = N'Draft';",
                ("@U", approverId), ("@R", bundle.Revision.RevisionId)))
            {
                if (await activate.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                {
                    throw new AgentCatalogConflictException("SUBMISSION_STALE", "The revision is no longer a draft.");
                }
            }

            await using (var pointer = SqlCatalogSupport.Command(
                connection, transaction, "UPDATE connectors.Connections SET ActiveRevisionId = @R WHERE ConnectionId = @C;", ("@R", bundle.Revision.RevisionId), ("@C", bundle.Connection.ConnectionId)))
            {
                await pointer.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var decide = SqlCatalogSupport.Command(
                connection, transaction,
                "UPDATE connectors.ConnectionSubmissions SET Status = N'Approved', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE SubmissionId = @S AND Status = N'Pending';",
                ("@U", approverId), ("@S", submissionId));
            if (await decide.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                throw new AgentCatalogConflictException("SUBMISSION_NOT_PENDING", "This submission is no longer waiting for approval.");
            }

            // build-simple-approvals: the first project link requested with the connection is approved by the same approver in the same transaction, after the connection is Active (the link re-check reads
            // the connection as the approval just left it). A refusal rolls back the whole approval.
            await using (var tied = SqlCatalogSupport.Command(
                connection, transaction, "SELECT RevisionId FROM connectors.ConnectionSubmissionLinks WHERE SubmissionId = @S AND TenantId = @T;", ("@S", submissionId), ("@T", tenantId)))
            {
                if (await tied.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid linkRevisionId)
                {
                    try
                    {
                        await SqlProjectConnectionLinkStore.ApproveCoreAsync(connection, transaction, tenantId, linkRevisionId, approverId, null, null, linkValidate, cancellationToken).ConfigureAwait(false);
                    }
                    catch (AgentPlatform.AgentCatalog.Domain.Exceptions.ProjectConnectionLinkException refusal)
                    {
                        throw new AgentCatalogConflictException(refusal.Code, refusal.Message);
                    }
                    catch (SqlException ex) when (SqlProjectConnectionLinkStore.Translate(ex) is { } translated)
                    {
                        throw new AgentCatalogConflictException(translated.Code, translated.Message);
                    }
                }
            }

            return true;
        }, cancellationToken);

    /// <inheritdoc/>
    public Task WithdrawAsync(Guid tenantId, Guid userId, Guid submissionId, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            var submission = await ReadSubmissionAsync(connection, transaction, tenantId, submissionId, cancellationToken).ConfigureAwait(false) ?? throw new AgentCatalogNotFoundException();
            await LockConnectionAsync(connection, transaction, tenantId, submission.ConnectionId, cancellationToken).ConfigureAwait(false);
            await using var withdraw = SqlCatalogSupport.Command(
                connection, transaction,
                "UPDATE connectors.ConnectionSubmissions SET Status = N'Withdrawn', DecidedBy = @U, DecidedAt = SYSUTCDATETIME() WHERE SubmissionId = @S AND TenantId = @T AND Status = N'Pending';",
                ("@U", userId), ("@S", submissionId), ("@T", tenantId));
            if (await withdraw.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            {
                throw new AgentCatalogConflictException("SUBMISSION_NOT_PENDING", "Only a submission that is waiting for approval can be withdrawn.");
            }

            return true;
        }, cancellationToken);

    /// <summary>Locks the row of the connection's definition (UPDLOCK, HOLDLOCK) in the tenant, after the connection lock (the order every wizard writer uses); a missing definition is a not-found.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The open transaction.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection whose definition is locked.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task.</returns>
    private static async Task LockDefinitionAsync(SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        Guid definitionId;
        await using (var find = SqlCatalogSupport.Command(
            connection, transaction, "SELECT DefinitionId FROM connectors.Connections WHERE ConnectionId = @C AND TenantId = @T;", ("@C", connectionId), ("@T", tenantId)))
        {
            definitionId = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid found ? found : throw new AgentCatalogNotFoundException();
        }

        // A primary-key lookup, exactly as the wizard save locks it, so both take the same single-row lock in the same order (connection, then definition).
        await using var command = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT DefinitionId FROM connectors.ConnectorDefinitions WITH (UPDLOCK, HOLDLOCK) WHERE DefinitionId = @D AND TenantId = @T;", ("@D", definitionId), ("@T", tenantId));
        if (await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not Guid)
        {
            throw new AgentCatalogNotFoundException();
        }
    }

    /// <summary>Locks the connection row in the tenant and returns its ActiveRevisionId; not-found when absent, conflict when archived.</summary>
    private static async Task<Guid?> LockConnectionAsync(SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT ActiveRevisionId, CASE WHEN ArchivedAt IS NULL THEN 0 ELSE 1 END FROM connectors.Connections WITH (UPDLOCK, HOLDLOCK) WHERE ConnectionId = @C AND TenantId = @T;",
            ("@C", connectionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new AgentCatalogNotFoundException();
        }

        var active = reader.IsDBNull(0) ? (Guid?)null : reader.GetGuid(0);
        if (reader.GetInt32(1) == 1)
        {
            throw new AgentCatalogConflictException("The connection is archived.");
        }

        return active;
    }

    /// <summary>Loads the bundle of a connection's current Draft revision.</summary>
    private static async Task<SubmissionBundle?> LoadDraftBundleAsync(
        SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid connectionId, bool @lock, CancellationToken cancellationToken)
    {
        await using var find = SqlCatalogSupport.Command(
            connection, transaction, "SELECT RevisionId FROM connectors.ConnectionRevisions WHERE ConnectionId = @C AND TenantId = @T AND Status = N'Draft';", ("@C", connectionId), ("@T", tenantId));
        var revisionId = await find.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
        return revisionId is null ? null : await LoadBundleAsync(connection, transaction, tenantId, connectionId, revisionId.Value, null, @lock, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Loads the bundle a submission names.</summary>
    private static Task<SubmissionBundle?> LoadSubmissionBundleAsync(
        SqlConnection connection, SqlTransaction? transaction, Guid tenantId, SubmissionRecord submission, bool @lock, CancellationToken cancellationToken) =>
        LoadBundleAsync(connection, transaction, tenantId, submission.ConnectionId, submission.RevisionId, submission, @lock, cancellationToken);

    /// <summary>Reads the rows a submission or an approval is computed from.</summary>
    /// <remarks>
    /// Steps:
    /// 1. The connection summary (with whether its definition is owned) and the revision; the Active revision when there is one.
    /// 2. The definition version: the one the submission names, or (a new submission) the definition's current Draft; the newest Published version for the diff.
    /// 3. The contributors of the revision AND of the submitted definition version (WA-F01: whoever inserted or edited the version counts, with or without a Draft revision). With <paramref name="lock"/> the version rows are read WITH (UPDLOCK, HOLDLOCK).
    /// </remarks>
    private static async Task<SubmissionBundle?> LoadBundleAsync(
        SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid connectionId, Guid revisionId, SubmissionRecord? submission, bool @lock, CancellationToken cancellationToken)
    {
        ConnectionSummary summary;
        await using (var command = SqlCatalogSupport.Command(
            connection, transaction,
            @"SELECT c.ConnectionId, c.DefinitionId, d.[Key], c.Name, c.Description, c.ActiveRevisionId, c.CreatedAt, c.ArchivedAt, c.[RowVersion],
                     CASE WHEN d.OwnerConnectionId = c.ConnectionId THEN 1 ELSE 0 END
              FROM connectors.Connections c
              INNER JOIN connectors.ConnectorDefinitions d ON d.DefinitionId = c.DefinitionId AND d.TenantId = c.TenantId
              WHERE c.ConnectionId = @C AND c.TenantId = @T;",
            ("@C", connectionId), ("@T", tenantId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            summary = new ConnectionSummary(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.IsDBNull(5) ? null : reader.GetGuid(5),
                reader.GetDateTime(6), !reader.IsDBNull(7), SqlConnectorSupport.Token(reader, 8), reader.GetInt32(9) == 1);
        }

        var revision = await SqlConnectionStore.ReadRevisionAsync(connection, transaction, tenantId, revisionId, cancellationToken).ConfigureAwait(false);
        if (revision is null || revision.ConnectionId != connectionId)
        {
            return null;
        }

        var active = summary.ActiveRevisionId is { } activeId && activeId != revisionId
            ? await SqlConnectionStore.ReadRevisionAsync(connection, transaction, tenantId, activeId, cancellationToken).ConfigureAwait(false)
            : null;

        Guid? draftVersionId = submission is not null ? submission.DefinitionVersionId : null;
        if (submission is null && summary.DefinitionOwned)
        {
            await using var findDraft = SqlCatalogSupport.Command(
                connection, transaction, "SELECT DefinitionVersionId FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D AND TenantId = @T AND Status = N'Draft';", ("@D", summary.DefinitionId), ("@T", tenantId));
            draftVersionId = await findDraft.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
        }

        var draftVersion = draftVersionId is { } dv
            ? await SqlConnectorDefinitionStore.ReadVersionAsync(connection, transaction, tenantId, dv, cancellationToken, lockRow: @lock && transaction is not null).ConfigureAwait(false)
            : null;

        DefinitionVersionRecord? published = null;
        if (summary.DefinitionOwned)
        {
            await using var findPublished = SqlCatalogSupport.Command(
                connection, transaction,
                @"SELECT TOP 1 DefinitionVersionId FROM connectors.ConnectorDefinitionVersions
                  WHERE DefinitionId = @D AND TenantId = @T AND Status = N'Published' AND DefinitionVersionId <> ISNULL(@Skip, '00000000-0000-0000-0000-000000000000') ORDER BY VersionNumber DESC;",
                ("@D", summary.DefinitionId), ("@T", tenantId), ("@Skip", draftVersionId));
            var publishedId = await findPublished.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as Guid?;
            published = publishedId is { } pv
                ? await SqlConnectorDefinitionStore.ReadVersionAsync(connection, transaction, tenantId, pv, cancellationToken).ConfigureAwait(false)
                : null;
        }

        var contributors = new List<Guid>();
        await using (var list = SqlCatalogSupport.Command(
            connection, transaction,
            @"SELECT UserId FROM connectors.ConnectionDraftContributors WHERE RevisionId = @R AND TenantId = @T
              UNION
              SELECT UserId FROM connectors.DefinitionDraftContributors WHERE DefinitionVersionId = @V AND TenantId = @T;",
            ("@R", revisionId), ("@T", tenantId), ("@V", draftVersionId)))
        await using (var reader = await list.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                contributors.Add(reader.GetGuid(0));
            }
        }

        // Display names (never e-mail) of the submitter and contributors, only for users who belong to this tenant.
        var ids = contributors.ToList();
        if (submission is not null)
        {
            ids.Add(submission.SubmittedBy);
        }

        var names = new Dictionary<Guid, string>();
        foreach (var id in ids.Distinct())
        {
            await using var nameCommand = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT u.DisplayName FROM tenancy.Users u INNER JOIN tenancy.TenantUsers tu ON tu.UserId = u.UserId WHERE u.UserId = @U AND tu.TenantId = @T;", ("@U", id), ("@T", tenantId));
            if (await nameCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is string display)
            {
                names[id] = display;
            }
        }

        // SQL Server: the typed details are part of the revision content, so the bundle (and its hash) carries them (null for other engines).
        var details = await SqlRelationalDetailsStore.ReadInAsync(connection, transaction, tenantId, connectionId, revisionId, cancellationToken).ConfigureAwait(false);
        var activeDetails = active is null ? null : await SqlRelationalDetailsStore.ReadInAsync(connection, transaction, tenantId, connectionId, active.RevisionId, cancellationToken).ConfigureAwait(false);
        // Mailbox (build-email-intake): the same for the mailbox details (null for other engines).
        var mailbox = await SqlMailboxDetailsStore.ReadInAsync(connection, transaction, tenantId, connectionId, revisionId, cancellationToken).ConfigureAwait(false);
        var activeMailbox = active is null ? null : await SqlMailboxDetailsStore.ReadInAsync(connection, transaction, tenantId, connectionId, active.RevisionId, cancellationToken).ConfigureAwait(false);
        // SE-B10: when an owned Draft is in play, every ever-published manifest (read under the definition lock at approval, so the key re-check cannot race a publish).
        IReadOnlyList<string>? everPublished = null;
        if (summary.DefinitionOwned && draftVersion is { Status: "Draft" })
        {
            var manifests = new List<string>();
            await using var read = SqlCatalogSupport.Command(
                connection, transaction,
                "SELECT ManifestJson FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D AND TenantId = @T AND PublishedAt IS NOT NULL ORDER BY VersionNumber;",
                ("@D", summary.DefinitionId), ("@T", tenantId));
            await using var manifestReader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await manifestReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                manifests.Add(manifestReader.GetString(0));
            }

            everPublished = manifests;
        }

        var rights = details is null ? null : await ReadWriteRightsAsync(connection, transaction, tenantId, connectionId, revision, active, details, activeDetails, cancellationToken).ConfigureAwait(false);
        return new SubmissionBundle(submission, summary, revision, active, draftVersion, published, contributors, summary.DefinitionOwned, names, details, activeDetails, mailbox, activeMailbox, everPublished, rights);
    }

    /// <summary>Reads the newest known write-rights result for the revision being activated (SE-B11).</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The open transaction, or null.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="revision">The revision being activated.</param>
    /// <param name="active">The Active revision, or null.</param>
    /// <param name="details">The revision's relational details.</param>
    /// <param name="activeDetails">The Active revision's relational details, or null.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The newest fact, or null when none exists.</returns>
    /// <remarks>
    /// Steps:
    /// 1. The newest Completed Connection Test job (outcome OK) of the revision itself THAT TESTED THE REVISION'S CURRENT TARGET: its TestedTargetSha256 must equal the digest of the revision's
    ///    credential pair and server/port/database as read now (under the approval lock at approval; a Draft is edited in place, so an older Test of another pair or destination is no evidence). A job with
    ///    no digest (before migration 0073, or one the Runner could not pin) is no evidence. Its warning codes are the fact (the Runner marks an unanswered probe LOGIN_RIGHTS_UNKNOWN).
    /// 2. When the Active revision has the SAME login (credential pair) and the SAME server, port and database, the newest query test job on the Active revision whose result document still exists (not purged:
    ///    a query test runs only on the Active revision, SE-B01, and its result is kept 15 minutes) with its writeRights object checked=true or not.
    /// 3. "Latest" is the job that finished last (CompletedAt, UTC); a test before it does not count once a newer one exists.
    /// </remarks>
    private static async Task<WriteRightsFact?> ReadWriteRightsAsync(
        SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid connectionId, ConnectionRevisionRecord revision, ConnectionRevisionRecord? active,
        RelationalDetailsRecord details, RelationalDetailsRecord? activeDetails, CancellationToken cancellationToken)
    {
        var facts = new List<WriteRightsFact?>();
        await using (var command = SqlCatalogSupport.Command(
            connection, transaction,
            @"SELECT TOP (1) CompletedAt, WarningCodes FROM connectors.RelationalIntrospectionJobs
              WHERE TenantId = @T AND ConnectionId = @C AND RevisionId = @R AND JobKind = N'Test' AND Status = N'Completed' AND OutcomeCode = N'OK' AND CompletedAt IS NOT NULL
                AND TestedTargetSha256 = @H
              ORDER BY CompletedAt DESC;",
            ("@T", tenantId), ("@C", connectionId), ("@R", revision.RevisionId), ("@H", WriteRightsRule.TargetHash(revision, details))))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                facts.Add(WriteRightsRule.FromTestJob(reader.GetDateTime(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
            }
        }

        var sameLogin = active is not null && activeDetails is not null
            && string.Equals(active.CredentialTargetType, revision.CredentialTargetType, StringComparison.Ordinal)
            && string.Equals(active.CredentialScopeName, revision.CredentialScopeName, StringComparison.Ordinal)
            && string.Equals(activeDetails.Server, details.Server, StringComparison.OrdinalIgnoreCase) && activeDetails.Port == details.Port
            && string.Equals(activeDetails.Database, details.Database, StringComparison.OrdinalIgnoreCase);
        if (sameLogin)
        {
            await using var command = SqlCatalogSupport.Command(
                connection, transaction,
                @"SELECT TOP (1) j.CompletedAt, p.ResultJson FROM connectors.RelationalIntrospectionJobs j
                  INNER JOIN connectors.RelationalQueryTestPayloads p ON p.JobId = j.JobId AND p.TenantId = j.TenantId
                  WHERE j.TenantId = @T AND j.ConnectionId = @C AND j.RevisionId = @A AND j.JobKind = N'QueryTest' AND j.Status IN (N'Completed', N'Failed') AND j.CompletedAt IS NOT NULL
                    AND p.ResultJson IS NOT NULL AND p.ResultPurgeAfter > SYSUTCDATETIME()
                  ORDER BY j.CompletedAt DESC;",
                ("@T", tenantId), ("@C", connectionId), ("@A", active!.RevisionId));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                facts.Add(WriteRightsRule.FromQueryTestResult(reader.GetDateTime(0), reader.GetString(1)));
            }
        }

        return WriteRightsRule.Newest(facts);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. The connection's finished query tests (Completed, outcome OK, with a payload), newest first, at most 500: the hash of the text that ran and the hash of the declarations it was run with (computed from the
    ///    retained payload; never the text or any value is returned).
    /// 2. For each asked key: how many distinct live links (not removed) have a Pending revision, or their Approved revision, that lists the key.
    /// 3. For each removed key: the published, non-archived tools pinned to it on this connection (name and version number).
    /// All statements filter by tenant and connection and use parameters only (keys go through OPENJSON of a JSON array parameter, never concatenated).
    /// </remarks>
    public async Task<ApprovalViewFacts> ReadViewFactsAsync(
        Guid tenantId, Guid connectionId, IReadOnlyCollection<string> linkKeys, IReadOnlyCollection<string> removedKeys, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        var tests = new List<QueryTestEvidence>();
        await using (var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT TOP (500) p.QueryTextSha256, p.ParametersJson, j.CompletedAt FROM connectors.RelationalIntrospectionJobs j
              INNER JOIN connectors.RelationalQueryTestPayloads p ON p.JobId = j.JobId AND p.TenantId = j.TenantId
              WHERE j.TenantId = @T AND j.ConnectionId = @C AND j.JobKind = N'QueryTest' AND j.Status = N'Completed' AND j.OutcomeCode = N'OK' AND j.CompletedAt IS NOT NULL
              ORDER BY j.CompletedAt DESC;",
            ("@T", tenantId), ("@C", connectionId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                tests.Add(new QueryTestEvidence(reader.GetString(0).Trim(), QueryDeclarations.HashPayload(reader.GetString(1)), reader.GetDateTime(2)));
            }
        }

        var links = new Dictionary<string, int>(StringComparer.Ordinal);
        if (linkKeys.Count > 0)
        {
            await using var command = SqlCatalogSupport.Command(
                connection, null,
                @"SELECT o.OperationKey, COUNT(DISTINCT l.LinkId)
                  FROM connectors.ProjectConnectionLinks l
                  INNER JOIN connectors.ProjectConnectionLinkRevisions r ON r.LinkId = l.LinkId AND r.TenantId = l.TenantId
                       AND (r.[Status] = N'Pending' OR r.RevisionId = l.ApprovedRevisionId) AND r.DataScope = N'Selected'
                  INNER JOIN connectors.ProjectConnectionLinkOperations o ON o.RevisionId = r.RevisionId AND o.TenantId = r.TenantId
                  WHERE l.TenantId = @T AND l.ConnectionId = @C AND l.RemovedAt IS NULL AND o.OperationKey IN (SELECT [value] FROM OPENJSON(@Keys))
                  GROUP BY o.OperationKey;",
                ("@T", tenantId), ("@C", connectionId), ("@Keys", System.Text.Json.JsonSerializer.Serialize(linkKeys)));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                links[reader.GetString(0)] = reader.GetInt32(1);
            }
        }

        var pinned = new Dictionary<string, IReadOnlyList<PinnedToolRef>>(StringComparer.Ordinal);
        if (removedKeys.Count > 0)
        {
            await using var command = SqlCatalogSupport.Command(
                connection, null,
                @"SELECT tv.DefinitionOperationKey, t.Name, tv.VersionNumber
                  FROM agents.ToolVersions tv
                  INNER JOIN agents.Tools t ON t.ToolId = tv.ToolId
                  WHERE t.TenantId = @T AND t.ArchivedAt IS NULL AND tv.ConnectionId = @C AND tv.Status = N'Published'
                    AND tv.DefinitionOperationKey IN (SELECT [value] FROM OPENJSON(@Keys))
                  ORDER BY t.Name, tv.VersionNumber;",
                ("@T", tenantId), ("@C", connectionId), ("@Keys", System.Text.Json.JsonSerializer.Serialize(removedKeys)));
            var lists = new Dictionary<string, List<PinnedToolRef>>(StringComparer.Ordinal);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var key = reader.GetString(0);
                if (!lists.TryGetValue(key, out var list))
                {
                    list = new List<PinnedToolRef>();
                    lists[key] = list;
                }

                if (list.Count < 50)
                {
                    list.Add(new PinnedToolRef(reader.GetString(1), reader.GetInt32(2)));
                }
            }

            foreach (var (key, list) in lists)
            {
                pinned[key] = list;
            }
        }

        return new ApprovalViewFacts(tests, links, pinned);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps: parameterized SQL over tenancy.TenantUserRoles, RolePermissions and Permissions for the code within the explicit tenant (the grant chain the permission checker reads),
    /// joined to tenancy.Users for the display name; e-mail is never selected.
    /// </remarks>
    public async Task<IReadOnlyList<PersonRef>> ListUsersWithPermissionAsync(Guid tenantId, string permissionCode, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT DISTINCT u.UserId, u.DisplayName
              FROM tenancy.TenantUserRoles tur
              INNER JOIN tenancy.RolePermissions rp ON rp.RoleId = tur.RoleId
              INNER JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId
              INNER JOIN tenancy.Users u ON u.UserId = tur.UserId
              WHERE tur.TenantId = @T AND p.Code = @P;",
            ("@T", tenantId), ("@P", permissionCode));
        var people = new List<PersonRef>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            people.Add(new PersonRef(reader.GetGuid(0), reader.GetString(1)));
        }

        return people;
    }

    /// <summary>The connection's Pending submission (at most one, by the unique index), or null.</summary>
    private static async Task<SubmissionRecord?> ReadPendingAsync(SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction, "SELECT SubmissionId FROM connectors.ConnectionSubmissions WHERE ConnectionId = @C AND TenantId = @T AND Status = N'Pending';", ("@C", connectionId), ("@T", tenantId));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is Guid id
            ? await ReadSubmissionAsync(connection, transaction, tenantId, id, cancellationToken).ConfigureAwait(false)
            : null;
    }

    /// <summary>The display name (never e-mail) of a user who belongs to the tenant, or null.</summary>
    private static async Task<string?> DisplayNameAsync(SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT u.DisplayName FROM tenancy.Users u INNER JOIN tenancy.TenantUsers tu ON tu.UserId = u.UserId WHERE u.UserId = @U AND tu.TenantId = @T;", ("@U", userId), ("@T", tenantId));
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
    }

    /// <summary>Reads one submission of the tenant.</summary>
    private static async Task<SubmissionRecord?> ReadSubmissionAsync(SqlConnection connection, SqlTransaction? transaction, Guid tenantId, Guid submissionId, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(connection, transaction, SubmissionSelect + "WHERE SubmissionId = @S AND TenantId = @T;", ("@S", submissionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? new SubmissionRecord(
                reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetString(4).Trim(), reader.GetString(5).Trim(), reader.GetGuid(6),
                reader.GetDateTime(7), reader.GetString(8), reader.IsDBNull(9) ? null : reader.GetGuid(9), reader.IsDBNull(10) ? null : reader.GetDateTime(10))
            : null;
    }
}
