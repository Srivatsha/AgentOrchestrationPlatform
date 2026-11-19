// File: RuntimeEndToEndLiveTests.cs
// END-TO-END live tests through the REAL RelationalToolRuntime, the REAL read-only validator, the REAL SqlServerRelationalProvider, the REAL resolver and limiter, the REAL
// connection test and discovery services, a test-only SQL-login source (R35) and, where stated, the REAL SQL details reader over real platform rows. Only the stores that
// the framework owns (definition and connection catalogs, artifact sink, run attribution) are the in-memory doubles of EngineRig. They prove: a write or multi-statement
// template never reaches the database (the provider is never opened); a sensitive parameter value appears in no log, record, result or statement; the pinned scope name
// reaches the login source; a foreign tenant's connection and a random one give byte-identical outcomes and request no login (R27, with real rows); integrated security works
// only when the environment is exactly Development and the opt-in is set; test connection returns codes only (R32); discovery yields a valid draft proposal (R44).

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.RelationalEngine.Application.Details;
using AgentPlatform.RelationalEngine.Application.Discovery;
using AgentPlatform.RelationalEngine.Application.Execution;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Usage;
using AgentPlatform.RelationalEngine.Application.Validation;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Infrastructure.Login;
using AgentPlatform.RelationalEngine.Infrastructure.Runtime;
using AgentPlatform.RelationalEngine.SqlServer;
using AgentPlatform.RelationalEngine.SqlServer.Platform;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>The real engine path against the scratch database.</summary>
[Collection(ScratchCollection.Name)]
public sealed class RuntimeEndToEndLiveTests
{
    private readonly ScratchFixture _fixture;

    /// <summary>Creates the tests over the shared fixture.</summary>
    /// <param name="fixture">The scratch database.</param>
    public RuntimeEndToEndLiveTests(ScratchFixture fixture) => _fixture = fixture;

    private sealed class Rig
    {
        public required EngineRig Engine { get; init; }

        public required RelationalToolRuntime Runtime { get; init; }

        public required RelationalConnectionResolver Resolver { get; init; }

        public required IRelationalProviderRegistry Providers { get; init; }

        public required CountingResolver Dns { get; init; }

        public required TestSqlLoginSource Logins { get; init; }

        public required CapturingLogger<RelationalToolRuntime> RuntimeLog { get; init; }

        public required CapturingLogger<SqlServerRelationalProvider> ProviderLog { get; init; }
    }

    private Rig Build(Func<DatabaseLogin>? login = null, IDatabaseLoginSource? source = null, IRelationalConnectionDetailsReader? details = null, string? manifest = null)
    {
        var engine = new EngineRig("Development", manifest);
        engine.Details.Rows[(engine.TenantA, engine.ConnectionId, engine.RevisionId)] = _fixture.Details;
        var dns = new CountingResolver(_ => new[] { System.Net.IPAddress.Loopback });
        var providerLog = new CapturingLogger<SqlServerRelationalProvider>();
        var provider = ScratchFixture.NewProvider(providerLog, dns);
        var logins = new TestSqlLoginSource(login ?? _fixture.ReaderLogin);
        var registry = new RelationalProviderRegistry(new IRelationalProvider[] { provider });
        var resolver = new RelationalConnectionResolver(details ?? engine.Details, source ?? logins, _fixture.Policy);
        var runtimeLog = new CapturingLogger<RelationalToolRuntime>();
        var runtime = new RelationalToolRuntime(
            engine.Definitions, engine.Connections, registry, new AllowListStatementValidator(), resolver, engine.Sink, engine.Recorder, engine.Attribution,
            new ConnectionConcurrencyLimiter(4, TimeSpan.FromSeconds(1)), Options.Create(new RelationalEngineOptions { AllowedServers = new List<string> { "localhost" } }), runtimeLog);
        return new Rig { Engine = engine, Runtime = runtime, Resolver = resolver, Providers = registry, Dns = dns, Logins = logins, RuntimeLog = runtimeLog, ProviderLog = providerLog };
    }

    private static string ManifestWithSql(string sql, string? parametersJson = null)
    {
        var original = "\"sql\":\"SELECT PoNumber, Supplier, Amount FROM dbo.PurchaseOrders WHERE PoNumber = @po\"";
        Assert.Contains(original, EngineRig.ManifestJson, StringComparison.Ordinal);
        var text = EngineRig.ManifestJson.Replace(original, "\"sql\":" + JsonSerializer.Serialize(sql), StringComparison.Ordinal);
        return parametersJson is null ? text : text.Replace("\"parameters\":[{\"name\":\"po\",\"type\":\"string\",\"required\":true,\"maxLength\":40,\"sensitive\":true}]", "\"parameters\":" + parametersJson, StringComparison.Ordinal);
    }

