// File: SqlArtifactStores.cs
// SQL implementations of the artifact ports over migration 0045 (artifacts.Artifacts, artifacts.TenantArtifactSettings,
// artifacts.ArtifactAccessLog), plain parameterised ADO.NET like the catalog stores. Every statement filters by tenant, so a foreign
// artifact is indistinguishable from a missing one (C2). The triggers of the migration repeat the integrity rules (tenancy, immutable
// identity, forward-only state), so these stores need not be trusted with them.
//
// The Platform API's database role cannot INSERT, UPDATE or DELETE artifacts.Artifacts (platform_api_restrictions, C40): it registers
// only SqlArtifactMetadataReader, never SqlArtifactMetadataStore.

using AgentPlatform.Artifacts.Application.Interfaces;
using AgentPlatform.Artifacts.Domain;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.Artifacts.Infrastructure;

/// <summary>Reads artifact rows (the read-only half; the Platform API holds only this).</summary>
public class SqlArtifactMetadataReader : IArtifactMetadataReader
{
    /// <summary>The select list shared by every row-returning query (alias a = Artifacts, s = TenantArtifactSettings).</summary>
    protected const string SelectColumns = @"
        a.ArtifactId, a.TenantId, a.ProjectId, a.RunId, a.NodeKey, a.ToolVersionId, a.State, a.SizeBytes, a.RecordCount, a.CreatedAt, a.ExpiresAt,
        CASE WHEN DATEADD(DAY, COALESCE(s.RetentionDays, 30), a.CreatedAt) < a.ExpiresAt THEN DATEADD(DAY, COALESCE(s.RetentionDays, 30), a.CreatedAt) ELSE a.ExpiresAt END AS EffectiveExpiresAt,
        a.KekId, a.WrappedDek, a.DekNonce, a.ContentNonce, a.CiphertextSha256, a.ContentType, a.IntakeMessageId";

    /// <summary>The connection string of the platform database.</summary>
    protected readonly string ConnectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlArtifactMetadataReader(string connectionString) => ConnectionString = connectionString;

    /// <inheritdoc/>
    public async Task<ArtifactMetadata?> FindAsync(Guid tenantId, Guid artifactId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $@"SELECT {SelectColumns}
            FROM artifacts.Artifacts a LEFT JOIN artifacts.TenantArtifactSettings s ON s.TenantId = a.TenantId
            WHERE a.TenantId = @T AND a.ArtifactId = @A;";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@A", artifactId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Map(reader) : null;
    }

    /// <summary>Maps one row of <see cref="SelectColumns"/>.</summary>
    /// <param name="r">A reader positioned on a row.</param>
    /// <returns>The metadata.</returns>
    protected static ArtifactMetadata Map(SqlDataReader r)
    {
        ArtifactCrypto? crypto = r.IsDBNull(12) || r.IsDBNull(13) || r.IsDBNull(14) || r.IsDBNull(15) || r.IsDBNull(16)
            ? null
            : new ArtifactCrypto(r.GetString(12), (byte[])r[13], (byte[])r[14], (byte[])r[15], r.GetString(16).Trim());
        return new ArtifactMetadata(
            r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.IsDBNull(3) ? Guid.Empty : r.GetGuid(3), r.GetGuid(4), r.IsDBNull(5) ? null : r.GetGuid(5),
            r.GetString(6), r.GetInt64(7), r.GetInt32(8), DateTime.SpecifyKind(r.GetDateTime(9), DateTimeKind.Utc), DateTime.SpecifyKind(r.GetDateTime(10), DateTimeKind.Utc),
            DateTime.SpecifyKind(r.GetDateTime(11), DateTimeKind.Utc), crypto, r.GetString(17), r.IsDBNull(18) ? null : r.GetGuid(18));
    }
}

/// <summary>Reads and writes artifact rows (the Runner).</summary>
public sealed class SqlArtifactMetadataStore : SqlArtifactMetadataReader, IArtifactMetadataStore
{
    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlArtifactMetadataStore(string connectionString)
        : base(connectionString)
    {
    }

    /// <inheritdoc/>
    public async Task<int> GetRetentionDaysAsync(Guid tenantId, CancellationToken cancellationToken) =>
        await SqlArtifactSettingsStore.ReadRetentionAsync(ConnectionString, tenantId, cancellationToken).ConfigureAwait(false);

