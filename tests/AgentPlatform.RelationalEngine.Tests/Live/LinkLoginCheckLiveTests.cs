// File: LinkLoginCheckLiveTests.cs
// LIVE proofs of the Runner link login check job (build-project-connections-b, slice L2; owner revision 2026-11-27) with the REAL pieces: the real RelationalJobWorker claims a LinkLoginCheck job the
// test inserted by SQL (the Platform API insert is the next slice), the real SQL job store completes it with one update, the real SQL readers pin the link revision's pair and the Active destination,
// the real service and the real SqlServer provider run the write-rights probe against the shared platform TEST database (AGENTPLATFORM_TEST_DATABASE, never AgentPlatformDev). No database is created
// or dropped and no SQL login is created. The login source is a recording one handing out the Windows identity of the test run (a sysadmin, so the probe reports can-write); the audit recorder is a capturing double.
// Proven: completes with warnings and the hash of (LINK pair, Active destination); the hash is NULL when the link was removed between the two pins; an audit failure ends Failed AUDIT_UNAVAILABLE with
// no hash stored; a job whose link was removed before the claim never connects and never requests a login.

using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Usage;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Application.Wizard;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.SqlServer;
using AgentPlatform.RelationalEngine.SqlServer.Platform;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>The link login check job on a real SQL Server, through the real Runner worker.</summary>
public sealed class LinkLoginCheckLiveTests
{
    private const string LinkType = "Relational";
    private const string LinkScope = "link-login";

    /// <summary>A login source that records every request, hands out the Windows identity and can run a hook after it resolved (to change rows between the two pins).</summary>
    private sealed class HookedLogins : IDatabaseLoginSource
    {
        /// <summary>The recording inner source.</summary>
        public RecordingLoginSource Inner { get; } = new();

        /// <summary>Runs after a login was resolved.</summary>
        public Func<Task>? AfterResolve { get; set; }

        /// <inheritdoc/>
        public async Task<DatabaseLoginResult> ResolveAsync(DatabaseLoginRequest request, CancellationToken cancellationToken)
        {
            var result = await Inner.ResolveAsync(request, cancellationToken);
            if (AfterResolve is not null)
            {
                await AfterResolve();
            }

            return result;
        }
    }

    /// <summary>One scenario: an Active connection to the test database, a Pending link revision with its own pair, a Pending job and the real worker.</summary>
    private sealed class World
    {
        /// <summary>The seed.</summary>
        public SeededConnection Seed { get; private set; } = null!;

        /// <summary>The Active revision.</summary>
        public Guid Revision { get; private set; }

        /// <summary>The details the connection uses.</summary>
        public ConnectionDetails Details { get; private set; } = null!;

        /// <summary>The link.</summary>
        public Guid LinkId { get; } = Guid.NewGuid();

        /// <summary>The link revision whose login is checked.</summary>
        public Guid LinkRevisionId { get; } = Guid.NewGuid();

        /// <summary>The login source.</summary>
        public HookedLogins Logins { get; } = new();

        /// <summary>The recorder.</summary>
        public CapturingRecorder Recorder { get; } = new();

        /// <summary>The worker.</summary>
        public RelationalJobWorker Worker { get; private set; } = null!;

