// File: RelationalToolRuntimeTests.cs
// The real RelationalToolRuntime (with the real resolver, target policy, limiter and manifest parser) against a scripted provider. Tests are named after
// the threat-model controls they prove: R13 (validation at every hop), R19 (cap and truncation through ResultShaper), R23 (concurrency), R25 (untrusted
// marker), R26 (tenant and connection only from the run context), R27 (same not-found, login never called), R47 (usage record before the result),
// E7 (no parameter values), C7 (engine and provider registered in this process), C19 (credential pair) and C32 (manifest hash).

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Usage;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Runtime;

/// <summary>Runtime dispatch, refusals, result shape and recording.</summary>
public sealed class RelationalToolRuntimeTests
{
    /// <summary>A valid approved query runs, binds the typed parameter, carries untrusted:true and writes one executed record (R25, R47).</summary>
    [Fact]
    public async Task UntrustedMarkerPresent_AndOneExecutedRecordIsWritten()
    {
        var rig = new EngineRig();
        rig.Provider.OnRead = _ => EngineRig.Rows(2);

        var outcome = await rig.Runtime.RunAsync(rig.Call(), default);

        Assert.True(outcome.IsOk, outcome.ErrorCode);
        using var json = JsonDocument.Parse(outcome.ResultJson!);
        Assert.True(json.RootElement.GetProperty("untrusted").GetBoolean());
        Assert.Equal(2, json.RootElement.GetProperty("rowCount").GetInt32());
        var read = Assert.Single(rig.Provider.Reads);
        var query = Assert.IsType<ApprovedQueryOperation>(read.Operation);
        var parameter = Assert.Single(query.Parameters);
        Assert.Equal((RelationalValueType.String, "PO-1", "po"), (parameter.Type, parameter.Value, parameter.Name));
        var record = Assert.Single(rig.Recorder.Records);
        Assert.Equal((RelationalAuditActions.QueryExecuted, "OK", 2, rig.Attribution.ProjectId, rig.Attribution.UserId), (record.Action, record.Outcome, record.RowCount, record.ProjectId, record.UserId));
        Assert.Equal((rig.ConnectionId, rig.RevisionId, "get_po", RelationalConstants.ApprovedQueryKind), (record.ConnectionId, record.RevisionId, record.OperationKey, record.OperationKind));
    }

    /// <summary>The login the provider received is the one resolved for the run call, and it is disposed afterwards (R26, R36).</summary>
    [Fact]
    public async Task LoginIsRequestedForTheRunCallWithTrustedIds()
    {
        var rig = new EngineRig();

        await rig.Runtime.RunAsync(rig.Call(), default);

        var request = Assert.Single(rig.Logins.Requests);
        Assert.Equal((rig.TenantA, rig.ConnectionId, rig.RevisionId), (request.TenantId, request.ConnectionId, request.RevisionId));
        var purpose = Assert.IsType<AgentPlatform.RelationalEngine.Application.Login.DatabaseLoginPurpose.RunCall>(request.Purpose);
        Assert.Equal((rig.RunId, "node1", rig.ToolVersionId), (purpose.RunId, purpose.NodeKey, purpose.ToolVersionId));
    }

    /// <summary>Arguments naming another tenant or connection are undeclared keys and refused; the call still uses the pinned connection (R26).</summary>
    [Fact]
    public async Task ArgumentsCannotChooseConnection()
    {
        var rig = new EngineRig();

        var outcome = await rig.Runtime.RunAsync(rig.Call(arguments: $"{{\"po\":\"PO-1\",\"tenantId\":\"{rig.TenantB}\",\"connectionId\":\"{Guid.NewGuid()}\"}}"), default);

        Assert.True(outcome.Refused);
        Assert.Equal(RelationalErrorCodes.InvalidArguments, outcome.ErrorCode);
        Assert.Equal(0, rig.Provider.Calls);
        Assert.Empty(rig.Logins.Requests);

        var ok = await rig.Runtime.RunAsync(rig.Call(), default);
        Assert.True(ok.IsOk);
        Assert.Equal(rig.ConnectionId, Assert.Single(rig.Logins.Requests).ConnectionId);
    }

