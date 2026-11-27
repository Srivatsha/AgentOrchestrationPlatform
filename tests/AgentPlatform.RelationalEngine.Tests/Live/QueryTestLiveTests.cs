// File: QueryTestLiveTests.cs
// LIVE proofs of the Runner query test job (project connections part b, slice B2b: D4; SE-B04, SE-B05, SE-B07, SE-B09, SE-B11, SE-B12; and the owner's read-only rule of 2026-11-27) with the REAL
// pieces: the real RelationalJobWorker claims a QueryTest job the test inserted by SQL (the Platform API insert is the next slice), the real SQL job store takes the payload and clears the sample
// values, the real service, resolver, manifest parser, validator, binder and the real SqlServer provider run a query against a test table in a schema this test creates in the shared platform TEST
// database (AGENTPLATFORM_TEST_DATABASE, never AgentPlatformDev) and drops afterwards. No database is created or dropped. The login source is a recording one that hands out the Windows identity
// of the test run, so "no connection" is proven by it seeing no request; the audit recorder is a capturing double (the real audit writer is covered by the Runner audit tests).
// Also proven here: the always-rolled-back transaction as the last wall (a write executed through the session, bypassing the validator, leaves nothing committed), a canary value in a failing
// conversion is in no part of the result, the job row, the audit record or the captured logs (SE-B05), the result purge and the sample-value purge of an expired unclaimed job (SE-B04).

using System.Data;
using System.Text.Json;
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

/// <summary>The query test job on a real SQL Server, through the real Runner worker.</summary>
public sealed class QueryTestLiveTests
{
    private const string Canary = "CANARY-77-xyzzy";
    private const string SelectItems = "SELECT Id, Name, Secret, Payload, Notes FROM {S}.items WHERE Id >= @min ORDER BY Id";
    private const string IntegerMin = "[{\"name\":\"min\",\"type\":\"integer\",\"required\":true}]";

    /// <summary>One scenario: an Active connection, a test schema and table, and the real worker over the real store.</summary>
    private sealed class World : IAsyncDisposable
    {
        /// <summary>Creates the world.</summary>
        private World()
        {
        }

        /// <summary>Gets or sets the seed.</summary>
        public SeededConnection Seed { get; private set; } = null!;

        /// <summary>Gets or sets the revision.</summary>
        public Guid Revision { get; private set; }

        /// <summary>Gets the schema.</summary>
        public string Schema { get; } = "qt_" + Guid.NewGuid().ToString("N")[..10];

        /// <summary>Gets the logins.</summary>
        public RecordingLoginSource Logins { get; } = new();

        /// <summary>Gets the recorder.</summary>
        public CapturingRecorder Recorder { get; } = new();

        /// <summary>Gets the provider log.</summary>
        public CapturingLogger<SqlServerRelationalProvider> ProviderLog { get; } = new();

        /// <summary>Gets the worker log.</summary>
        public CapturingLogger<RelationalJobWorker> WorkerLog { get; } = new();

        /// <summary>Gets or sets the store.</summary>
        public SqlRelationalJobResultStore Store { get; private set; } = null!;

        /// <summary>Gets or sets the worker.</summary>
        public RelationalJobWorker Worker { get; private set; } = null!;