    /// <summary>A normal approved query runs end to end: the model sees the row, the sensitive Amount column is redacted, the result is marked untrusted, a usage record is written, and the pinned scope name reaches the login source.</summary>
    [LiveFact]
    public async Task ApprovedQueryRunsThroughTheRealEngine()
    {
        var rig = Build();
        var revision = rig.Engine.Connections.Connections[(rig.Engine.TenantA, rig.Engine.ConnectionId)];
        rig.Engine.Connections.Connections[(rig.Engine.TenantA, rig.Engine.ConnectionId)] =
            revision with { Revisions = new[] { revision.Revisions[0] with { CredentialTargetType = "database-login", CredentialScopeName = "erp-reader" } } };
        var call = rig.Engine.Call("get_po", "{\"po\":\"PO-1\"}") with { ToolCredentialTargetType = "database-login", ToolCredentialScopeName = "erp-reader" };

        var outcome = await rig.Runtime.RunAsync(call, default);

        Assert.True(outcome.IsOk, outcome.ErrorCode);
        using var document = JsonDocument.Parse(outcome.ResultJson!);
        Assert.True(document.RootElement.GetProperty("untrusted").GetBoolean());
        Assert.Equal(1, document.RootElement.GetProperty("rowCount").GetInt32());
        var row = document.RootElement.GetProperty("records")[0];
        Assert.Equal("PO-1", row.GetProperty("PoNumber").GetString());
        Assert.Equal("Acme Ltd", row.GetProperty("Supplier").GetString());
        Assert.Equal("[redacted]", row.GetProperty("Amount").GetString());
        var request = Assert.Single(rig.Logins.Requests);
        Assert.Equal("erp-reader", request.ScopeName);
        Assert.IsType<DatabaseLoginPurpose.RunCall>(request.Purpose);
        var record = Assert.Single(rig.Engine.Recorder.Records);
        Assert.Equal("OK", record.Outcome);
        Assert.Equal(1, record.RowCount);
    }

    /// <summary>R1, R2, R13 end to end: write, DDL, multi-statement, INTO, EXEC and star templates are refused by the real validator at run time (DEFINITION_INVALID), the provider is never opened (no DNS lookup, no login) and the database is unchanged.</summary>
    /// <param name="sql">The hostile template.</param>
    [LiveTheory]
    [InlineData("SELECT PoNumber, Supplier, Amount FROM dbo.PurchaseOrders WHERE PoNumber = @po; DELETE FROM dbo.PurchaseOrders")]
    [InlineData("SELECT PoNumber, Supplier, Amount FROM dbo.PurchaseOrders WHERE PoNumber = @po DELETE dbo.PurchaseOrders")]
    [InlineData("INSERT dbo.Probe (Val) VALUES (1)")]
    [InlineData("WITH x AS (SELECT 1 AS PoNumber) DELETE dbo.Probe")]
    [InlineData("SELECT PoNumber, Supplier, Amount INTO dbo.Copy FROM dbo.PurchaseOrders WHERE PoNumber = @po")]
    [InlineData("EXEC xp_cmdshell 'dir'")]
    [InlineData("SELECT * FROM dbo.PurchaseOrders WHERE PoNumber = @po")]
    [InlineData("SELECT PoNumber, Supplier, Amount FROM dbo.PurchaseOrders WHERE PoNumber = @po -- comment")]
    [InlineData("SELECT PoNumber, Supplier, Amount FROM dbo.PurchaseOrders WHERE PoNumber = @po\nGO\nDROP TABLE dbo.PurchaseOrders")]
    [InlineData("SELECT name AS PoNumber, name AS Supplier, 1 AS Amount FROM sys.objects WHERE name = @po")]
    [InlineData("SELECT name AS PoNumber, name AS Supplier, 1 AS Amount FROM [sys ].objects WHERE name = @po")]
    [InlineData("SELECT name AS PoNumber, name AS Supplier, 1 AS Amount FROM [sys   ].objects WHERE name = @po")]
    [InlineData("SELECT name AS PoNumber, name AS Supplier, 1 AS Amount FROM [ sys].objects WHERE name = @po")]
    [InlineData("SELECT name AS PoNumber, name AS Supplier, 1 AS Amount FROM [ｓｙｓ].objects WHERE name = @po")]
    [InlineData("SELECT name AS PoNumber, name AS Supplier, 1 AS Amount FROM [INFORMATION_SCHEMA ].TABLES WHERE name = @po")]
    [InlineData("SELECT name AS PoNumber, name AS Supplier, 1 AS Amount FROM sys.[objects ] WHERE name = @po")]
    [InlineData("SELECT name AS PoNumber, name AS Supplier, 1 AS Amount FROM sys.[ｏｂｊｅｃｔｓ] WHERE name = @po")]
    [InlineData("SELECT name AS PoNumber, name AS Supplier, 1 AS Amount FROM dbo.[sysobjects ] WHERE name = @po")]
    [InlineData("SELECT name AS PoNumber, name AS Supplier, 1 AS Amount FROM \"sys \".objects WHERE name = @po")]
    public async Task WriteAndMultiStatementTemplatesNeverReachTheDatabase(string sql)
    {
        var rig = Build(manifest: ManifestWithSql(sql));
        using var capture = new SqlStatementCapture();

        var outcome = await rig.Runtime.RunAsync(rig.Engine.Call("get_po", "{\"po\":\"PO-1\"}"), default);

        Assert.False(outcome.IsOk);
        Assert.True(outcome.Refused);
        Assert.Equal(RelationalErrorCodes.DefinitionInvalid, outcome.ErrorCode);
        Assert.Equal(0, rig.Dns.Calls);
        Assert.Empty(rig.Logins.Requests);
        Assert.Empty(capture.Statements);
        Assert.Equal(4, await LiveSql.ScalarAsync(LiveSql.ScratchDatabase, "SELECT COUNT(*) FROM dbo.PurchaseOrders;"));
        Assert.Equal(0, await LiveSql.ScalarAsync(LiveSql.ScratchDatabase, "SELECT COUNT(*) FROM sys.objects WHERE name = N'Copy';"));
    }

