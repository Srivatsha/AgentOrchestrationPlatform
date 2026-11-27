// File: QueryTestServiceTests.cs
// Unit proofs of RelationalQueryTestService and its result document (project connections part b: SE-B04, SE-B06, SE-B07, SE-B09, SE-B11). The service, resolver, binder, manifest parser and the
// REAL allow-list validator run for real; only the store (it hands back a payload), the provider (it records what it was asked) and the login source are doubles, so every "never connects" claim
// is proven by the doubles seeing nothing. The live tests (Live/QueryTestLiveTests.cs) prove the same service against a real SQL Server, the real store and the real Runner worker.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Usage;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Application;

/// <summary>Tests of the query test service over doubles.</summary>
public sealed class QueryTestServiceTests
{
    private const string Select = "SELECT Id, Name FROM dbo.items WHERE Id >= @min";
    private const string IntegerMin = "[{\"name\":\"min\",\"type\":\"integer\",\"required\":true}]";

    /// <summary>Test double or helper: stub store.</summary>
    private sealed class StubStore : IRelationalJobResultStore
    {
        /// <summary>Gets or sets the payload.</summary>
        public QueryTestPayload? Payload { get; set; }

        /// <summary>Gets or sets the takes.</summary>
        public int Takes { get; private set; }

        /// <summary>Test helper: take query test payload.</summary>
        public Task<QueryTestPayload?> TakeQueryTestPayloadAsync(RelationalJobTarget target, CancellationToken cancellationToken)
        {
            Takes++;
            return Task.FromResult(Payload);
        }