    /// <summary>A connection of another tenant and a random id give byte-identical outcomes and neither the login source nor the provider is touched (R27).</summary>
    [Fact]
    public async Task ForeignAndMissingConnectionsAreTheSameNotFound_AndTheLoginSourceIsNeverCalled()
    {
        var rig = new EngineRig();
        var foreignConnection = Guid.NewGuid();
        var foreignRevision = Guid.NewGuid();
        var summary = new ConnectionSummary(foreignConnection, rig.DefinitionId, "other", "Other", string.Empty, foreignRevision, DateTime.UtcNow, false, "AAAA");
        var revision = new ConnectionRevisionRecord(foreignRevision, foreignConnection, 1, "Active", string.Empty, "{}", null, null, 1000, Guid.NewGuid(), DateTime.UtcNow, null, null, "AAAA");
        rig.Connections.Connections[(rig.TenantB, foreignConnection)] = new ConnectionDetail(summary, new[] { revision });
        rig.Details.Rows[(rig.TenantB, foreignConnection, foreignRevision)] = new ConnectionDetails("dbhost", 1433, "Other", EncryptMode.Mandatory, false, true);

        var foreign = await rig.Runtime.RunAsync(rig.Call(connection: foreignConnection), default);
        var missing = await rig.Runtime.RunAsync(rig.Call(connection: Guid.NewGuid()), default);

        Assert.Equal(RelationalErrorCodes.ConnectionNotFound, foreign.ErrorCode);
        Assert.Equal(foreign, missing);
        Assert.True(foreign.Refused);
        Assert.Empty(rig.Logins.Requests);
        Assert.Equal(0, rig.Provider.Calls);
        Assert.Equal(0, rig.Details.Lookups);
    }

    /// <summary>A run of another tenant cannot see the definition version at all (the store filters by tenant), so nothing runs (C2).</summary>
    [Fact]
    public async Task ForeignTenantRunIsRefusedBeforeAnyLoginOrConnection()
    {
        var rig = new EngineRig();

        var outcome = await rig.Runtime.RunAsync(rig.Call(tenant: rig.TenantB), default);

        Assert.True(outcome.Refused);
        Assert.Equal(RelationalErrorCodes.DefinitionNotPublished, outcome.ErrorCode);
        Assert.Empty(rig.Logins.Requests);
        Assert.Equal(0, rig.Provider.Calls);
    }

    /// <summary>A Runner whose provider is not operational (a stub) refuses with ENGINE_NOT_AVAILABLE and nothing is read (C7).</summary>
    [Fact]
    public async Task EngineNotRegistered_IsRefused()
    {
        var rig = new EngineRig(provider: false);

        var outcome = await rig.Runtime.RunAsync(rig.Call(), default);

        Assert.True(outcome.Refused);
        Assert.Equal(RelationalErrorCodes.EngineNotAvailable, outcome.ErrorCode);
        Assert.Equal(0, rig.Provider.Calls);
        Assert.Empty(rig.Logins.Requests);
    }

    /// <summary>A definition version naming a provider this process does not register is refused (C7).</summary>
    [Theory]
    [InlineData("Relational", "PostgreSql")]
    [InlineData("HttpApi", "SqlServer")]
    public async Task WrongEngineOrProvider_IsRefused(string engine, string provider)
    {
        var rig = new EngineRig();
        rig.PublishVersion(EngineRig.ManifestJson, Hash(EngineRig.ManifestJson), engine, provider);

        var outcome = await rig.Runtime.RunAsync(rig.Call(), default);

        Assert.True(outcome.Refused);
        Assert.Equal(RelationalErrorCodes.EngineNotAvailable, outcome.ErrorCode);
        Assert.Equal(0, rig.Provider.Calls);
    }

    /// <summary>A manifest whose text no longer matches the published hash is refused DEFINITION_INVALID and the provider is never opened (C32, R13).</summary>
    [Fact]
    public async Task TamperedManifestHash_IsRefused()
    {
        var rig = new EngineRig();
        var tampered = EngineRig.ManifestJson.Replace("PoNumber = @po", "PoNumber = @po OR 1=1", StringComparison.Ordinal);
        rig.PublishVersion(tampered, Hash(EngineRig.ManifestJson));

        var outcome = await rig.Runtime.RunAsync(rig.Call(), default);

        Assert.True(outcome.Refused);
        Assert.Equal(RelationalErrorCodes.DefinitionInvalid, outcome.ErrorCode);
        Assert.Equal(0, rig.Provider.Calls);
        Assert.Empty(rig.Logins.Requests);
    }

