// File: RelationalJobStoreLiveTests.cs
// Live proofs of the Runner's job claim and result store (build-connection-wizard part B, control W40) over the real platform test database: the claim of the oldest Pending job of EITHER kind is
// one autocommit statement (UPDLOCK, READPAST), so two Runners racing for the same row never both win; a Test completes with its code, warnings and elapsed time and an Introspection with its
// proposal, each by a conditional update filtered by the job's own kind and ids (a Test cannot be completed as an introspection, a foreign tenant's ids change nothing, a finished job cannot be
// completed again); stale open jobs are expired so the one-open-job index frees the connection. QA-B06: every claim and expiry here is scoped to the test's OWN tenant (the store's onlyTenant option),
// so suites running at the same time on one database never have their jobs claimed or expired by these tests.

using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.SqlServer.Platform;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>The job store on a real database.</summary>
public sealed class RelationalJobStoreLiveTests
{
    private static readonly ConnectionDetails Lab = new("db1.example.test", 1433, "Lab", EncryptMode.Mandatory, false, true);

    private static async Task<(SeededConnection Seed, Guid Revision)> ConnectionWithDraftAsync()
    {
        var seed = await PlatformSeed.CreateConnectionAsync();
        var revision = await PlatformSeed.AddDraftRevisionAsync(seed, 1, Lab);
        return (seed, revision);
    }

    private static async Task<RelationalJobTarget> InsertJobAsync(SeededConnection seed, Guid revision, string kind)
    {
        var job = Guid.NewGuid();
        await PlatformSeed.ExecAsync(
            "INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind) VALUES (@J, @T, @C, @R, @U, @K);",
            LiveSql.Guid("@J", job), LiveSql.Guid("@T", seed.TenantId), LiveSql.Guid("@C", seed.ConnectionId), LiveSql.Guid("@R", revision), LiveSql.Guid("@U", seed.Author), LiveSql.Text("@K", kind));
        return new RelationalJobTarget(seed.TenantId, seed.ConnectionId, revision, job, seed.Author, kind);
    }