        /// <summary>Creates the world with the job NOT yet inserted.</summary>
        public static async Task<World> CreateAsync()
        {
            var world = new World();
            world.Details = new ConnectionDetails(@"localhost\SRI", 1433, TestDatabase.Name, EncryptMode.Optional, true, true);
            (world.Seed, world.Revision) = await PlatformSeed.CreateActiveAsync(world.Details);
            var asset = Guid.NewGuid();
            await PlatformSeed.ExecAsync(
                "INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, CredentialTargetType, CredentialScopeName) VALUES (@A, @T, NULL, @N, 5, @Ty, @S);",
                LiveSql.Guid("@A", asset), LiveSql.Guid("@T", world.Seed.TenantId), LiveSql.Text("@N", "login-" + asset.ToString("N")), LiveSql.Text("@Ty", LinkType), LiveSql.Text("@S", LinkScope));
            await PlatformSeed.ExecAsync(
                "INSERT INTO connectors.ProjectConnectionLinks (LinkId, TenantId, ConnectionId, ProjectId, Origin, CreatedBy) VALUES (@L, @T, @C, NULL, N'Requested', @U);",
                LiveSql.Guid("@L", world.LinkId), LiveSql.Guid("@T", world.Seed.TenantId), LiveSql.Guid("@C", world.Seed.ConnectionId), LiveSql.Guid("@U", world.Seed.Author));
            await PlatformSeed.ExecAsync(
                "INSERT INTO connectors.ProjectConnectionLinkRevisions (RevisionId, LinkId, TenantId, RevisionNumber, ChangeKind, Status, CredentialAssetId, CredentialTargetType, CredentialScopeName, DataScope, RequestedBy) VALUES (@R, @L, @T, 1, N'Create', N'Pending', @A, @Ty, @S, N'All', @U);",
                LiveSql.Guid("@R", world.LinkRevisionId), LiveSql.Guid("@L", world.LinkId), LiveSql.Guid("@T", world.Seed.TenantId), LiveSql.Guid("@A", asset), LiveSql.Text("@Ty", LinkType), LiveSql.Text("@S", LinkScope), LiveSql.Guid("@U", world.Seed.Author));

            var policy = new DatabaseTargetPolicy(new RelationalEngineOptions(), "Development");
            var connectionString = TestDatabase.ConnectionString();
            var resolver = new RelationalConnectionResolver(new SqlRelationalConnectionDetailsReader(connectionString), world.Logins, policy);
            var provider = new SqlServerRelationalProvider(NullLogger<SqlServerRelationalProvider>.Instance, new SystemHostAddressResolver());
            var registry = new RelationalProviderRegistry(new IRelationalProvider[] { provider });
            var store = new SqlRelationalJobResultStore(connectionString, world.Seed.TenantId);
            var check = new RelationalLinkLoginCheckService(resolver, registry, world.Recorder, new SqlRelationalLoginTargetReader(connectionString), new SqlLinkLoginCheckTargetReader(connectionString));
            var descriptor = new SqlServerConnectionEngineDescriptor(
                new RelationalConnectionTestService(resolver, registry, world.Recorder), new RelationalDiscoveryService(resolver, registry, world.Recorder), null, check);
            world.Worker = new RelationalJobWorker(new ConnectionEngineDescriptorRegistry(new IConnectionEngineDescriptor[] { descriptor }), NullLogger<RelationalJobWorker>.Instance, store);
            return world;
        }

        /// <summary>Inserts a Pending LinkLoginCheck job for the world's link revision (as the Platform API will).</summary>
        public async Task<Guid> InsertJobAsync()
        {
            var job = Guid.NewGuid();
            await PlatformSeed.ExecAsync(
                "INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind, LinkRevisionId) VALUES (@J, @T, @C, @R, @U, N'LinkLoginCheck', @L);",
                LiveSql.Guid("@J", job), LiveSql.Guid("@T", Seed.TenantId), LiveSql.Guid("@C", Seed.ConnectionId), LiveSql.Guid("@R", Revision), LiveSql.Guid("@U", Seed.Author), LiveSql.Guid("@L", LinkRevisionId));
            return job;
        }

        /// <summary>Removes the link (as a user), the way DELETE does.</summary>
        public Task RemoveLinkAsync() =>
            PlatformSeed.ExecAsync("UPDATE connectors.ProjectConnectionLinks SET RemovedAt = SYSUTCDATETIME(), RemovedBy = @U WHERE LinkId = @L;", LiveSql.Guid("@U", Seed.Author), LiveSql.Guid("@L", LinkId));

