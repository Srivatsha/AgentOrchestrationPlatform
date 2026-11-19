// File: SqlSpecImportStore.cs
// SQL Server persistence of import-by-URL jobs (connectors.SpecImportJobs; build-connection-wizard, connection-wizard.md section 5.4, control W16). The Platform API only INSERTS a Pending
// row (tenant, requester, format, the validated URL) and READS the Runner's result back; the Runner claims and completes it (SpecImportWorker). This store never opens a socket.
// Limits are counted inside one transaction under a per-tenant applock held to commit: one open job per requesting user (409), 10 per user per rolling 10 minutes and 30 per tenant
// per rolling hour (429 IMPORT_RATE_LIMITED). Rows older than 24 hours and open rows nobody claimed within 5 minutes are deleted on insert, so a stuck job cannot block its user for
// long and nothing lingers. A job is readable only by the tenant AND the user who requested it (another user's job is the same not-found). Parameterized SQL only.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Application.Connectors.Wizard;
using AgentPlatform.AgentCatalog.Domain.Exceptions;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Import job persistence over SQL Server.</summary>
public sealed class SqlSpecImportStore : ISpecImportStore
{
    private const int MaxPerUserPerTenMinutes = 10;
    private const int MaxPerTenantPerHour = 30;
    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlSpecImportStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Take the tenant's applock (held to commit) so the counts below and the insert are one step per tenant.
    /// 2. Delete rows older than 24 hours and open rows older than 5 minutes (the Runner would have expired them).
    /// 3. An open job of this user is a conflict; 10 per user in 10 minutes or 30 per tenant in an hour is rate limited (429, code IMPORT_RATE_LIMITED).
    /// 4. Insert the Pending row under the pre-generated job id (already audited, WA-F09): tenant, requester, format, optional connection and the URL (the Runner clears the URL when the job finishes).
    /// </remarks>
    public Task<Guid> InsertAsync(Guid tenantId, Guid userId, SpecImportRequest request, Guid jobId, CancellationToken cancellationToken) =>
        SqlConnectorSupport.InTransactionAsync(_connectionString, async (connection, transaction) =>
        {
            await using (var applock = SqlCatalogSupport.Command(
                connection, transaction,
                "DECLARE @rc int; EXEC @rc = sp_getapplock @Resource = @L, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000; IF @rc < 0 THROW 50002, 'Import rate lock not acquired.', 1;",
                ("@L", "spec-import-rate:" + tenantId.ToString("D"))))
            {
                await applock.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await using (var sweep = SqlCatalogSupport.Command(
                connection, transaction,
                @"DELETE FROM connectors.SpecImportJobs WHERE TenantId = @T AND (RequestedAt < DATEADD(HOUR, -24, SYSUTCDATETIME())
                    OR (Status IN (N'Pending', N'Running') AND RequestedAt < DATEADD(MINUTE, -5, SYSUTCDATETIME())));", ("@T", tenantId)))
            {
                await sweep.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (await CountAsync(connection, transaction, "SELECT COUNT(*) FROM connectors.SpecImportJobs WHERE RequestedBy = @U AND Status IN (N'Pending', N'Running');", ("@U", userId), cancellationToken).ConfigureAwait(false) > 0)
            {
                throw new AgentCatalogConflictException("IMPORT_ALREADY_OPEN", "An import of yours is already waiting or running.");
            }

            if (await CountAsync(connection, transaction, "SELECT COUNT(*) FROM connectors.SpecImportJobs WHERE RequestedBy = @U AND RequestedAt > DATEADD(MINUTE, -10, SYSUTCDATETIME());", ("@U", userId), cancellationToken).ConfigureAwait(false) >= MaxPerUserPerTenMinutes
                || await CountAsync(connection, transaction, "SELECT COUNT(*) FROM connectors.SpecImportJobs WHERE TenantId = @T AND RequestedAt > DATEADD(HOUR, -1, SYSUTCDATETIME());", ("@T", tenantId), cancellationToken).ConfigureAwait(false) >= MaxPerTenantPerHour)
            {
                throw new ConnectorRateLimitedException("IMPORT_RATE_LIMITED");
            }

            await using var insert = SqlCatalogSupport.Command(
                connection, transaction,
                "INSERT INTO connectors.SpecImportJobs (JobId, TenantId, ConnectionId, RequestedBy, Format, SourceUrl) VALUES (@J, @T, @C, @U, @F, @S);",
                ("@J", jobId), ("@T", tenantId), ("@C", request.ConnectionId), ("@U", userId), ("@F", request.Format), ("@S", request.Url));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return jobId;
        }, cancellationToken);

    /// <inheritdoc/>
    public async Task<SpecImportJobView?> FindAsync(Guid tenantId, Guid userId, Guid jobId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT JobId, Status, RequestedAt, CompletedAt, OutcomeCode, ProposalJson, SkippedJson
              FROM connectors.SpecImportJobs WHERE JobId = @J AND TenantId = @T AND RequestedBy = @U;",
            ("@J", jobId), ("@T", tenantId), ("@U", userId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var proposal = reader.IsDBNull(5) ? null : reader.GetString(5);
        var skipped = reader.IsDBNull(6) ? null : reader.GetString(6);
        string? manifest = null, title = null, server = null, auth = null;
        var warnings = new List<string>();
        if (proposal is not null)
        {
            using var document = JsonDocument.Parse(proposal);
            var root = document.RootElement;
            manifest = root.TryGetProperty("manifest", out var m) ? m.GetRawText() : null;
            title = Text(root, "title");
            server = Text(root, "serverUrl");
            auth = Text(root, "authType");
            if (root.TryGetProperty("warnings", out var w) && w.ValueKind == JsonValueKind.Array)
            {
                warnings.AddRange(w.EnumerateArray().Select(e => e.GetString() ?? string.Empty));
            }
        }

        var skippedList = new List<ImportSkipped>();
        if (skipped is not null)
        {
            using var document = JsonDocument.Parse(skipped);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                skippedList.Add(new ImportSkipped(Text(item, "name") ?? string.Empty, Text(item, "reason") ?? string.Empty));
            }
        }

        return new SpecImportJobView(
            reader.GetGuid(0), reader.GetString(1), reader.GetDateTime(2), reader.IsDBNull(3) ? null : reader.GetDateTime(3), reader.IsDBNull(4) ? null : reader.GetString(4),
            manifest, title, server, auth, warnings, skippedList);
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(Guid tenantId, Guid userId, Guid jobId, CancellationToken cancellationToken)
    {
        await using var connection = await SqlCatalogSupport.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = SqlCatalogSupport.Command(
            connection, null, "DELETE FROM connectors.SpecImportJobs WHERE JobId = @J AND TenantId = @T AND RequestedBy = @U;", ("@J", jobId), ("@T", tenantId), ("@U", userId));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads a string property of a JSON object, or null when it is missing or not a string.</summary>
    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>Runs a single-value COUNT query inside the open transaction and returns the number.</summary>
    private static async Task<int> CountAsync(Microsoft.Data.SqlClient.SqlConnection connection, Microsoft.Data.SqlClient.SqlTransaction transaction, string sql, (string, object) parameter, CancellationToken cancellationToken)
    {
        await using var command = SqlCatalogSupport.Command(connection, transaction, sql, parameter);
        return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
    }
}