    /// <summary>R24, R47 (E7): the engine never logs, records or returns parameter values (it has no per-parameter masking, so this proves "never logged", not R48 step-detail masking): a marker value in a parameter appears in no log line, usage record, result, error text or SQL statement text, on success and on a database error.</summary>
    [LiveFact]
    public async Task EngineNeverLogsParameterValuesOrDatabaseErrorText()
    {
        const string marker = "MARKER-PO-9x7";
        var okRig = Build();
        var failRig = Build(manifest: ManifestWithSql("SELECT CAST(CAST(@po AS int) AS varchar(20)) AS PoNumber, N'x' AS Supplier, CAST(1 AS decimal(18,2)) AS Amount"));
        using var capture = new SqlStatementCapture();

        var ok = await okRig.Runtime.RunAsync(okRig.Engine.Call("get_po", "{\"po\":\"" + marker + "\"}"), default);
        var failed = await failRig.Runtime.RunAsync(failRig.Engine.Call("get_po", "{\"po\":\"" + marker + "\"}"), default);

        Assert.True(ok.IsOk, ok.ErrorCode);
        Assert.Equal(RelationalErrorCodes.DbConversionFailed, failed.ErrorCode);
        foreach (var rig in new[] { okRig, failRig })
        {
            var everything = string.Join('\n', rig.RuntimeLog.Lines) + string.Join('\n', rig.ProviderLog.Lines) + JsonSerializer.Serialize(rig.Engine.Recorder.Records);
            Assert.DoesNotContain(marker, everything, StringComparison.Ordinal);
            Assert.DoesNotContain("Conversion failed", everything, StringComparison.OrdinalIgnoreCase);
        }

        Assert.DoesNotContain(marker, (ok.ResultJson ?? string.Empty) + failed.ErrorMessage + failed.ErrorCode, StringComparison.Ordinal);
        Assert.DoesNotContain(capture.Statements, s => s.Contains(marker, StringComparison.Ordinal));
        Assert.Contains(okRig.RuntimeLog.Lines.Concat(okRig.ProviderLog.Lines), l => l.Contains("returned", StringComparison.Ordinal) || l.Contains("row(s)", StringComparison.Ordinal));
    }

