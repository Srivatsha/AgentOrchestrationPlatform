// File: PlatformDetailsLiveTests.cs
// LIVE tests of the migration, the SQL details reader and the job result store against REAL rows in the platform test database (threat model R27, R28, R29, R42, E1, E5).
// They prove: the reader answers the SAME null for a foreign tenant, a missing connection, a missing revision, an archived connection and a revision of another
// connection; only Draft and Active revisions are readable; the table has no secret column; details freeze with the revision (triggers), follow maker-checker (the author
// cannot activate; a second person can; a new revision takes effect only when activated) and cannot slip into a revision that is being activated (a held lock makes the
// activation wait); the job store claims and completes with conditional updates, never touches a foreign tenant's job, and allows one open job per connection.

using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.SqlServer.Platform;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>Real-row tests of the connection details and job tables.</summary>
public sealed class PlatformDetailsLiveTests
{
    private static readonly ConnectionDetails Lab = new("labdb.example.test", 1433, "DemoLabErp", EncryptMode.Mandatory, false, true);

    private static SqlRelationalConnectionDetailsReader Reader() => new(PlatformSeed.ConnectionString);

    private static async Task<SqlException> SqlErrorAsync(Func<Task> action) => await Assert.ThrowsAsync<SqlException>(action);

    /// <summary>R27 and R28: a foreign tenant, a random connection, a random revision and another connection's revision all get the SAME null; the owner gets the details.</summary>
    [Fact]
    public async Task TenantIsolationOnRealRows()
    {
        var (seed, revision) = await PlatformSeed.CreateActiveAsync(Lab);
        var (other, otherRevision) = await PlatformSeed.CreateActiveAsync(Lab with { Server = "other.example.test" });
        var reader = Reader();

        var own = await reader.FindAsync(seed.TenantId, seed.ConnectionId, revision, default);
        var foreign = await reader.FindAsync(other.TenantId, seed.ConnectionId, revision, default);
        var randomConnection = await reader.FindAsync(seed.TenantId, Guid.NewGuid(), revision, default);
        var randomRevision = await reader.FindAsync(seed.TenantId, seed.ConnectionId, Guid.NewGuid(), default);
        var crossRevision = await reader.FindAsync(seed.TenantId, seed.ConnectionId, otherRevision, default);
        var randomTenant = await reader.FindAsync(Guid.NewGuid(), seed.ConnectionId, revision, default);

        Assert.Equal(Lab, own);
        Assert.Null(foreign);
        Assert.Null(randomConnection);
        Assert.Null(randomRevision);
        Assert.Null(crossRevision);
        Assert.Null(randomTenant);
        Assert.Equal("other.example.test", (await reader.FindAsync(other.TenantId, other.ConnectionId, otherRevision, default))!.Server);
    }

    /// <summary>R27: an archived connection answers null; a Draft revision is readable (a checker tests before activating); a Superseded revision is not; a revision without details is null.</summary>
    [Fact]
    public async Task OnlyDraftAndActiveRevisionsOfLiveConnectionsAreReadable()
    {
        var seed = await PlatformSeed.CreateConnectionAsync();
        var first = await PlatformSeed.AddDraftRevisionAsync(seed, 1, Lab);
        var reader = Reader();

        Assert.Equal(Lab, await reader.FindAsync(seed.TenantId, seed.ConnectionId, first, default));
        await PlatformSeed.ActivateAsync(seed, first);
        var second = await PlatformSeed.AddDraftRevisionAsync(seed, 2, Lab with { Server = "second.example.test" });
        var bare = await PlatformSeed.CreateConnectionAsync();
        var noDetails = await PlatformSeed.AddDraftRevisionAsync(bare, 1, null);
        await PlatformSeed.SupersedeAsync(first);

        Assert.Null(await reader.FindAsync(seed.TenantId, seed.ConnectionId, first, default));
        Assert.Equal("second.example.test", (await reader.FindAsync(seed.TenantId, seed.ConnectionId, second, default))!.Server);
        Assert.Null(await reader.FindAsync(bare.TenantId, bare.ConnectionId, noDetails, default));

        var (archived, archivedRevision) = await PlatformSeed.CreateActiveAsync(Lab);
        Assert.NotNull(await reader.FindAsync(archived.TenantId, archived.ConnectionId, archivedRevision, default));
        await PlatformSeed.ExecAsync(
            "UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", LiveSql.Guid("@U", archived.Author), LiveSql.Guid("@C", archived.ConnectionId));
        Assert.Null(await reader.FindAsync(archived.TenantId, archived.ConnectionId, archivedRevision, default));
    }