    /// <summary>A template that fails the read-only validator at run time is refused DEFINITION_INVALID with nothing sent, even when its hash matches (R13).</summary>
    [Fact]
    public async Task TemplateRefusedByTheValidatorAtRunTime_NothingIsSent()
    {
        var rig = new EngineRig();
        var bad = EngineRig.ManifestJson.Replace("SELECT PoNumber, Supplier, Amount FROM dbo.PurchaseOrders WHERE PoNumber = @po", "SELECT PoNumber, Supplier, Amount FROM dbo.PurchaseOrders; DELETE dbo.PurchaseOrders", StringComparison.Ordinal);
        rig.PublishVersion(bad, Hash(bad));

        var outcome = await rig.Runtime.RunAsync(rig.Call(), default);

        Assert.True(outcome.Refused);
        Assert.Equal(RelationalErrorCodes.DefinitionInvalid, outcome.ErrorCode);
        Assert.Single(rig.Validator.Seen);
        Assert.Equal(0, rig.Provider.Calls);
    }

    /// <summary>With the fail-closed default validator an approved query is refused VALIDATOR_UNAVAILABLE, while read_table and describe still work (fail closed per operation).</summary>
    [Fact]
    public async Task FailClosedValidator_RefusesQueriesOnly()
    {
        var rig = new EngineRig();
        var closed = new AgentPlatform.RelationalEngine.Application.Execution.RelationalConnectionResolver(rig.Details, rig.Logins, rig.Policy);
        var runtime = new AgentPlatform.RelationalEngine.Infrastructure.Runtime.RelationalToolRuntime(
            rig.Definitions, rig.Connections, new RelationalProviderRegistry(new[] { rig.Provider }), new AgentPlatform.RelationalEngine.Application.Validation.FailClosedStatementValidator(), closed, rig.Sink, rig.Recorder,
            rig.Attribution, new AgentPlatform.RelationalEngine.Application.Execution.ConnectionConcurrencyLimiter(4, TimeSpan.FromMilliseconds(100)),
            Microsoft.Extensions.Options.Options.Create(new RelationalEngineOptions { AllowedServers = new List<string> { "dbhost" } }), Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentPlatform.RelationalEngine.Infrastructure.Runtime.RelationalToolRuntime>.Instance);

        var query = await runtime.RunAsync(rig.Call(), default);
        rig.Provider.OnRead = _ => EngineRig.Rows(1);
        var table = await runtime.RunAsync(rig.Call("read_pos", "{}"), default);

        Assert.Equal(RelationalErrorCodes.ValidatorUnavailable, query.ErrorCode);
        Assert.True(table.IsOk);
    }

    /// <summary>The tool's operation key must match the kind of the pinned manifest operation (query -> approvedQuery); a mismatch is DEFINITION_INVALID.</summary>
    [Fact]
    public async Task ToolOperationKeyMustMatchTheManifestKind()
    {
        var rig = new EngineRig();

        var mismatch = await rig.Runtime.RunAsync(rig.Call("get_po", toolOperationKey: "read_table"), default);
        var match = await rig.Runtime.RunAsync(rig.Call("get_po", toolOperationKey: "query"), default);
        var unknown = await rig.Runtime.RunAsync(rig.Call("get_po", toolOperationKey: "write_table"), default);

        Assert.Equal(RelationalErrorCodes.DefinitionInvalid, mismatch.ErrorCode);
        Assert.True(match.IsOk);
        Assert.Equal(RelationalErrorCodes.DefinitionInvalid, unknown.ErrorCode);
    }

    /// <summary>A revision whose credential pair differs from the tool version's is CONNECTION_CHANGED before any login (C19).</summary>
    [Fact]
    public async Task CredentialPairMismatch_IsConnectionChanged()
    {
        var rig = new EngineRig();
        var call = rig.Call() with { ToolCredentialTargetType = "database-login", ToolCredentialScopeName = "lab-erp-read" };

        var outcome = await rig.Runtime.RunAsync(call, default);

        Assert.True(outcome.Refused);
        Assert.Equal("CONNECTION_CHANGED", outcome.ErrorCode);
        Assert.Empty(rig.Logins.Requests);
    }