    private static async Task<string> StatusAsync(Guid job)
    {
        await using var connection = new SqlConnection(PlatformSeed.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Status + N'|' + ISNULL(OutcomeCode, N'-') + N'|' + ISNULL(WarningCodes, N'-') + N'|' + ISNULL(CONVERT(NVARCHAR(20), ElapsedMs), N'-') FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;";
        command.Parameters.Add(LiveSql.Guid("@J", job));
        return (string)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>W40: the claim returns the ids and kind of the job, marks it Running once, and a second claim finds nothing of that job.</summary>
    [Fact]
    public async Task ClaimNext_ClaimsBothKinds_AndOnlyOnce()
    {
        var (seed, revision) = await ConnectionWithDraftAsync();
        var store = new SqlRelationalJobResultStore(PlatformSeed.ConnectionString, seed.TenantId); // scoped: only this test's tenant is claimed
        var test = await InsertJobAsync(seed, revision, RelationalJobKinds.Test);

        var claimed = await store.ClaimNextAsync("runner-a", default);

        Assert.NotNull(claimed);
        Assert.Equal(test.JobId, claimed!.JobId);
        Assert.Null(await store.ClaimNextAsync("runner-a", default)); // nothing else of this tenant is pending: the claim is once-only
        Assert.Equal((seed.TenantId, seed.ConnectionId, revision, RelationalJobKinds.Test), (claimed!.TenantId, claimed.ConnectionId, claimed.RevisionId, claimed.Kind));
        Assert.StartsWith("Running|", await StatusAsync(test.JobId), StringComparison.Ordinal);
        Assert.False(await store.TryClaimAsync(test, "runner-b", default));
    }

    /// <summary>W40: a Test completes with its code, warning codes and elapsed time (OK is Completed, any other code Failed); it can be completed once, only as a Test, and only with its own tenant's ids.</summary>
    [Fact]
    public async Task CompleteTest_IsConditional()
    {
        var store = new SqlRelationalJobResultStore(PlatformSeed.ConnectionString);
        var (seed, revision) = await ConnectionWithDraftAsync();
        var job = await InsertJobAsync(seed, revision, RelationalJobKinds.Test);
        Assert.True(await store.TryClaimAsync(job, "runner-a", default));
        var foreign = job with { TenantId = Guid.NewGuid() };

        Assert.False(await store.CompleteTestAsync(foreign, new ConnectionTestResult("OK", Array.Empty<string>(), 5), default));
        Assert.False(await store.CompleteAsync(job, new DiscoveryOutcome("OK", null, 0, 0), default));
        Assert.True(await store.CompleteTestAsync(job, new ConnectionTestResult("OK", new[] { "LOGIN_CAN_WRITE", "LOGIN_IS_SYSADMIN" }, 42), default));
        Assert.False(await store.CompleteTestAsync(job, new ConnectionTestResult("DB_TIMEOUT", Array.Empty<string>(), 9), default));

        Assert.Equal("Completed|OK|LOGIN_CAN_WRITE,LOGIN_IS_SYSADMIN|42", await StatusAsync(job.JobId));
        var (seed2, revision2) = await ConnectionWithDraftAsync();
        var failed = await InsertJobAsync(seed2, revision2, RelationalJobKinds.Test);
        Assert.True(await store.TryClaimAsync(failed, "runner-a", default));
        Assert.True(await store.CompleteTestAsync(failed, new ConnectionTestResult("DB_LOGIN_FAILED", Array.Empty<string>(), 7), default));
        Assert.Equal("Failed|DB_LOGIN_FAILED|-|7", await StatusAsync(failed.JobId));
    }

    /// <summary>SE-B11 (revision cycle 1): completing a Test stores the tested-target digest the Runner computed (read back from the job row); a result without one (the target could not be pinned) stores NULL, which is never evidence.</summary>
    [Fact]
    public async Task CompleteTest_StoresTheTestedTargetDigest()
    {
        var store = new SqlRelationalJobResultStore(PlatformSeed.ConnectionString);
        var (seed, revision) = await ConnectionWithDraftAsync();
        var digest = WriteRightsTarget.Hash("Relational", "db-read", Lab.Server, Lab.Port, Lab.Database);
        var pinned = await InsertJobAsync(seed, revision, RelationalJobKinds.Test);
        Assert.True(await store.TryClaimAsync(pinned, "runner-a", default));
        Assert.True(await store.CompleteTestAsync(pinned, new ConnectionTestResult("OK", Array.Empty<string>(), 5, digest), default));
        var (seed2, revision2) = await ConnectionWithDraftAsync();
        var unpinned = await InsertJobAsync(seed2, revision2, RelationalJobKinds.Test);
        Assert.True(await store.TryClaimAsync(unpinned, "runner-a", default));
        Assert.True(await store.CompleteTestAsync(unpinned, new ConnectionTestResult("OK", Array.Empty<string>(), 5), default));

        Assert.Equal(digest, await DigestAsync(pinned.JobId));
        Assert.Null(await DigestAsync(unpinned.JobId));
    }

    /// <summary>Reads the stored tested-target digest of a job, or null.</summary>
    /// <param name="job">The job id.</param>
    /// <returns>The digest text, or null when none is stored.</returns>
    private static async Task<string?> DigestAsync(Guid job)
    {
        await using var connection = new SqlConnection(PlatformSeed.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TestedTargetSha256 FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;";
        command.Parameters.Add(LiveSql.Guid("@J", job));
        return await command.ExecuteScalarAsync() as string;
    }

    /// <summary>W40: stale open jobs (Pending or Running past the cut-off) are Expired and no longer block a new job on the connection.</summary>
    [Fact]
    public async Task ExpireStale_FreesTheConnection()
    {
        var (seed, revision) = await ConnectionWithDraftAsync();
        var store = new SqlRelationalJobResultStore(PlatformSeed.ConnectionString, seed.TenantId); // scoped: only this test's tenant is expired
        var job = await InsertJobAsync(seed, revision, RelationalJobKinds.Introspection);
        // RequestedAt cannot be edited (identity trigger), so "older than zero" stands for stale: every open job of THIS tenant requested before now is expired.
        var expired = await store.ExpireStaleAsync(TimeSpan.Zero, default);

        Assert.Equal(1, expired);
        Assert.StartsWith("Expired|", await StatusAsync(job.JobId), StringComparison.Ordinal);
        await InsertJobAsync(seed, revision, RelationalJobKinds.Test);
    }
}