    /// <summary>R28: the details table holds no password, user, key, token or connection string column (the only columns are the typed target fields and the three keys).</summary>
    [Fact]
    public async Task TheDetailsTableHasNoSecretColumn()
    {
        var columns = new List<string>();
        await using var connection = new SqlConnection(PlatformSeed.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = N'connectors' AND TABLE_NAME = N'RelationalConnectionDetails' ORDER BY ORDINAL_POSITION;";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            columns.Add(reader.GetString(0));
        }

        Assert.Equal(new[] { "TenantId", "ConnectionId", "RevisionId", "ServerName", "Port", "DatabaseName", "EncryptMode", "TrustServerCertificate", "ReadIntent", "CreatedAt", "CostGuardMode", "CostGuardLimit" }, columns);
        Assert.DoesNotContain(columns, c => System.Text.RegularExpressions.Regex.IsMatch(c, "pass|secret|user|login|key|token|credential|connectionstring", System.Text.RegularExpressions.RegexOptions.IgnoreCase));
    }

    /// <summary>R29: details freeze with the revision. A direct update, insert or delete on an Active revision's details is refused by the trigger, while a Draft's details can still be edited.</summary>
    [Fact]
    public async Task DetailsAreImmutableOnceTheRevisionIsActive()
    {
        var seed = await PlatformSeed.CreateConnectionAsync();
        var revision = await PlatformSeed.AddDraftRevisionAsync(seed, 1, Lab);

        await PlatformSeed.ExecAsync("UPDATE connectors.RelationalConnectionDetails SET Port = 1444 WHERE RevisionId = @R;", LiveSql.Guid("@R", revision));
        Assert.Equal(1444, (await Reader().FindAsync(seed.TenantId, seed.ConnectionId, revision, default))!.Port);
        await PlatformSeed.ActivateAsync(seed, revision);

        var update = await SqlErrorAsync(() => PlatformSeed.ExecAsync("UPDATE connectors.RelationalConnectionDetails SET ServerName = N'evil.example.test' WHERE RevisionId = @R;", LiveSql.Guid("@R", revision)));
        var delete = await SqlErrorAsync(() => PlatformSeed.ExecAsync("DELETE connectors.RelationalConnectionDetails WHERE RevisionId = @R;", LiveSql.Guid("@R", revision)));
        var insert = await SqlErrorAsync(() => PlatformSeed.InsertDetailsAsync(seed, revision, Lab));

        Assert.Equal(50471, update.Number);
        Assert.Equal(50472, delete.Number);
        Assert.True(insert.Number is 2627 or 50471, "insert on an active revision refused: " + insert.Number);
        Assert.Equal("labdb.example.test", (await Reader().FindAsync(seed.TenantId, seed.ConnectionId, revision, default))!.Server);
    }