        /// <summary>Test helper: create.</summary>
        public static async Task<World> CreateAsync(bool withTable = true)
        {
            var world = new World();
            var database = TestDatabase.Name;
            var details = new ConnectionDetails(@"localhost\SRI", 1433, database, EncryptMode.Optional, true, true);
            (world.Seed, world.Revision) = await PlatformSeed.CreateActiveAsync(details);
            if (withTable)
            {
                await LiveSql.ExecAsync(database, $"CREATE SCHEMA [{world.Schema}];");
                await LiveSql.ExecAsync(database, $"CREATE TABLE [{world.Schema}].[items] (Id int NOT NULL PRIMARY KEY, Name varchar(60) NOT NULL, Secret nvarchar(50) NOT NULL, Payload varbinary(10) NULL, Notes varchar(500) NULL);");
                await LiveSql.ExecAsync(
                    database,
                    $"INSERT INTO [{world.Schema}].[items] (Id, Name, Secret, Payload, Notes) SELECT n, CASE WHEN n = 1 THEN '{Canary}' ELSE 'name' + CONVERT(varchar(10), n) END, N'SECRETVALUE-' + CONVERT(nvarchar(10), n), 0x0102, REPLICATE('x', 300) FROM (VALUES (1),(2),(3),(4),(5),(6),(7),(8),(9),(10),(11)) AS v(n);");
            }

            var policy = new DatabaseTargetPolicy(new RelationalEngineOptions(), "Development");
            var resolver = new RelationalConnectionResolver(new SqlRelationalConnectionDetailsReader(TestDatabase.ConnectionString()), world.Logins, policy);
            var provider = new SqlServerRelationalProvider(world.ProviderLog, new SystemHostAddressResolver());
            var registry = new RelationalProviderRegistry(new IRelationalProvider[] { provider });
            world.Store = new SqlRelationalJobResultStore(TestDatabase.ConnectionString(), world.Seed.TenantId);
            var validator = new AllowListStatementValidator();
            var descriptor = new SqlServerConnectionEngineDescriptor(
                new RelationalConnectionTestService(resolver, registry, world.Recorder), new RelationalDiscoveryService(resolver, registry, world.Recorder),
                new RelationalQueryTestService(resolver, registry, world.Recorder, validator, world.Store));
            world.Worker = new RelationalJobWorker(new ConnectionEngineDescriptorRegistry(new IConnectionEngineDescriptor[] { descriptor }), world.WorkerLog, world.Store);
            return world;
        }

        /// <summary>Test helper: sql.</summary>
        public string Sql(string template) => template.Replace("{S}", Schema, StringComparison.Ordinal);

        /// <summary>Inserts a Pending QueryTest job and, when given, its payload (text and hash as passed: a wrong hash simulates tampering).</summary>
        public async Task<Guid> InsertJobAsync(string? queryText, string parameters = IntegerMin, string? samples = "{\"min\":1}", string? hash = null)
        {
            var job = Guid.NewGuid();
            await PlatformSeed.ExecAsync(
                "INSERT INTO connectors.RelationalIntrospectionJobs (JobId, TenantId, ConnectionId, RevisionId, RequestedBy, JobKind) VALUES (@J, @T, @C, @R, @U, N'QueryTest');",
                LiveSql.Guid("@J", job), LiveSql.Guid("@T", Seed.TenantId), LiveSql.Guid("@C", Seed.ConnectionId), LiveSql.Guid("@R", Revision), LiveSql.Guid("@U", Seed.Author));
            if (queryText is not null)
            {
                await PlatformSeed.ExecAsync(
                    "INSERT INTO connectors.RelationalQueryTestPayloads (JobId, TenantId, QueryText, QueryTextSha256, ParametersJson, SampleValuesJson) VALUES (@J, @T, @Q, @H, @P, @S);",
                    LiveSql.Guid("@J", job), LiveSql.Guid("@T", Seed.TenantId), LiveSql.Text("@Q", queryText), LiveSql.Text("@H", hash ?? Sha256(queryText)), LiveSql.Text("@P", parameters),
                    new SqlParameter("@S", SqlDbType.NVarChar, 4000) { Value = (object?)samples ?? DBNull.Value });
            }

            return job;
        }

        /// <summary>Runs the real worker once (claim, run, store).</summary>
        public Task<int> RunWorkerAsync() => Worker.RunOnceAsync(default);