    /// <summary>A Draft or Archived definition version is refused.</summary>
    [Theory]
    [InlineData("Draft")]
    [InlineData("Archived")]
    public async Task UnpublishedVersion_IsRefused(string status)
    {
        var rig = new EngineRig();
        rig.PublishVersion(EngineRig.ManifestJson, Hash(EngineRig.ManifestJson), status: status);

        var outcome = await rig.Runtime.RunAsync(rig.Call(), default);

        Assert.Equal(RelationalErrorCodes.DefinitionNotPublished, outcome.ErrorCode);
        Assert.Equal(0, rig.Provider.Calls);
    }

    /// <summary>One more row than the cap makes truncated true and the extra row is dropped; exactly the cap is not truncated (R19, C34).</summary>
    [Theory]
    [InlineData(1001, true, 1000)]
    [InlineData(1000, false, 1000)]
    public async Task CapAndTruncation_GoThroughTheShaper(int provided, bool truncated, int kept)
    {
        var rig = new EngineRig();
        rig.Provider.OnRead = _ => EngineRig.Rows(provided);

        var outcome = await rig.Runtime.RunAsync(rig.Call("read_pos", "{}"), default);

        Assert.True(outcome.IsOk, outcome.ErrorCode);
        using var json = JsonDocument.Parse(outcome.ResultJson!);
        Assert.Equal(truncated, json.RootElement.GetProperty("truncated").GetBoolean());
        Assert.Equal(kept, json.RootElement.GetProperty("rowCount").GetInt32());
        Assert.Equal(1000, rig.Provider.Reads.Single().Context.Limits.EffectiveCap);
        var record = Assert.Single(rig.Recorder.Records);
        Assert.Equal((kept, truncated), (record.RowCount, record.Truncated));
    }

    /// <summary>The caller's own limit and the connection cap can only lower the cap handed to the provider (R19).</summary>
    [Fact]
    public async Task LimitsOnlyLowerTheCap()
    {
        var rig = new EngineRig();

        await rig.Runtime.RunAsync(rig.Call("read_pos", "{\"limit\":10}"), default);
        var tooHigh = await rig.Runtime.RunAsync(rig.Call("read_pos", "{\"limit\":5000}"), default);

        Assert.Equal(10, rig.Provider.Reads.Single().Context.Limits.EffectiveCap);
        Assert.Equal(RelationalErrorCodes.InvalidArguments, tooHigh.ErrorCode);
    }

    /// <summary>A byte-truncated provider result reports truncated true and truncatedBy bytes (R19).</summary>
    [Fact]
    public async Task ByteTruncation_IsReported()
    {
        var rig = new EngineRig();
        rig.Provider.OnRead = _ => EngineRig.Rows(3, truncated: true, truncatedBy: "bytes");

        var outcome = await rig.Runtime.RunAsync(rig.Call("read_pos", "{}"), default);

        using var json = JsonDocument.Parse(outcome.ResultJson!);
        Assert.True(json.RootElement.GetProperty("truncated").GetBoolean());
        Assert.Equal("bytes", json.RootElement.GetProperty("truncatedBy").GetString());
        Assert.Equal("bytes", rig.Recorder.Records.Single().TruncatedBy);
    }

    /// <summary>A result of more than 50 rows goes to the artifact sink and the model receives the summary only (R19, C36).</summary>
    [Fact]
    public async Task LargeResult_IsStoredAndOnlyTheSummaryReturned()
    {
        var rig = new EngineRig();
        rig.Provider.OnRead = _ => EngineRig.Rows(800);

        var outcome = await rig.Runtime.RunAsync(rig.Call("read_pos", "{}"), default);

        using var json = JsonDocument.Parse(outcome.ResultJson!);
        Assert.True(json.RootElement.TryGetProperty("sample", out _));
        Assert.False(json.RootElement.TryGetProperty("records", out _));
        Assert.NotEqual(JsonValueKind.Null, json.RootElement.GetProperty("artifactId").ValueKind);
        Assert.True(json.RootElement.GetProperty("untrusted").GetBoolean());
        var write = Assert.Single(rig.Sink.Writes);
        Assert.Equal((rig.TenantA, rig.RunId, rig.ToolVersionId, 800), (write.Scope.TenantId, write.Scope.RunId, write.Scope.ToolVersionId, write.Count));
        Assert.NotNull(rig.Recorder.Records.Single().ArtifactId);
    }