    /// <inheritdoc/>
    public async Task<ArtifactUsage> GetUsageAsync(Guid tenantId, Guid runId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"SELECT COUNT(CASE WHEN RunId = @R THEN 1 END),
                                       COALESCE(SUM(CASE WHEN RunId = @R THEN SizeBytes END), 0),
                                       COALESCE(SUM(SizeBytes), 0)
                                FROM artifacts.Artifacts WHERE TenantId = @T AND State <> N'Deleted';";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@R", runId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new ArtifactUsage(reader.GetInt32(0), reader.GetInt64(1), reader.GetInt64(2));
    }

    /// <inheritdoc/>
    public async Task InsertPendingAsync(NewArtifactRow row, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"INSERT INTO artifacts.Artifacts (ArtifactId, TenantId, ProjectId, RunId, IntakeMessageId, NodeKey, ToolVersionId, State, SizeBytes, RecordCount, ExpiresAt, ContentType)
                                VALUES (@A, @T, @P, @R, @M, @N, @V, N'Pending', @S, @C, @E, @CT);";
        command.Parameters.AddWithValue("@A", row.ArtifactId);
        command.Parameters.AddWithValue("@T", row.TenantId);
        command.Parameters.AddWithValue("@P", (object?)row.ProjectId ?? DBNull.Value);
        // build-email-intake Q1: an intake artifact has no run (RunId NULL) and names its intake message instead.
        command.Parameters.Add(new SqlParameter("@R", System.Data.SqlDbType.UniqueIdentifier) { Value = row.IntakeMessageId is null ? row.RunId : DBNull.Value });
        command.Parameters.Add(new SqlParameter("@M", System.Data.SqlDbType.UniqueIdentifier) { Value = (object?)row.IntakeMessageId ?? DBNull.Value });
        command.Parameters.AddWithValue("@N", row.NodeKey);
        command.Parameters.AddWithValue("@V", (object?)row.ToolVersionId ?? DBNull.Value);
        command.Parameters.AddWithValue("@S", row.SizeBytes);
        command.Parameters.AddWithValue("@C", row.RecordCount);
        command.Parameters.AddWithValue("@E", row.ExpiresAt);
        command.Parameters.AddWithValue("@CT", row.ContentType);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Open a transaction and take an exclusive applock named for the tenant (held to commit), so quota checks of one tenant run one at a time (S11).
    /// 2. Read the usage; when the run or the tenant would pass a quota, return the code and insert nothing.
    /// 3. Insert the Pending row and commit, which releases the lock.
    /// </remarks>
    public async Task<string?> InsertPendingWithinQuotaAsync(NewArtifactRow row, int maxArtifactsPerRun, long maxBytesPerRun, long maxBytesPerTenant, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = @"DECLARE @rc int;
            EXEC @rc = sp_getapplock @Resource = @Lock, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000;
            IF @rc < 0 THROW 50001, 'Artifact quota lock not acquired.', 1;
            DECLARE @RunCount int, @RunBytes bigint, @TenantBytes bigint;
            SELECT @RunCount = COUNT(CASE WHEN RunId = @R THEN 1 END),
                   @RunBytes = COALESCE(SUM(CASE WHEN RunId = @R THEN SizeBytes END), 0),
                   @TenantBytes = COALESCE(SUM(SizeBytes), 0)
            FROM artifacts.Artifacts WHERE TenantId = @T AND State <> N'Deleted';
            IF @RunCount + 1 > @MaxRunCount OR @RunBytes + @S > @MaxRunBytes SELECT N'ARTIFACT_RUN_QUOTA';
            ELSE IF @TenantBytes + @S > @MaxTenantBytes SELECT N'ARTIFACT_TENANT_QUOTA';
            ELSE
            BEGIN
                INSERT INTO artifacts.Artifacts (ArtifactId, TenantId, ProjectId, RunId, IntakeMessageId, NodeKey, ToolVersionId, State, ContentType, SizeBytes, RecordCount, ExpiresAt)
                VALUES (@A, @T, @P, @R, @M, @N, @V, N'Pending', @Ct, @S, @C, @E);
                SELECT CAST(NULL AS nvarchar(40));
            END";
        command.Parameters.AddWithValue("@Lock", "artifact-quota:" + row.TenantId.ToString("D"));
        command.Parameters.AddWithValue("@MaxRunCount", maxArtifactsPerRun);
        command.Parameters.AddWithValue("@MaxRunBytes", maxBytesPerRun);
        command.Parameters.AddWithValue("@MaxTenantBytes", maxBytesPerTenant);
        command.Parameters.AddWithValue("@A", row.ArtifactId);
        command.Parameters.AddWithValue("@T", row.TenantId);
        command.Parameters.AddWithValue("@P", (object?)row.ProjectId ?? DBNull.Value);
        // build-email-intake Q1: an intake artifact has no run (RunId NULL, so the run quota counts nothing for it); the tenant quota still applies.
        command.Parameters.Add(new SqlParameter("@R", System.Data.SqlDbType.UniqueIdentifier) { Value = row.IntakeMessageId is null ? row.RunId : DBNull.Value });
        command.Parameters.Add(new SqlParameter("@M", System.Data.SqlDbType.UniqueIdentifier) { Value = (object?)row.IntakeMessageId ?? DBNull.Value });
        command.Parameters.Add(new SqlParameter("@Ct", System.Data.SqlDbType.NVarChar, 100) { Value = row.ContentType });
        command.Parameters.AddWithValue("@N", row.NodeKey);
        command.Parameters.AddWithValue("@V", (object?)row.ToolVersionId ?? DBNull.Value);
        command.Parameters.AddWithValue("@S", row.SizeBytes);
        command.Parameters.AddWithValue("@C", row.RecordCount);
        command.Parameters.AddWithValue("@E", row.ExpiresAt);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return result is string code ? code : null;
    }

    /// <inheritdoc/>
    public async Task CommitAsync(Guid tenantId, Guid artifactId, ArtifactCrypto crypto, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"UPDATE artifacts.Artifacts SET State = N'Committed', KekId = @K, WrappedDek = @W, DekNonce = @D, ContentNonce = @C, CiphertextSha256 = @H
                                WHERE TenantId = @T AND ArtifactId = @A AND State = N'Pending';";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@A", artifactId);
        command.Parameters.AddWithValue("@K", crypto.KekId);
        command.Parameters.Add("@W", System.Data.SqlDbType.VarBinary, 128).Value = crypto.WrappedDek;
        command.Parameters.Add("@D", System.Data.SqlDbType.VarBinary, 12).Value = crypto.DekNonce;
        command.Parameters.Add("@C", System.Data.SqlDbType.VarBinary, 12).Value = crypto.ContentNonce;
        command.Parameters.Add("@H", System.Data.SqlDbType.Char, 64).Value = crypto.CiphertextSha256;
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
        {
            throw new InvalidOperationException("The artifact row could not be committed (it is no longer Pending).");
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ArtifactMetadata>> ListPurgeCandidatesAsync(DateTime now, int take, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $@"SELECT TOP (@N) {SelectColumns}
            FROM artifacts.Artifacts a LEFT JOIN artifacts.TenantArtifactSettings s ON s.TenantId = a.TenantId
            WHERE (a.State = N'Committed' AND (a.ExpiresAt <= @Now OR DATEADD(DAY, COALESCE(s.RetentionDays, 30), a.CreatedAt) <= @Now))
               OR (a.State = N'Pending' AND a.CreatedAt <= DATEADD(HOUR, -1, @Now))
            ORDER BY a.CreatedAt;";
        command.Parameters.AddWithValue("@N", take);
        command.Parameters.AddWithValue("@Now", now);
        return await ReadAllAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task MarkDeletedAsync(Guid tenantId, Guid artifactId, DateTime now, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE artifacts.Artifacts SET State = N'Deleted', DeletedAt = @Now WHERE TenantId = @T AND ArtifactId = @A AND State <> N'Deleted';";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@A", artifactId);
        command.Parameters.AddWithValue("@Now", now);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ArtifactMetadata>> ListRewrapCandidatesAsync(string activeKekId, Guid? tenantId, Guid? afterArtifactId, int take, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $@"SELECT TOP (@N) {SelectColumns}
            FROM artifacts.Artifacts a LEFT JOIN artifacts.TenantArtifactSettings s ON s.TenantId = a.TenantId
            WHERE a.State = N'Committed' AND a.KekId <> @K
              AND (@Tenant IS NULL OR a.TenantId = @Tenant) AND (@After IS NULL OR a.ArtifactId > @After)
            ORDER BY a.ArtifactId;";
        command.Parameters.AddWithValue("@N", take);
        command.Parameters.AddWithValue("@K", activeKekId);
        command.Parameters.AddWithValue("@Tenant", (object?)tenantId ?? DBNull.Value);
        command.Parameters.AddWithValue("@After", (object?)afterArtifactId ?? DBNull.Value);
        return await ReadAllAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<bool> UpdateWrapAsync(Guid tenantId, Guid artifactId, string expectedKekId, ArtifactCrypto rewrapped, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"UPDATE artifacts.Artifacts SET KekId = @K, WrappedDek = @W, DekNonce = @D
                                WHERE TenantId = @T AND ArtifactId = @A AND State = N'Committed' AND KekId = @Old;";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@A", artifactId);
        command.Parameters.AddWithValue("@Old", expectedKekId);
        command.Parameters.AddWithValue("@K", rewrapped.KekId);
        command.Parameters.Add("@W", System.Data.SqlDbType.VarBinary, 128).Value = rewrapped.WrappedDek;
        command.Parameters.Add("@D", System.Data.SqlDbType.VarBinary, 12).Value = rewrapped.DekNonce;
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, int>> CountByKekAsync(CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT KekId, COUNT(*) FROM artifacts.Artifacts WHERE State = N'Committed' GROUP BY KekId;";
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            counts[reader.GetString(0)] = reader.GetInt32(1);
        }

        return counts;
    }

    private static async Task<IReadOnlyList<ArtifactMetadata>> ReadAllAsync(SqlCommand command, CancellationToken cancellationToken)
    {
        var rows = new List<ArtifactMetadata>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(Map(reader));
        }

        return rows;
    }
}

/// <summary>Appends the download audit (C48): INSERT only; the app role is denied UPDATE and DELETE by the migration.</summary>
public sealed class SqlArtifactAccessLog : IArtifactAccessLog
{
    private readonly string _connectionString;

    /// <summary>Creates the log writer.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlArtifactAccessLog(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    public async Task AppendAsync(Guid tenantId, Guid artifactId, Guid userId, string outcome, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO artifacts.ArtifactAccessLog (ArtifactId, TenantId, UserId, Outcome) VALUES (@A, @T, @U, @O);";
        command.Parameters.AddWithValue("@A", artifactId);
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@U", userId);
        command.Parameters.AddWithValue("@O", outcome);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The tenant's retention setting (artifacts.TenantArtifactSettings; no row means 30 days).</summary>
public sealed class SqlArtifactSettingsStore : IArtifactSettingsStore
{
    /// <summary>The retention when a tenant has no row.</summary>
    public const int DefaultRetentionDays = 30;

    private readonly string _connectionString;

    /// <summary>Creates the settings store.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlArtifactSettingsStore(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    public Task<int> GetRetentionDaysAsync(Guid tenantId, CancellationToken cancellationToken) => ReadRetentionAsync(_connectionString, tenantId, cancellationToken);

    /// <inheritdoc/>
    public async Task SetRetentionDaysAsync(Guid tenantId, Guid userId, int retentionDays, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"MERGE artifacts.TenantArtifactSettings AS t
            USING (SELECT @T AS TenantId) AS s ON t.TenantId = s.TenantId
            WHEN MATCHED THEN UPDATE SET RetentionDays = @D, UpdatedAt = SYSUTCDATETIME(), UpdatedByUserId = @U
            WHEN NOT MATCHED THEN INSERT (TenantId, RetentionDays, UpdatedByUserId) VALUES (@T, @D, @U);";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@D", retentionDays);
        command.Parameters.AddWithValue("@U", userId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the retention of one tenant.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The retention in days, 30 when no row exists.</returns>
    internal static async Task<int> ReadRetentionAsync(string connectionString, Guid tenantId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RetentionDays FROM artifacts.TenantArtifactSettings WHERE TenantId = @T;";
        command.Parameters.AddWithValue("@T", tenantId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is int days ? days : DefaultRetentionDays;
    }
}