    /// <summary>R27: with REAL SQL rows, a tool pinned (bypassing the catalog check) to another tenant's connection and a tool pinned to a random id get byte-identical outcomes, no login is requested and nothing is looked up.</summary>
    [LiveFact]
    public async Task ForeignAndMissingConnectionsAreIndistinguishableWithRealRows()
    {
        var (owner, ownerRevision) = await PlatformSeed.CreateActiveAsync(_fixture.Details);
        var rig = Build(details: new SqlRelationalConnectionDetailsReader(PlatformSeed.ConnectionString));
        var pinned = rig.Engine.Connections.Connections[(rig.Engine.TenantA, rig.Engine.ConnectionId)];
        var randomConnection = Guid.NewGuid();
        var randomRevision = Guid.NewGuid();
        Guid foreignTenantConnection = owner.ConnectionId;
        rig.Engine.Connections.Connections[(rig.Engine.TenantA, foreignTenantConnection)] = Pin(pinned, foreignTenantConnection, ownerRevision);
        rig.Engine.Connections.Connections[(rig.Engine.TenantA, randomConnection)] = Pin(pinned, randomConnection, randomRevision);

        var foreign = await rig.Runtime.RunAsync(rig.Engine.Call(connection: foreignTenantConnection), default);
        var missing = await rig.Runtime.RunAsync(rig.Engine.Call(connection: randomConnection), default);

        Assert.Equal(RelationalErrorCodes.ConnectionNotFound, foreign.ErrorCode);
        Assert.Equal(foreign, missing);
        Assert.Empty(rig.Logins.Requests);
        Assert.Equal(0, rig.Dns.Calls);
        var own = await new SqlRelationalConnectionDetailsReader(PlatformSeed.ConnectionString).FindAsync(owner.TenantId, owner.ConnectionId, ownerRevision, default);
        Assert.Equal(_fixture.Details, own);
    }

    private static ConnectionDetail Pin(ConnectionDetail template, Guid connectionId, Guid revisionId) =>
        new(template.Connection with { ConnectionId = connectionId, ActiveRevisionId = revisionId }, new[] { template.Revisions[0] with { ConnectionId = connectionId, RevisionId = revisionId } });

    /// <summary>R35 end to end: the real integrated source serves a login only when the environment is exactly Development AND the opt-in is set; every other combination is LOGIN_SOURCE_UNAVAILABLE and the provider is never opened.</summary>
    /// <param name="environment">The login source's environment name.</param>
    /// <param name="allow">The opt-in flag.</param>
    /// <param name="works">Whether the call succeeds.</param>
    [LiveTheory]
    [InlineData("Development", true, true)]
    [InlineData("Development", false, false)]
    [InlineData("Production", true, false)]
    [InlineData("Staging", true, false)]
    [InlineData("development", true, false)]
    [InlineData("", true, false)]
    public async Task IntegratedSecurityOnlyInDevelopmentEndToEnd(string environment, bool allow, bool works)
    {
        var source = new IntegratedSecurityLoginSource(new RelationalEnvironment(environment), Options.Create(new RelationalEngineOptions { AllowIntegratedSecurity = allow }), NullLogger<IntegratedSecurityLoginSource>.Instance);
        var rig = Build(source: source);

        var outcome = await rig.Runtime.RunAsync(rig.Engine.Call("get_po", "{\"po\":\"PO-1\"}"), default);

        Assert.Equal(works, outcome.IsOk);
        if (!works)
        {
            Assert.Equal(RelationalErrorCodes.LoginSourceUnavailable, outcome.ErrorCode);
            Assert.True(outcome.Refused);
            Assert.Equal(0, rig.Dns.Calls);
        }
    }