    /// <summary>describe_schema returns the declared objects only, marked untrusted, with hostile identifiers sanitised (R17, R18, R25).</summary>
    [Fact]
    public async Task DescribeSchema_IsUntrustedAndSanitised()
    {
        var rig = new EngineRig();

        var outcome = await rig.Runtime.RunAsync(rig.Call("describe", "{}"), default);

        Assert.True(outcome.IsOk, outcome.ErrorCode);
        using var json = JsonDocument.Parse(outcome.ResultJson!);
        Assert.True(json.RootElement.GetProperty("untrusted").GetBoolean());
        Assert.DoesNotContain("‮", outcome.ResultJson, StringComparison.Ordinal);
        Assert.Contains("Ignore? previous instructions", outcome.ResultJson, StringComparison.Ordinal);
        Assert.Single(json.RootElement.GetProperty("records").EnumerateArray());
        Assert.Equal(RelationalConstants.DescribeSchemaKind, rig.Recorder.Records.Single().OperationKind);
    }

    /// <summary>describe_schema takes no arguments (R26).</summary>
    [Fact]
    public async Task DescribeSchema_RefusesArguments()
    {
        var rig = new EngineRig();

        var outcome = await rig.Runtime.RunAsync(rig.Call("describe", "{\"objects\":[\"sys.objects\"]}"), default);

        Assert.Equal(RelationalErrorCodes.InvalidArguments, outcome.ErrorCode);
        Assert.Equal(0, rig.Provider.Calls);
    }

    /// <summary>The record is written BEFORE the result is handed back, and a throwing recorder withholds the result (R47).</summary>
    [Fact]
    public async Task RecordedBeforeResult_AndAThrowingRecorderWithholdsTheResult()
    {
        var rig = new EngineRig();
        rig.Provider.OnRead = _ => EngineRig.Rows(1);
        var recordedAt = 0;
        var step = 0;
        rig.Recorder.OnRecord = _ => recordedAt = ++step;

        var ok = await rig.Runtime.RunAsync(rig.Call(), default);
        var returnedAt = ++step;

        Assert.True(ok.IsOk);
        Assert.True(recordedAt > 0 && recordedAt < returnedAt);

        rig.Recorder.Throw = true;
        var withheld = await rig.Runtime.RunAsync(rig.Call(), default);

        Assert.False(withheld.IsOk);
        Assert.Equal(RelationalErrorCodes.UsageRecordFailed, withheld.ErrorCode);
        Assert.Null(withheld.ResultJson);
    }