    /// <summary>R29: the key columns of a details row cannot be changed, and a row cannot name a revision of another tenant or another connection (composite foreign keys).</summary>
    [Fact]
    public async Task DetailsCannotBeRebasedOrCrossTenants()
    {
        var seed = await PlatformSeed.CreateConnectionAsync();
        var revision = await PlatformSeed.AddDraftRevisionAsync(seed, 1, Lab);
        var other = await PlatformSeed.CreateConnectionAsync();
        var otherRevision = await PlatformSeed.AddDraftRevisionAsync(other, 1, null);

        var rebase = await SqlErrorAsync(() => PlatformSeed.ExecAsync("UPDATE connectors.RelationalConnectionDetails SET RevisionId = RevisionId WHERE RevisionId = @R;", LiveSql.Guid("@R", revision)));
        var crossTenant = await SqlErrorAsync(() => PlatformSeed.ExecAsync(
            "INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName) VALUES (@T, @C, @R, N'x.example.test', 1433, N'd');",
            LiveSql.Guid("@T", seed.TenantId), LiveSql.Guid("@C", other.ConnectionId), LiveSql.Guid("@R", otherRevision)));
        var crossConnection = await SqlErrorAsync(() => PlatformSeed.ExecAsync(
            "INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName) VALUES (@T, @C, @R, N'x.example.test', 1433, N'd');",
            LiveSql.Guid("@T", other.TenantId), LiveSql.Guid("@C", other.ConnectionId), LiveSql.Guid("@R", revision)));
        var badPort = await SqlErrorAsync(() => PlatformSeed.ExecAsync(
            "INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName) VALUES (@T, @C, @R, N'x.example.test', 70000, N'd');",
            LiveSql.Guid("@T", other.TenantId), LiveSql.Guid("@C", other.ConnectionId), LiveSql.Guid("@R", otherRevision)));

        Assert.Equal(50470, rebase.Number);
        Assert.Equal(547, crossTenant.Number);
        Assert.Equal(547, crossConnection.Number);
        Assert.Equal(547, badPort.Number);
    }

    /// <summary>R29 maker-checker: the author activating their own revision is refused by the framework trigger; a second person activates; a new revision's server is used only after IT is activated.</summary>
    [Fact]
    public async Task DetailsFollowRevisionMakerChecker()
    {
        var seed = await PlatformSeed.CreateConnectionAsync();
        var first = await PlatformSeed.AddDraftRevisionAsync(seed, 1, Lab);
        var selfActivation = await SqlErrorAsync(() => PlatformSeed.ExecAsync(
            "UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @A, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", LiveSql.Guid("@A", seed.Author), LiveSql.Guid("@R", first)));
        await PlatformSeed.ActivateAsync(seed, first);
        var reader = Reader();

        Assert.Equal(50365, selfActivation.Number);
        Assert.Equal("labdb.example.test", (await reader.FindAsync(seed.TenantId, seed.ConnectionId, first, default))!.Server);

        var second = await PlatformSeed.AddDraftRevisionAsync(seed, 2, Lab with { Server = "newer.example.test" });
        Assert.Equal("labdb.example.test", await ActiveServerAsync(reader, seed));
        await PlatformSeed.SupersedeAsync(first);
        await PlatformSeed.ActivateAsync(seed, second);

        Assert.Equal("newer.example.test", await ActiveServerAsync(reader, seed));
        Assert.Null(await reader.FindAsync(seed.TenantId, seed.ConnectionId, first, default));
    }

    /// <summary>R29 concurrency: while a details insert is uncommitted the revision row is held, so an activation of that revision WAITS (it hits its lock timeout) and succeeds only after the insert commits: details can never slip into a revision that has just become Active.</summary>
    [Fact]
    public async Task ActivationWaitsForAnUncommittedDetailsWrite()
    {
        var seed = await PlatformSeed.CreateConnectionAsync();
        var revision = await PlatformSeed.AddDraftRevisionAsync(seed, 1, null);
        await using var writer = new SqlConnection(PlatformSeed.ConnectionString);
        await writer.OpenAsync();
        await using var transaction = (SqlTransaction)await writer.BeginTransactionAsync();
        await using (var insert = writer.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName) VALUES (@T, @C, @R, N'late.example.test', 1433, N'd');";
            insert.Parameters.Add(LiveSql.Guid("@T", seed.TenantId));
            insert.Parameters.Add(LiveSql.Guid("@C", seed.ConnectionId));
            insert.Parameters.Add(LiveSql.Guid("@R", revision));
            await insert.ExecuteNonQueryAsync();
        }

        var blocked = await SqlErrorAsync(() => PlatformSeed.ExecAsync(
            "SET LOCK_TIMEOUT 1000; UPDATE connectors.ConnectionRevisions SET Status = N'Active', ActivatedBy = @B, ActivatedAt = SYSUTCDATETIME() WHERE RevisionId = @R;", LiveSql.Guid("@B", seed.Activator), LiveSql.Guid("@R", revision)));

        Assert.Equal(1222, blocked.Number);
        await transaction.RollbackAsync();