        /// <summary>Reads the job and payload state of a job.</summary>
        public async Task<JobState> StateAsync(Guid job)
        {
            await using var connection = new SqlConnection(TestDatabase.ConnectionString());
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT j.Status, j.OutcomeCode, p.SampleValuesJson, p.ResultJson, p.ResultPurgeAfter, p.QueryText, p.QueryTextSha256 FROM connectors.RelationalIntrospectionJobs j LEFT JOIN connectors.RelationalQueryTestPayloads p ON p.JobId = j.JobId WHERE j.JobId = @J;";
            command.Parameters.Add(LiveSql.Guid("@J", job));
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            string? Text(int i) => reader.IsDBNull(i) ? null : reader.GetString(i);
            return new JobState(reader.GetString(0), Text(1), Text(2), Text(3), reader.IsDBNull(4) ? null : reader.GetDateTime(4), Text(5), Text(6));
        }

        /// <summary>Test helper: dispose.</summary>
        public async ValueTask DisposeAsync()
        {
            var database = TestDatabase.Name;
            foreach (var sql in new[]
            {
                $"DROP SYNONYM IF EXISTS [{Schema}].[syn];", $"DROP VIEW IF EXISTS [{Schema}].[v_items];", $"DROP TABLE IF EXISTS [{Schema}].[copy];", $"DROP TABLE IF EXISTS [{Schema}].[made];",
                $"DROP TABLE IF EXISTS [{Schema}].[items];", $"DROP SCHEMA IF EXISTS [{Schema}];",
            })
            {
                try
                {
                    await LiveSql.ExecAsync(database, sql);
                }
                catch (Exception)
                {
                    // Best-effort cleanup of this test's own objects.
                }
            }
        }
    }

    /// <summary>Test double or helper: job state.</summary>
    private sealed record JobState(string Status, string? OutcomeCode, string? SampleValuesJson, string? ResultJson, DateTime? ResultPurgeAfter, string? QueryText, string? QueryTextSha256);

    /// <summary>Test helper: sha256.</summary>
    private static string Sha256(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>SE-B04, SE-B07, SE-B09, SE-B11: the real worker claims the job, clears the sample values, runs the query with a typed parameter and stores columns and at most ten rows: 11 rows give 10 and truncated, a sensitive column is "[redacted]" and its value is absent, a 300-character cell is cut at 200, a varbinary column is listed unreadable with no value; the audit record is written before the result; the purge time is about 15 minutes ahead.</summary>
    [LiveFact]
    public async Task RealWorker_RunsTheQuery_WithTheBoundsOfSeB04()
    {
        await using var world = await World.CreateAsync();
        var resultWasNullAtAudit = false;
        var job = await world.InsertJobAsync(
            world.Sql(SelectItems), "{\"parameters\":" + IntegerMin + ",\"columns\":[{\"name\":\"Secret\",\"sensitive\":true}]}", "{\"min\":1}");
        world.Recorder.OnRecord = _ => resultWasNullAtAudit = world.StateAsync(job).GetAwaiter().GetResult().ResultJson is null;

        var ran = await world.RunWorkerAsync();

        Assert.Equal(1, ran);
        var state = await world.StateAsync(job);
        Assert.Equal(("Completed", "OK"), (state.Status, state.OutcomeCode));
        Assert.Null(state.SampleValuesJson); // cleared by the claim
        Assert.NotNull(state.QueryText); // the forensic record is kept
        Assert.True(resultWasNullAtAudit, "the audit record must be written before the result");
        Assert.InRange(state.ResultPurgeAfter!.Value, DateTime.UtcNow.AddMinutes(14), DateTime.UtcNow.AddMinutes(16));

        using var document = JsonDocument.Parse(state.ResultJson!);
        var root = document.RootElement;
        Assert.Equal(new[] { "Id", "Name", "Secret", "Payload", "Notes" }, root.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToArray());
        Assert.Equal(new[] { "int", "varchar", "nvarchar", "varbinary", "varchar" }, root.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("sqlType").GetString()).ToArray());
        Assert.Equal(new[] { true, true, true, false, true }, root.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("readable").GetBoolean()).ToArray());
        Assert.Equal(10, root.GetProperty("rows").GetArrayLength());
        Assert.True(root.GetProperty("truncated").GetBoolean());
        Assert.True(root.GetProperty("cellsTruncated").GetBoolean());
        var first = root.GetProperty("rows")[0];
        Assert.Equal("1", first[0].GetString());
        Assert.Equal("[redacted]", first[2].GetString());
        Assert.Equal(JsonValueKind.Null, first[3].ValueKind); // varbinary: listed, no value read
        Assert.Equal(200, first[4].GetString()!.Length);
        Assert.DoesNotContain("SECRETVALUE", state.ResultJson, StringComparison.Ordinal);
        Assert.True(root.GetProperty("writeRights").GetProperty("checked").GetBoolean());
        Assert.Equal("OK", root.GetProperty("outcomeCode").GetString());