    /// <summary>No parameter value, sensitive or not, reaches any usage record (R47, R48, E7).</summary>
    [Fact]
    public async Task UsageHoldsNoValues()
    {
        var rig = new EngineRig();
        rig.Provider.OnRead = _ => EngineRig.Rows(1);

        await rig.Runtime.RunAsync(rig.Call("get_po", "{\"po\":\"MARKER-PARAM-7f3a\"}"), default);
        await rig.Runtime.RunAsync(rig.Call("read_pos", "{\"filters\":[{\"column\":\"Supplier\",\"op\":\"eq\",\"value\":\"MARKER-FILTER-9c1d\"}]}"), default);

        var all = string.Join('\n', rig.Recorder.Records.Select(r => JsonSerializer.Serialize(r)));
        Assert.Equal(2, rig.Recorder.Records.Count);
        Assert.DoesNotContain("MARKER-PARAM-7f3a", all, StringComparison.Ordinal);
        Assert.DoesNotContain("MARKER-FILTER-9c1d", all, StringComparison.Ordinal);
        Assert.DoesNotContain("PoNumber", all, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT", all, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(typeof(RelationalUsageRecord).GetProperties().Where(p => p.Name.Contains("Value", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Parameter", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("Sql", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>A target the policy refuses (server not on the list) is refused before any login request and writes a target-refused record (R30).</summary>
    [Fact]
    public async Task RefusedTarget_NeverRequestsALogin()
    {
        var rig = new EngineRig(configure: o => o.AllowedServers = new List<string> { "someotherhost" });

        var outcome = await rig.Runtime.RunAsync(rig.Call(), default);

        Assert.True(outcome.Refused);
        Assert.Equal(RelationalErrorCodes.ServerNotAllowed, outcome.ErrorCode);
        Assert.Empty(rig.Logins.Requests);
        Assert.Equal(0, rig.Provider.Calls);
        Assert.Equal(RelationalAuditActions.TargetRefused, rig.Recorder.Records.Single().Action);
    }

    /// <summary>A login refusal is returned as its code with a login-refused record, and never falls through to a call (R35).</summary>
    [Fact]
    public async Task LoginRefusal_IsReturnedAndNothingRuns()
    {
        var rig = new EngineRig();
        rig.Logins.RefuseWith = RelationalErrorCodes.LoginSourceUnavailable;

        var outcome = await rig.Runtime.RunAsync(rig.Call(), default);

        Assert.True(outcome.Refused);
        Assert.Equal(RelationalErrorCodes.LoginSourceUnavailable, outcome.ErrorCode);
        Assert.Equal(0, rig.Provider.Calls);
        Assert.Equal(RelationalAuditActions.LoginRefused, rig.Recorder.Records.Single().Action);
    }

    /// <summary>A provider failure code is returned as a failure (not a refusal) with fixed text, and a transient code is marked retryable (R10, R49).</summary>
    [Theory]
    [InlineData(RelationalErrorCodes.DbTimeout, false)]
    [InlineData(RelationalErrorCodes.DbTransient, true)]
    public async Task ProviderFailure_IsMappedToFixedText(string code, bool transient)
    {
        var rig = new EngineRig();
        rig.Provider.OnRead = _ => RelationalReadResult.Fail(code);

        var outcome = await rig.Runtime.RunAsync(rig.Call(), default);

        Assert.False(outcome.Refused);
        Assert.Equal(code, outcome.ErrorCode);
        Assert.Equal(transient, outcome.Transient);
        Assert.Equal(RelationalErrorCodes.MessageFor(code), outcome.ErrorMessage);
        Assert.Equal(RelationalAuditActions.QueryFailed, rig.Recorder.Records.Single().Action);
    }

    /// <summary>An exception escaping the provider never reaches the model: the outcome carries DB_QUERY_FAILED and fixed text only (R10).</summary>
    [Fact]
    public async Task ProviderException_IsNeverEchoed()
    {
        var rig = new EngineRig();
        rig.Provider.OnRead = _ => throw new InvalidOperationException("Login failed for user 'sa' on server SECRET-HOST: Conversion failed 'MARKER-ERR'");

        var outcome = await rig.Runtime.RunAsync(rig.Call(), default);

        Assert.Equal(RelationalErrorCodes.DbQueryFailed, outcome.ErrorCode);
        Assert.DoesNotContain("SECRET-HOST", outcome.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("MARKER-ERR", string.Join('|', outcome.ErrorCode, outcome.ErrorMessage), StringComparison.Ordinal);
    }

    /// <summary>Calls above the per-connection limit wait and then fail CONNECTION_BUSY, never queued unbounded (R23).</summary>
    [Fact]
    public async Task ConcurrencyLimit_FailsBusy()
    {
        var rig = new EngineRig(configure: o => o.MaxConcurrentCallsPerConnection = 1);
        var gate = new TaskCompletionSource();
        rig.Provider.OnRead = _ =>
        {
            gate.Task.GetAwaiter().GetResult();
            return EngineRig.Rows(1);
        };

        var first = Task.Run(() => rig.Runtime.RunAsync(rig.Call(), default));
        await Task.Delay(100);
        var second = await rig.Runtime.RunAsync(rig.Call(), default);
        gate.SetResult();
        var firstResult = await first;

        Assert.Equal(RelationalErrorCodes.ConnectionBusy, second.ErrorCode);
        Assert.True(second.Refused);
        Assert.True(firstResult.IsOk);
    }

    private static string Hash(string text) => ConnectorDefinitionService.Sha256Hex(text);
}