    /// <summary>R32: the connection test returns only a code, warning codes and the elapsed time; the result and the audit record hold no server, user, password or address.</summary>
    [LiveFact]
    public async Task ConnectionTestResultHoldsCodesOnly()
    {
        var reader = Build();
        var writer = Build(login: _fixture.WriterLogin);
        var wrong = Build(login: _fixture.WrongPasswordLogin);

        var readOnly = await new RelationalConnectionTestService(reader.Resolver, reader.Providers, reader.Engine.Recorder).TestAsync(Target(reader.Engine), default);
        var canWrite = await new RelationalConnectionTestService(writer.Resolver, writer.Providers, writer.Engine.Recorder).TestAsync(Target(writer.Engine), default);
        var denied = await new RelationalConnectionTestService(wrong.Resolver, wrong.Providers, wrong.Engine.Recorder).TestAsync(Target(wrong.Engine), default);

        Assert.True(readOnly.IsOk, readOnly.ResultCode);
        Assert.Empty(readOnly.WarningCodes);
        Assert.True(canWrite.IsOk);
        Assert.Contains(WriteRightWarnings.LoginCanWrite, canWrite.WarningCodes);
        Assert.Equal(RelationalErrorCodes.DbLoginFailed, denied.ResultCode);
        Assert.Empty(denied.WarningCodes);
        var everything = JsonSerializer.Serialize(new object[] { readOnly, canWrite, denied }) + JsonSerializer.Serialize(reader.Engine.Recorder.Records) + JsonSerializer.Serialize(wrong.Engine.Recorder.Records);
        foreach (var secret in new[] { "localhost", "SRI", ScratchFixture.ReaderUser, ScratchFixture.WriterUser, _fixture.ReaderPasswordForLeakChecks, "127.0.0.1", LiveSql.ScratchDatabase })
        {
            Assert.DoesNotContain(secret, everything, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal(new[] { "ElapsedMs", "ResultCode", "WarningCodes" }, typeof(ConnectionTestResult).GetProperties().Where(p => p.Name != "IsOk").Select(p => p.Name).OrderBy(n => n).ToArray());
    }

    /// <summary>R44 and the wizard Discover hook: the real discovery service turns real introspection into a metadata-only proposal that the manifest parser accepts as a Draft, with no data marker in it.</summary>
    [LiveFact]
    public async Task DiscoveryProducesAValidDraftProposal()
    {
        var rig = Build();

        var outcome = await new RelationalDiscoveryService(rig.Resolver, rig.Providers, rig.Engine.Recorder).DiscoverAsync(Target(rig.Engine), default);

        Assert.True(outcome.IsOk, outcome.OutcomeCode);
        Assert.True(outcome.ObjectCount >= 6);
        var parsed = RelationalManifestParser.Parse(outcome.Proposal!.ManifestJson, new HashSet<string> { "SqlServer" }, new AllowListStatementValidator());
        Assert.True(parsed.IsValid, string.Join(';', parsed.Errors.Select(e => e.Path + ":" + e.Code)));
        Assert.DoesNotContain("DATA-MARKER", outcome.Proposal.ManifestJson, StringComparison.Ordinal);
        Assert.All(parsed.Manifest!.Operations, o => Assert.Equal("readTable", o.Kind));
        Assert.Equal(RelationalAuditActions.IntrospectionCompleted, rig.Engine.Recorder.Records.Last().Action);
    }

    /// <summary>R13 and R26 together: a read-table call runs through the real engine against declared columns, and the model's arguments cannot name a connection (an undeclared key is refused before anything is opened).</summary>
    [LiveFact]
    public async Task ReadTableRunsAndArgumentsCannotChooseTheConnection()
    {
        var rig = Build();

        var ok = await rig.Runtime.RunAsync(rig.Engine.Call("read_pos", "{\"limit\":2}"), default);
        var hostile = await rig.Runtime.RunAsync(rig.Engine.Call("read_pos", "{\"connectionId\":\"" + Guid.NewGuid() + "\",\"tenantId\":\"" + Guid.NewGuid() + "\",\"server\":\"evil\"}"), default);

        Assert.True(ok.IsOk, ok.ErrorCode);
        using var document = JsonDocument.Parse(ok.ResultJson!);
        Assert.Equal(2, document.RootElement.GetProperty("rowCount").GetInt32());
        Assert.True(document.RootElement.GetProperty("truncated").GetBoolean());
        Assert.Equal("[redacted]", document.RootElement.GetProperty("records")[0].GetProperty("Amount").GetString());
        Assert.False(hostile.IsOk);
        Assert.True(hostile.Refused);
        Assert.Single(rig.Logins.Requests);
    }

    /// <summary>R10 and R21 through the runtime: an unreachable but allowed port is DB_UNREACHABLE (a stable code, no address or text), a described schema answers declared objects only.</summary>
    [LiveFact]
    public async Task UnreachablePortAndDescribeThroughTheRuntime()
    {
        var rig = Build();
        var describe = await rig.Runtime.RunAsync(rig.Engine.Call("describe", "{}"), default);

        Assert.True(describe.IsOk, describe.ErrorCode);
        using var document = JsonDocument.Parse(describe.ResultJson!);
        var record = document.RootElement.GetProperty("records")[0];
        Assert.Equal("PurchaseOrders", record.GetProperty("name").GetString());
        Assert.True(record.GetProperty("found").GetBoolean());
        Assert.Equal(5, record.GetProperty("columns").GetArrayLength());
        Assert.DoesNotContain("Secrets", describe.ResultJson!, StringComparison.Ordinal);

        var policy = new DatabaseTargetPolicy(new RelationalEngineOptions { AllowedServers = new List<string> { "127.0.0.1" }, AllowedPorts = new List<int> { 59999 } }, "Development");
        using var login = _fixture.ReaderLogin();
        var details = new ConnectionDetails("127.0.0.1", 59999, "d", EncryptMode.Optional, true, true);

        var outcome = await ScratchFixture.NewProvider().TestConnectionAsync(_fixture.Context(login, details: details, policy: policy), default);

        Assert.Equal(RelationalErrorCodes.DbUnreachable, outcome.ResultCode);
    }

    private static RelationalJobTarget Target(EngineRig engine) => new(engine.TenantA, engine.ConnectionId, engine.RevisionId, Guid.NewGuid(), Guid.NewGuid());
}