        var record = Assert.Single(world.Recorder.Records, r => r.Action == RelationalAuditActions.QueryTested);
        Assert.Equal((job, Sha256(world.Sql(SelectItems)), 5, 10, true, "OK", world.Seed.Author), (record.JobId, record.QueryTextSha256!.Value.Hex, record.ColumnCount, record.RowCount, record.Truncated, record.Outcome, record.UserId));
        var login = Assert.Single(world.Logins.Requests);
        Assert.Equal(new DatabaseLoginPurpose.QueryTest(job), login.Purpose);
        Assert.Equal(world.Revision, login.RevisionId);
    }

    /// <summary>SE-B15 at run time of a test: a text sample "7" binds the integer parameter; rows 7 to 11 come back.</summary>
    [LiveFact]
    public async Task TextSampleValue_BindsAnIntegerParameter()
    {
        await using var world = await World.CreateAsync();
        var job = await world.InsertJobAsync(world.Sql(SelectItems), samples: "{\"min\":\"7\"}");

        await world.RunWorkerAsync();

        var state = await world.StateAsync(job);
        Assert.Equal("Completed", state.Status);
        using var document = JsonDocument.Parse(state.ResultJson!);
        Assert.Equal(5, document.RootElement.GetProperty("rows").GetArrayLength());
        Assert.Equal("7", document.RootElement.GetProperty("rows")[0][0].GetString());
        Assert.False(document.RootElement.GetProperty("truncated").GetBoolean());
    }

    /// <summary>The owner's rule on the live path: refused SQL (a DELETE) never connects, never requests a login, and the table is untouched.</summary>
    [LiveFact]
    public async Task RefusedSql_NeverConnects_AndNothingChanges()
    {
        await using var world = await World.CreateAsync();
        var job = await world.InsertJobAsync(world.Sql("DELETE FROM {S}.items"), "[]", "{}");

        await world.RunWorkerAsync();

        var state = await world.StateAsync(job);
        Assert.Equal(("Failed", RelationalErrorCodes.QueryNotReadOnly), (state.Status, state.OutcomeCode));
        Assert.Empty(world.Logins.Requests);
        Assert.Equal(11, await LiveSql.ScalarAsync(TestDatabase.Name, $"SELECT COUNT(*) FROM [{world.Schema}].[items];"));
    }

    /// <summary>SE-B07: a payload whose text was changed but whose hash was not (inserted that way: the table's trigger forbids a later UPDATE) fails closed with no connection.</summary>
    [LiveFact]
    public async Task TamperedPayload_FailsClosed_AndTheTriggerForbidsAnUpdate()
    {
        await using var world = await World.CreateAsync();
        var job = await world.InsertJobAsync(world.Sql(SelectItems), hash: Sha256("SELECT 1 AS something_else"));

        await world.RunWorkerAsync();

        var state = await world.StateAsync(job);
        Assert.Equal(("Failed", RelationalErrorCodes.QueryTestPayloadInvalid), (state.Status, state.OutcomeCode));
        Assert.Empty(world.Logins.Requests);
        Assert.NotNull(state.QueryText);
        // After insert the trigger makes the retained record immutable, so a later tamper by UPDATE is refused outright.
        var update = await Assert.ThrowsAsync<SqlException>(() => PlatformSeed.ExecAsync("UPDATE connectors.RelationalQueryTestPayloads SET QueryText = N'SELECT 2 AS changed' WHERE JobId = @J;", LiveSql.Guid("@J", job)));
        Assert.Equal(50551, update.Number);
    }

    /// <summary>SE-B07: a job with no payload row is QUERY_TEST_PAYLOAD_MISSING with no connection and no result.</summary>
    [LiveFact]
    public async Task JobWithoutPayload_FailsClosed()
    {
        await using var world = await World.CreateAsync(withTable: false);
        var job = await world.InsertJobAsync(null);

        await world.RunWorkerAsync();

        var state = await world.StateAsync(job);
        Assert.Equal(("Failed", RelationalErrorCodes.QueryTestPayloadMissing), (state.Status, state.OutcomeCode));
        Assert.Empty(world.Logins.Requests);
        Assert.Null(state.ResultJson);
    }

    /// <summary>SE-B09: when the required audit record cannot be written the job ends Failed AUDIT_UNAVAILABLE and no result is stored (the rows were read but never become visible).</summary>
    [LiveFact]
    public async Task AuditWriteFailure_EndsAuditUnavailable_WithNoResult()
    {
        await using var world = await World.CreateAsync();
        world.Recorder.Throw = true;
        var job = await world.InsertJobAsync(world.Sql(SelectItems));

        await world.RunWorkerAsync();

        var state = await world.StateAsync(job);
        Assert.Equal(("Failed", RelationalErrorCodes.AuditUnavailable), (state.Status, state.OutcomeCode));
        Assert.Null(state.ResultJson);
        Assert.Null(state.ResultPurgeAfter);
    }

    /// <summary>SE-B05: a conversion failure on a row holding a canary: the canary is in no part of ResultJson, the job row, the audit record, or the captured logs; the message is the fixed text for DB_CONVERSION_FAILED.</summary>
    [LiveFact]
    public async Task ConversionFailure_LeaksNoValue_Anywhere()
    {
        await using var world = await World.CreateAsync();
        var job = await world.InsertJobAsync(world.Sql("SELECT CAST(Name AS int) AS n FROM {S}.items WHERE Id = 1"), "[]", "{}");

        await world.RunWorkerAsync();

        var state = await world.StateAsync(job);
        Assert.Equal(("Failed", RelationalErrorCodes.DbConversionFailed), (state.Status, state.OutcomeCode));
        using var document = JsonDocument.Parse(state.ResultJson!);
        Assert.Equal("A value could not be converted to the type the query needs.", document.RootElement.GetProperty("message").GetString());
        var everything = string.Join(
            '\n', state.ResultJson, state.Status, state.OutcomeCode, string.Join('\n', world.Recorder.Records.Select(r => r.ToString())), string.Join('\n', world.ProviderLog.Lines), string.Join('\n', world.WorkerLog.Lines));
        Assert.DoesNotContain(Canary, everything, StringComparison.Ordinal);
        Assert.DoesNotContain("Conversion failed", everything, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>SE-B12: a synonym (which can point anywhere) is refused OBJECT_TYPE_NOT_ALLOWED before the statement runs; a view is fine.</summary>
    [LiveFact]
    public async Task Synonym_IsRefused_AndAViewIsAllowed()
    {
        await using var world = await World.CreateAsync();
        await LiveSql.ExecAsync(TestDatabase.Name, $"CREATE SYNONYM [{world.Schema}].[syn] FOR [{world.Schema}].[items];");
        await LiveSql.ExecAsync(TestDatabase.Name, $"CREATE VIEW [{world.Schema}].[v_items] AS SELECT Id, Name FROM [{world.Schema}].[items];");
        var viaSynonym = await world.InsertJobAsync(world.Sql("SELECT Id FROM {S}.syn WHERE Id >= @min"));
        await world.RunWorkerAsync();
        var viaView = await world.InsertJobAsync(world.Sql("SELECT Id FROM {S}.v_items WHERE Id >= @min"));
        await world.RunWorkerAsync();

        var synonym = await world.StateAsync(viaSynonym);
        var view = await world.StateAsync(viaView);

        Assert.Equal(("Failed", RelationalErrorCodes.ObjectTypeNotAllowed), (synonym.Status, synonym.OutcomeCode));
        Assert.Equal(("Completed", "OK"), (view.Status, view.OutcomeCode));
    }

    /// <summary>SE-B12 for the approved-query runtime path: the provider's ExecuteReadAsync refuses an approved query whose reads-from name is a synonym, and runs one over a table.</summary>
    [LiveFact]
    public async Task ApprovedQueryRead_RefusesASynonym_AndRunsOverATable()
    {
        await using var world = await World.CreateAsync();
        await LiveSql.ExecAsync(TestDatabase.Name, $"CREATE SYNONYM [{world.Schema}].[syn] FOR [{world.Schema}].[items];");
        var details = new ConnectionDetails(@"localhost\SRI", 1433, TestDatabase.Name, EncryptMode.Optional, true, true);
        using var login = DatabaseLogin.IntegratedSecurity();
        var context = new RelationalCallContext(world.Seed.TenantId, world.Seed.ConnectionId, world.Revision, details, login, new RelationalExecutionLimits(10, 1024 * 1024, 15), new DatabaseTargetPolicy(new RelationalEngineOptions(), "Development"));
        var provider = new SqlServerRelationalProvider(NullLogger<SqlServerRelationalProvider>.Instance, new SystemHostAddressResolver());
        var columns = new[] { new RelationalColumnDeclaration("Id", "int", false) };

        var viaSynonym = await provider.ExecuteReadAsync(new RelationalReadRequest(context, new ApprovedQueryOperation($"SELECT Id FROM {world.Schema}.syn", Array.Empty<RelationalParameter>(), columns, new[] { world.Schema + ".syn" })), default);
        var viaTable = await provider.ExecuteReadAsync(new RelationalReadRequest(context, new ApprovedQueryOperation($"SELECT TOP (2) Id FROM {world.Schema}.items ORDER BY Id", Array.Empty<RelationalParameter>(), columns, new[] { world.Schema + ".items" })), default);

        Assert.Equal(RelationalErrorCodes.ObjectTypeNotAllowed, viaSynonym.ErrorCode);
        Assert.True(viaTable.IsOk, viaTable.ErrorCode);
        Assert.Equal(2, viaTable.Records.Count);
    }

    /// <summary>SE-B04: a stored result is nulled once its purge time has passed, while the query text and hash are kept.</summary>
    [LiveFact]
    public async Task Result_IsPurgedAfterItsTime_AndTheForensicRecordStays()
    {
        await using var world = await World.CreateAsync();
        var job = await world.InsertJobAsync(world.Sql(SelectItems));
        await world.RunWorkerAsync();
        Assert.NotNull((await world.StateAsync(job)).ResultJson);

        await PlatformSeed.ExecAsync("UPDATE connectors.RelationalQueryTestPayloads SET ResultPurgeAfter = DATEADD(MINUTE, -1, SYSUTCDATETIME()) WHERE JobId = @J;", LiveSql.Guid("@J", job));
        await world.Store.ExpireStaleAsync(RelationalJobWorker.JobLifetime, default);

        var state = await world.StateAsync(job);
        Assert.Null(state.ResultJson);
        Assert.NotNull(state.QueryText);
        Assert.NotNull(state.QueryTextSha256);
        Assert.Equal("Completed", state.Status);
    }

    /// <summary>SE-B04: an expired, never-claimed job keeps no sample values after the expiry pass.</summary>
    [LiveFact]
    public async Task ExpiredUnclaimedJob_HasNoSampleValues()
    {
        await using var world = await World.CreateAsync(withTable: false);
        var job = await world.InsertJobAsync("SELECT 1 AS a", "[]", "{\"x\":\"typed-by-the-maker\"}");
        Assert.NotNull((await world.StateAsync(job)).SampleValuesJson);

        // RequestedAt cannot be edited (identity trigger), so "older than zero" stands for stale: every open job of THIS tenant requested before now is expired.
        await world.Store.ExpireStaleAsync(TimeSpan.Zero, default);

        var state = await world.StateAsync(job);
        Assert.Equal("Expired", state.Status);
        Assert.Null(state.SampleValuesJson);
        Assert.NotNull(state.QueryText);
    }

    /// <summary>The always-rolled-back transaction is the last wall (owner rule, defence in depth): statements that WRITE, run through the call session with a login that can write (the test identity) and
    /// bypassing the validator, leave nothing committed: an insert, update, delete, SELECT INTO and CREATE TABLE are all undone when the session is disposed. The session class is internal and the test
    /// project is its only friend; production has no path around the validator to it.</summary>
    [LiveFact]
    public async Task RollbackGuarantee_AWriteThroughTheSession_LeavesNothingCommitted()
    {
        await using var world = await World.CreateAsync();
        var details = new ConnectionDetails(@"localhost\SRI", 1433, TestDatabase.Name, EncryptMode.Optional, true, true);
        using var login = DatabaseLogin.IntegratedSecurity();
        var context = new RelationalCallContext(world.Seed.TenantId, world.Seed.ConnectionId, world.Revision, details, login, new RelationalExecutionLimits(10, 1024 * 1024, 15), new DatabaseTargetPolicy(new RelationalEngineOptions(), "Development"));
        long insideInserted;
        long insideCopied;

        var open = await SqlServerCallSession.OpenAsync(context, new SystemHostAddressResolver(), NullLogger.Instance, default);
        Assert.NotNull(open.Session);
        await using (var session = open.Session!)
        {
            foreach (var write in new[]
            {
                $"INSERT INTO [{world.Schema}].[items] (Id, Name, Secret) VALUES (100, 'w', N'w');", $"UPDATE [{world.Schema}].[items] SET Name = 'changed' WHERE Id = 2;", $"DELETE FROM [{world.Schema}].[items] WHERE Id = 3;",
                $"SELECT Id INTO [{world.Schema}].[copy] FROM [{world.Schema}].[items];", $"CREATE TABLE [{world.Schema}].[made] (a int);",
            })
            {
                await using var command = session.CreateCommand(write, 15);
                await command.ExecuteNonQueryAsync();
            }

            // The writes really ran inside the session (this is what makes the rollback proof meaningful).
            await using var inserted = session.CreateCommand($"SELECT COUNT(*) FROM [{world.Schema}].[items] WHERE Id = 100;", 15);
            insideInserted = Convert.ToInt64(await inserted.ExecuteScalarAsync());
            await using var copied = session.CreateCommand($"SELECT COUNT(*) FROM [{world.Schema}].[copy];", 15);
            insideCopied = Convert.ToInt64(await copied.ExecuteScalarAsync());
        }

        Assert.Equal((1L, 11L), (insideInserted, insideCopied));
        Assert.Equal(11, await LiveSql.ScalarAsync(TestDatabase.Name, $"SELECT COUNT(*) FROM [{world.Schema}].[items];"));
        Assert.Equal(0, await LiveSql.ScalarAsync(TestDatabase.Name, $"SELECT COUNT(*) FROM [{world.Schema}].[items] WHERE Id = 100 OR Name = 'changed';"));
        Assert.Equal(1, await LiveSql.ScalarAsync(TestDatabase.Name, $"SELECT COUNT(*) FROM [{world.Schema}].[items] WHERE Id = 3;"));
        Assert.Equal(0, await LiveSql.ScalarAsync(TestDatabase.Name, $"SELECT COUNT(*) FROM sys.tables t JOIN sys.schemas s ON s.schema_id = t.schema_id WHERE s.name = N'{world.Schema}' AND t.name IN (N'copy', N'made');"));
    }
}