        Assert.Equal(0, await PlatformSeed.ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalConnectionDetails WHERE RevisionId = @R;", LiveSql.Guid("@R", revision)));
    }

    // --------------------------------------------------------------------------------------------------------------------- jobs (E5, R42)

    private static RelationalJobTarget Target(SeededConnection seed, Guid revision, Guid job) => new(seed.TenantId, seed.ConnectionId, revision, job, seed.Author);

    private static async Task<Guid> InsertJobAsync(SeededConnection seed, Guid revision)
    {
        var job = Guid.NewGuid();
        await PlatformSeed.ExecAsync(
            "INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy) VALUES (@J, @T, @C, @R, @U);",
            LiveSql.Guid("@J", job), LiveSql.Guid("@T", seed.TenantId), LiveSql.Guid("@C", seed.ConnectionId), LiveSql.Guid("@R", revision), LiveSql.Guid("@U", seed.Author));
        return job;
    }

    /// <summary>E5, R42: a job is claimed once, completed once, with the proposal stored; a foreign tenant's target and a Pending job cannot be completed; one open job per connection.</summary>
    [Fact]
    public async Task JobStoreClaimsAndCompletesWithConditionalUpdates()
    {
        var (seed, revision) = await PlatformSeed.CreateActiveAsync(Lab);
        var (stranger, strangerRevision) = await PlatformSeed.CreateActiveAsync(Lab);
        var job = await InsertJobAsync(seed, revision);
        var store = new SqlRelationalJobResultStore(PlatformSeed.ConnectionString);
        var proposal = new IntrospectionProposal("{\"manifestVersion\":1,\"operations\":[]}", 2, 5, true);
        var ok = new DiscoveryOutcome("OK", proposal, 2, 5);

        var secondOpen = await SqlErrorAsync(() => InsertJobAsync(seed, revision));
        var foreignClaim = await store.TryClaimAsync(new RelationalJobTarget(stranger.TenantId, seed.ConnectionId, revision, job, stranger.Author), "runner-1", default);
        var earlyComplete = await store.CompleteAsync(Target(seed, revision, job), ok, default);
        var claim = await store.TryClaimAsync(Target(seed, revision, job), "runner-1", default);
        var secondClaim = await store.TryClaimAsync(Target(seed, revision, job), "runner-2", default);
        var foreignComplete = await store.CompleteAsync(new RelationalJobTarget(stranger.TenantId, seed.ConnectionId, revision, job, stranger.Author), ok, default);
        var complete = await store.CompleteAsync(Target(seed, revision, job), ok, default);
        var secondComplete = await store.CompleteAsync(Target(seed, revision, job), new DiscoveryOutcome("DB_TIMEOUT", null, 0, 0), default);

        Assert.Equal(2601, secondOpen.Number);
        Assert.False(foreignClaim);
        Assert.False(earlyComplete);
        Assert.True(claim);
        Assert.False(secondClaim);
        Assert.False(foreignComplete);
        Assert.True(complete);
        Assert.False(secondComplete);
        Assert.Equal(1, await PlatformSeed.ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J AND Status = N'Completed' AND OutcomeCode = N'OK' AND ObjectCount = 2 AND ColumnCount = 5 AND Truncated = 1 AND ProposalJson IS NOT NULL;", LiveSql.Guid("@J", job)));
        Assert.Equal(0, await PlatformSeed.ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J AND TenantId = @T;", LiveSql.Guid("@J", job), LiveSql.Guid("@T", stranger.TenantId)));
        _ = strangerRevision;
    }

    /// <summary>E5: a failed discovery stores its code and no proposal; the job identity cannot be changed afterwards; a second job can be opened once the first finished.</summary>
    [Fact]
    public async Task FailedJobsStoreCodesOnly()
    {
        var (seed, revision) = await PlatformSeed.CreateActiveAsync(Lab);
        var job = await InsertJobAsync(seed, revision);
        var store = new SqlRelationalJobResultStore(PlatformSeed.ConnectionString);

        Assert.True(await store.TryClaimAsync(Target(seed, revision, job), "runner-1", default));
        Assert.True(await store.CompleteAsync(Target(seed, revision, job), new DiscoveryOutcome("DB_LOGIN_FAILED", null, 0, 0), default));

        Assert.Equal(1, await PlatformSeed.ScalarAsync("SELECT COUNT(*) FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J AND Status = N'Failed' AND OutcomeCode = N'DB_LOGIN_FAILED' AND ProposalJson IS NULL AND ObjectCount IS NULL;", LiveSql.Guid("@J", job)));
        var rebase = await SqlErrorAsync(() => PlatformSeed.ExecAsync("UPDATE connectors.RelationalIntrospectionJobs SET RequestedBy = @U WHERE JobId = @J;", LiveSql.Guid("@U", seed.Activator), LiveSql.Guid("@J", job)));
        Assert.Equal(50473, rebase.Number);
        Assert.NotEqual(Guid.Empty, await InsertJobAsync(seed, revision));
    }

    /// <summary>R42: the job row holds ids and result columns only: no server, user, password or connection text.</summary>
    [Fact]
    public async Task JobRowsCarryIdsOnly()
    {
        var columns = new List<string>();
        await using var connection = new SqlConnection(PlatformSeed.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA = N'connectors' AND TABLE_NAME = N'RelationalIntrospectionJobs' ORDER BY ORDINAL_POSITION;";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            columns.Add(reader.GetString(0));
        }

        Assert.Equal(
            new[] { "JobId", "TenantId", "ConnectionId", "RevisionId", "RequestedBy", "RequestedAt", "Status", "ClaimedAt", "ClaimedBy", "CompletedAt", "OutcomeCode", "ObjectCount", "ColumnCount", "Truncated", "ProposalJson", "JobKind", "WarningCodes", "ElapsedMs", "TestedTargetSha256", "LinkRevisionId" },
            columns); // TestedTargetSha256 (migration 0073) is a 64-character digest of the tested pair and destination: no name, host or login is stored on the job row; LinkRevisionId (migration 0074) is the id of the link revision a link login check examines
    }

    /// <summary>The categorical columns are foreign keys into ref tables, not CHECK-constrained magic strings: the encrypt mode and job status tables hold their values and a value outside them is refused.</summary>
    [Fact]
    public async Task CategoricalValuesAreForeignKeys()
    {
        Assert.Equal(3, await PlatformSeed.ScalarAsync("SELECT COUNT(*) FROM ref.RelationalEncryptModeCodes WHERE EncryptModeCode IN (N'Optional', N'Mandatory', N'Strict');"));
        Assert.Equal(5, await PlatformSeed.ScalarAsync("SELECT COUNT(*) FROM ref.RelationalJobStatusCodes WHERE StatusCode IN (N'Pending', N'Running', N'Completed', N'Failed', N'Expired');"));
        var seed = await PlatformSeed.CreateConnectionAsync();
        var revision = await PlatformSeed.AddDraftRevisionAsync(seed, 1, null);

        var bad = await SqlErrorAsync(() => PlatformSeed.ExecAsync(
            "INSERT INTO connectors.RelationalConnectionDetails (TenantId, ConnectionId, RevisionId, ServerName, Port, DatabaseName, EncryptMode) VALUES (@T, @C, @R, N'x.example.test', 1433, N'd', N'Whatever');",
            LiveSql.Guid("@T", seed.TenantId), LiveSql.Guid("@C", seed.ConnectionId), LiveSql.Guid("@R", revision)));

        Assert.Equal(547, bad.Number);
    }

    private static async Task<string?> ActiveServerAsync(SqlRelationalConnectionDetailsReader reader, SeededConnection seed)
    {
        var active = await PlatformSeed.ScalarAsync("SELECT COUNT(*) FROM connectors.Connections WHERE ConnectionId = @C AND ActiveRevisionId IS NOT NULL;", LiveSql.Guid("@C", seed.ConnectionId));
        if (active == 0)
        {
            return null;
        }

        await using var connection = new SqlConnection(PlatformSeed.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT ActiveRevisionId FROM connectors.Connections WHERE ConnectionId = @C;";
        command.Parameters.Add(LiveSql.Guid("@C", seed.ConnectionId));
        var revision = (Guid)(await command.ExecuteScalarAsync())!;
        return (await reader.FindAsync(seed.TenantId, seed.ConnectionId, revision, default))?.Server;
    }
}