        /// <inheritdoc/>
        public Task<bool> TryClaimAsync(RelationalJobTarget target, string runnerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <inheritdoc/>
        public Task<RelationalJobTarget?> ClaimNextAsync(string runnerId, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <inheritdoc/>
        public Task<bool> CompleteAsync(RelationalJobTarget target, DiscoveryOutcome outcome, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <inheritdoc/>
        public Task<bool> CompleteTestAsync(RelationalJobTarget target, ConnectionTestResult result, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <inheritdoc/>
        public Task<bool> CompleteQueryTestAsync(RelationalJobTarget target, QueryTestOutcome outcome, DateTime purgeAfter, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <inheritdoc/>
        public Task<int> ExpireStaleAsync(TimeSpan olderThan, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    /// <summary>Test double or helper: rig.</summary>
    private sealed class Rig
    {
        /// <summary>Gets the tenant.</summary>
        public Guid Tenant { get; } = Guid.NewGuid();

        /// <summary>Gets the connection.</summary>
        public Guid Connection { get; } = Guid.NewGuid();

        /// <summary>Gets the revision.</summary>
        public Guid Revision { get; } = Guid.NewGuid();

        /// <summary>Gets the job.</summary>
        public Guid Job { get; } = Guid.NewGuid();

        /// <summary>Gets the requester.</summary>
        public Guid Requester { get; } = Guid.NewGuid();

        /// <summary>Gets the provider.</summary>
        public FakeProvider Provider { get; } = new();

        /// <summary>Gets the logins.</summary>
        public RecordingLoginSource Logins { get; } = new();

        /// <summary>Gets the recorder.</summary>
        public CapturingRecorder Recorder { get; } = new();

        /// <summary>Gets the store.</summary>
        public StubStore Store { get; } = new();

        /// <summary>Gets the details.</summary>
        public FakeDetailsReader Details { get; } = new();

        /// <summary>Gets the service.</summary>
        public RelationalQueryTestService Service { get; }

        /// <summary>Gets the target.</summary>
        public RelationalJobTarget Target => new(Tenant, Connection, Revision, Job, Requester, RelationalJobKinds.QueryTest);

        /// <summary>Creates the rig.</summary>
        public Rig(ConnectionDetails? details = null)
        {
            Details.Rows[(Tenant, Connection, Revision)] = details ?? new ConnectionDetails("dbhost", 1433, "Lab", EncryptMode.Mandatory, false, true);
            var resolver = new RelationalConnectionResolver(Details, Logins, new DatabaseTargetPolicy(new RelationalEngineOptions(), "Production"));
            Service = new RelationalQueryTestService(resolver, new RelationalProviderRegistry(new[] { Provider }), Recorder, new AllowListStatementValidator(), Store);
        }

        /// <summary>Test helper: payload.</summary>
        public void Payload(string sql, string parameters = IntegerMin, string? samples = "{\"min\":1}", string? hash = null, Guid? tenant = null) =>
            Store.Payload = new QueryTestPayload(Job, tenant ?? Tenant, sql, hash ?? Hash(sql), parameters, samples);
    }

    /// <summary>Test helper: hash.</summary>
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>SE-B06: a connection whose cost guard is Off runs a test with the operator default; Custom and Default are kept.</summary>
    [Fact]
    public async Task OffConnection_TestRunContextCarriesTheOperatorDefault()
    {
        var rig = new Rig(new ConnectionDetails("dbhost", 1433, "Lab", EncryptMode.Mandatory, false, true, CostGuardMode.Off));
        rig.Payload(Select);

        var outcome = await rig.Service.TestAsync(rig.Target, default);

        Assert.True(outcome.IsOk, outcome.OutcomeCode);
        var context = Assert.Single(rig.Provider.QueryTests).Context;
        Assert.Equal(CostGuardMode.Default, context.Details.CostGuardMode);
        Assert.Null(context.Details.CostGuardLimit);
        Assert.Equal(RelationalLimits.ResolveQueryCostLimit(context.Details.CostGuardMode, context.Details.CostGuardLimit, 100), 100);
        Assert.Equal(CostGuardMode.Default, QueryTestGovernance.Govern(new ConnectionDetails("h", 1, "d", EncryptMode.Mandatory, false, true, CostGuardMode.Off, 5)).CostGuardMode);
        var custom = new ConnectionDetails("h", 1, "d", EncryptMode.Mandatory, false, true, CostGuardMode.Custom, 250);
        Assert.Equal(custom, QueryTestGovernance.Govern(custom));
    }

    /// <summary>SE-B04, SE-B06: ten rows, 200-character cells, the default 15 s timeout (never above 30), the QueryTest login purpose.</summary>
    [Fact]
    public async Task TestRun_UsesTheFixedLimitsAndThePurpose()
    {
        var rig = new Rig();
        rig.Payload(Select);

        await rig.Service.TestAsync(rig.Target, default);

        var (context, statement) = Assert.Single(rig.Provider.QueryTests);
        Assert.Equal((QueryTestLimits.MaxRows, QueryTestLimits.MaxCellCharacters, RelationalLimits.DefaultTimeoutSeconds), (context.Limits.EffectiveCap, context.Limits.MaxCellCharacters, context.Limits.TimeoutSeconds));
        Assert.True(context.Limits.TimeoutSeconds <= RelationalLimits.PlatformMaxTimeoutSeconds);
        Assert.Equal((10, 50, 200), (statement.RowCap, statement.MaxColumns, statement.MaxCellCharacters));
        var login = Assert.Single(rig.Logins.Requests);
        Assert.Equal(new DatabaseLoginPurpose.QueryTest(rig.Job), login.Purpose);
        Assert.Equal(rig.Revision, login.RevisionId);
    }

    /// <summary>SE-B07: sample values are bound as typed parameters (a text "1042" for an integer becomes a long), the sensitive column names reach the provider, the reads-from names are passed on.</summary>
    [Fact]
    public async Task SampleValuesAreBoundTyped_AndSensitiveColumnsAndReadsFromTravelWithTheStatement()
    {
        var rig = new Rig();
        rig.Payload(Select, "{\"parameters\":" + IntegerMin + ",\"columns\":[{\"name\":\"Name\",\"sensitive\":true},{\"name\":\"Id\",\"sensitive\":false}]}", "{\"min\":\"1042\"}");

        var outcome = await rig.Service.TestAsync(rig.Target, default);

        Assert.True(outcome.IsOk, outcome.OutcomeCode);
        var statement = Assert.Single(rig.Provider.QueryTests).Statement;
        var parameter = Assert.Single(statement.Parameters);
        Assert.Equal((RelationalValueType.Int64, 1042L), (parameter.Type, (long)parameter.Value!));
        Assert.Equal(new[] { "Name" }, statement.SensitiveColumns.ToArray());
        Assert.Equal(new[] { "dbo.items" }, statement.ReadsFrom.ToArray());
    }

    /// <summary>SE-B07: a sample value that does not fit its type fails the job with invalid_arguments and nothing connects.</summary>
    [Fact]
    public async Task BadSampleValue_FailsWithoutConnecting()
    {
        var rig = new Rig();
        rig.Payload(Select, samples: "{\"min\":\"abc\"}");

        var outcome = await rig.Service.TestAsync(rig.Target, default);

        Assert.Equal(RelationalErrorCodes.InvalidArguments, outcome.OutcomeCode);
        Assert.Empty(rig.Logins.Requests);
        Assert.Equal(0, rig.Provider.Calls);
        Assert.Equal(0, rig.Details.Lookups);
    }

    /// <summary>The owner's read-only rule on the test path: every refused statement ends the job QUERY_NOT_READ_ONLY with no lookup, no lease and no provider call.</summary>
    [Theory]
    [InlineData("DELETE FROM dbo.items")]
    [InlineData("UPDATE dbo.items SET Name = 'x'")]
    [InlineData("INSERT dbo.items (Id) VALUES (1)")]
    [InlineData("SELECT Id INTO dbo.copy FROM dbo.items")]
    [InlineData("EXEC dbo.p")]
    [InlineData("SELECT 1; DROP TABLE dbo.items")]
    [InlineData("WITH x AS (SELECT 1 AS a) UPDATE dbo.items SET Id = 1")]
    public async Task RefusedSql_NeverConnects(string sql)
    {
        var rig = new Rig();
        rig.Payload(sql, "[]", "{}");

        var outcome = await rig.Service.TestAsync(rig.Target, default);

        Assert.Equal(RelationalErrorCodes.QueryNotReadOnly, outcome.OutcomeCode);
        Assert.Empty(rig.Logins.Requests);
        Assert.Equal(0, rig.Provider.Calls);
        Assert.Equal(0, rig.Details.Lookups);
        Assert.Equal(RelationalAuditActions.QueryTested, Assert.Single(rig.Recorder.Records).Action);
    }

    /// <summary>SE-B07: a payload whose text no longer matches its hash, or whose tenant is not the job's, fails closed with no connection.</summary>
    [Fact]
    public async Task TamperedPayload_FailsClosed()
    {
        var rig = new Rig();
        rig.Payload(Select, hash: Hash("SELECT 1 AS other"));
        var changedText = await rig.Service.TestAsync(rig.Target, default);

        rig.Payload(Select, tenant: Guid.NewGuid());
        var foreignTenant = await rig.Service.TestAsync(rig.Target, default);

        Assert.Equal(RelationalErrorCodes.QueryTestPayloadInvalid, changedText.OutcomeCode);
        Assert.Equal(RelationalErrorCodes.QueryTestPayloadInvalid, foreignTenant.OutcomeCode);
        Assert.Empty(rig.Logins.Requests);
        Assert.Equal(0, rig.Provider.Calls);
    }

    /// <summary>SE-B07: a job with no payload is QUERY_TEST_PAYLOAD_MISSING with nothing stored and no connection.</summary>
    [Fact]
    public async Task MissingPayload_FailsClosed()
    {
        var rig = new Rig();

        var outcome = await rig.Service.TestAsync(rig.Target, default);

        Assert.Equal(RelationalErrorCodes.QueryTestPayloadMissing, outcome.OutcomeCode);
        Assert.Null(outcome.ResultJson);
        Assert.Empty(rig.Logins.Requests);
        Assert.Equal(0, rig.Provider.Calls);
    }

    /// <summary>SE-B09: the audit write happens before the result exists, carries the digest and only fixed fields, and a failed write ends the job AUDIT_UNAVAILABLE with no result at all.</summary>
    [Fact]
    public async Task Audit_IsWrittenBeforeTheResult_AndItsFailureWithholdsTheResult()
    {
        var rig = new Rig();
        rig.Payload(Select);
        rig.Provider.QueryTestResult = new QueryTestReadResult(new[] { new QueryTestColumn("Id", "int", true) }, false, new IReadOnlyList<string?>[] { new string?[] { "VALUE-CANARY" } }, false, false, null);
        var written = rig.Recorder;

        var ok = await rig.Service.TestAsync(rig.Target, default);

        var record = Assert.Single(written.Records);
        Assert.Equal((RelationalAuditActions.QueryTested, rig.Job, Hash(Select), 1, 1, "OK", rig.Requester), (record.Action, record.JobId, record.QueryTextSha256!.Value.Hex, record.ColumnCount, record.RowCount, record.Outcome, record.UserId));
        Assert.DoesNotContain("VALUE-CANARY", record.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Select, record.ToString(), StringComparison.Ordinal);
        Assert.NotNull(ok.ResultJson);

        rig.Recorder.Throw = true;
        var failed = await rig.Service.TestAsync(rig.Target, default);

        Assert.Equal(RelationalErrorCodes.AuditUnavailable, failed.OutcomeCode);
        Assert.Null(failed.ResultJson);
    }

    /// <summary>SE-B11: the write-right probe runs on a test that reached the database and its warning codes are in the result; an unreadable probe is "never checked".</summary>
    [Fact]
    public async Task WriteRights_AreProbedAndStoredInTheResult()
    {
        var rig = new Rig();
        rig.Payload(Select);
        rig.Provider.Warnings = new[] { WriteRightWarnings.LoginCanWrite };

        var outcome = await rig.Service.TestAsync(rig.Target, default);

        using var document = JsonDocument.Parse(outcome.ResultJson!);
        var rights = document.RootElement.GetProperty("writeRights");
        Assert.True(rights.GetProperty("checked").GetBoolean());
        Assert.True(rights.GetProperty("loginCanWrite").GetBoolean());
        Assert.Equal("LOGIN_CAN_WRITE", rights.GetProperty("warnings")[0].GetString());
        Assert.True(Assert.Single(rig.Recorder.Records).LoginCanWrite);

        var readOnly = new Rig();
        readOnly.Payload(Select);
        var clean = await readOnly.Service.TestAsync(readOnly.Target, default);
        using var cleanDocument = JsonDocument.Parse(clean.ResultJson!);
        Assert.True(cleanDocument.RootElement.GetProperty("writeRights").GetProperty("checked").GetBoolean());
        Assert.False(cleanDocument.RootElement.GetProperty("writeRights").GetProperty("loginCanWrite").GetBoolean());
        Assert.False(readOnly.Recorder.Records.Single().LoginCanWrite);
    }

    /// <summary>SE-B05: a failure result carries a fixed message per code and no driver or value text.</summary>
    [Fact]
    public async Task Failure_ResultCarriesFixedMessage()
    {
        var rig = new Rig();
        rig.Payload(Select);
        rig.Provider.QueryTestResult = QueryTestReadResult.Fail(RelationalErrorCodes.DbConversionFailed);

        var outcome = await rig.Service.TestAsync(rig.Target, default);

        Assert.Equal(RelationalErrorCodes.DbConversionFailed, outcome.OutcomeCode);
        using var document = JsonDocument.Parse(outcome.ResultJson!);
        Assert.Equal("A value could not be converted to the type the query needs.", document.RootElement.GetProperty("message").GetString());
        Assert.Equal(0, document.RootElement.GetProperty("rows").GetArrayLength());
    }

    /// <summary>SE-B04: ResultJson never exceeds 256 K characters: trailing rows are dropped and truncated is set.</summary>
    [Fact]
    public async Task ResultJson_IsCappedAt256K_ByDroppingTrailingRows()
    {
        var rig = new Rig();
        rig.Payload(Select);
        var cell = new string('"', 200); // every quote is escaped to six characters, so ten wide rows exceed the cap
        var columns = Enumerable.Range(0, 50).Select(i => new QueryTestColumn("c" + i, "varchar", true)).ToList();
        var rows = Enumerable.Range(0, 10).Select(_ => (IReadOnlyList<string?>)Enumerable.Repeat<string?>(cell, 50).ToList()).ToList();
        rig.Provider.QueryTestResult = new QueryTestReadResult(columns, true, rows, false, true, null);

        var outcome = await rig.Service.TestAsync(rig.Target, default);

        Assert.True(outcome.ResultJson!.Length <= QueryTestLimits.MaxResultJsonCharacters, outcome.ResultJson.Length.ToString());
        using var document = JsonDocument.Parse(outcome.ResultJson);
        Assert.True(document.RootElement.GetProperty("truncated").GetBoolean());
        Assert.True(document.RootElement.GetProperty("columnsTruncated").GetBoolean());
        Assert.InRange(document.RootElement.GetProperty("rowCount").GetInt32(), 1, 9);
    }

    /// <summary>The result document has the documented shape, with a row aligned to the columns.</summary>
    [Fact]
    public void ResultJson_HasTheDocumentedShape()
    {
        var read = new QueryTestReadResult(
            new[] { new QueryTestColumn("Id", "int", true), new QueryTestColumn("Bin", "varbinary", false) }, false, new IReadOnlyList<string?>[] { new string?[] { "1", null } }, true, false, null);

        var text = QueryTestResultJson.Build("OK", 12, read, new QueryTestWriteRights(true, new[] { "LOGIN_CAN_WRITE" }));

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        Assert.Equal("OK", root.GetProperty("outcomeCode").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("message").ValueKind);
        Assert.Equal(12, root.GetProperty("elapsedMs").GetInt32());
        Assert.False(root.GetProperty("columns")[1].GetProperty("readable").GetBoolean());
        Assert.Equal("varbinary", root.GetProperty("columns")[1].GetProperty("sqlType").GetString());
        Assert.Equal("1", root.GetProperty("rows")[0][0].GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("rows")[0][1].ValueKind);
        Assert.True(root.GetProperty("truncated").GetBoolean());
        Assert.Equal(1, root.GetProperty("rowCount").GetInt32());
    }
}