        /// <summary>Reads the job row.</summary>
        public async Task<(string Status, string? Outcome, string? Warnings, string? Hash, DateTime? CompletedAt, long? Objects)> StateAsync(Guid job)
        {
            await using var connection = new SqlConnection(TestDatabase.ConnectionString());
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT [Status], OutcomeCode, WarningCodes, TestedTargetSha256, CompletedAt, ObjectCount FROM connectors.RelationalIntrospectionJobs WHERE JobId = @J;";
            command.Parameters.Add(LiveSql.Guid("@J", job));
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            return (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3), reader.IsDBNull(4) ? null : reader.GetDateTime(4), reader.IsDBNull(5) ? null : reader.GetInt32(5));
        }
    }

    /// <summary>The real worker claims the job, the real service connects with the Windows identity and runs only the write-rights probe; one update completes the job with Status, CompletedAt, OutcomeCode, WarningCodes and the hash of (LINK pair, Active destination); no counts or proposal; the audit record has fixed fields; the login was requested with purpose LinkLoginCheck.</summary>
    [LiveFact]
    public async Task RealWorker_CompletesWithWarningsAndTheLinkPairHash()
    {
        var world = await World.CreateAsync();
        var job = await world.InsertJobAsync();

        var ran = await world.Worker.RunOnceAsync(default);

        Assert.Equal(1, ran);
        var state = await world.StateAsync(job);
        Assert.Equal(("Completed", "OK"), (state.Status, state.Outcome));
        Assert.NotNull(state.CompletedAt);
        Assert.Null(state.Objects);
        Assert.Contains("LOGIN_IS_SYSADMIN", state.Warnings!.Split(','));
        Assert.Equal(WriteRightsTarget.Hash(LinkType, LinkScope, world.Details.Server, world.Details.Port, world.Details.Database), state.Hash);
        Assert.Equal(LoginRightsVerdict.CanWrite, LoginWriteRights.Judge(state.Status, state.Outcome, state.Warnings, state.Hash, state.Hash!));
        var login = Assert.Single(world.Logins.Inner.Requests);
        Assert.Equal(new DatabaseLoginPurpose.LinkLoginCheck(job), login.Purpose);
        var record = Assert.Single(world.Recorder.Records);
        Assert.Equal((RelationalAuditActions.LinkLoginChecked, job, world.LinkId, world.LinkRevisionId, true, "OK"), (record.Action, record.JobId, record.LinkId, record.LinkRevisionId, record.LoginCanWrite, record.Outcome));
    }

    /// <summary>The link is removed after the login was resolved and before the second read: the check still completes, but the hash is NULL, so it can never be evidence.</summary>
    [LiveFact]
    public async Task LinkRemovedBetweenThePins_StoresNoHash()
    {
        var world = await World.CreateAsync();
        var job = await world.InsertJobAsync();
        world.Logins.AfterResolve = world.RemoveLinkAsync;

        await world.Worker.RunOnceAsync(default);

        var state = await world.StateAsync(job);
        Assert.Equal(("Completed", "OK"), (state.Status, state.Outcome));
        Assert.Null(state.Hash);
    }

    /// <summary>The required audit record cannot be written: the job ends Failed AUDIT_UNAVAILABLE with no warnings and no hash stored.</summary>
    [LiveFact]
    public async Task AuditWriteFailure_EndsAuditUnavailable_WithNoEvidenceStored()
    {
        var world = await World.CreateAsync();
        var job = await world.InsertJobAsync();
        world.Recorder.Throw = true;

        await world.Worker.RunOnceAsync(default);

        var state = await world.StateAsync(job);
        Assert.Equal(("Failed", RelationalErrorCodes.AuditUnavailable), (state.Status, state.Outcome));
        Assert.Null(state.Warnings);
        Assert.Null(state.Hash);
    }

    /// <summary>A job whose link was removed before the Runner took it never connects: no login is requested, the job ends Failed LINK_LOGIN_NOT_AVAILABLE with no hash, and the refusal is audited.</summary>
    [LiveFact]
    public async Task RefusedJob_NeverRequestsALogin_NeverConnects()
    {
        var world = await World.CreateAsync();
        var job = await world.InsertJobAsync();
        await world.RemoveLinkAsync();

        await world.Worker.RunOnceAsync(default);

        var state = await world.StateAsync(job);
        Assert.Equal(("Failed", RelationalErrorCodes.LinkLoginNotAvailable), (state.Status, state.Outcome));
        Assert.Null(state.Hash);
        Assert.Empty(world.Logins.Inner.Requests);
        Assert.Equal(RelationalErrorCodes.LinkLoginNotAvailable, Assert.Single(world.Recorder.Records).Outcome);
    }
}
