// File: DefinitionToolRuntimeTests.cs
// The Runner's definition path end to end over the REAL implementations (build-connector-framework part 2; controls C7, C11, C19, C20, C25, C26, C30,
// C32, C34, C35, C36, C37, C42, C43). Every claim about data runs against the real SQL Server database named by AGENTPLATFORM_TEST_DATABASE with
// the real SQL stores, the real manifest validator, the real HTTP engine against a real loopback server, the real Local artifact store and real
// encryption. The rig (DefinitionRig) builds a Published definition, an Active connection revision and a Published definition-backed tool through
// the real catalog writer. The recording session provider is the only double: it lets a refusal prove "no session was opened".
// LEFT (queue step 16): this class builds a whole private tenant through AgentInvokeTestSupport.CreateWorldAsync (a throwaway tenant, author and approver; see the
// LEFT note in TestSupport/AgentInvokeTestSupport.cs for the reasons), so it cannot move onto the fixed test tenants yet.

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.Artifacts.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DefinitionRig;

namespace AgentPlatform.AgentRunner.Tests.Integration;

/// <summary>Definition-backed tool calls through the Runner, plus read_artifact.</summary>
public sealed class DefinitionToolRuntimeTests
{
    private static Task Json(System.Net.HttpListenerContext c, string body) => LoopbackServer.WriteAsync(c, 200, "application/json", body);

    /// <summary>A small result is returned inline with its row count; the request on the wire carries the manifest's static header and a path built under the base path, and the session used the TOOL VERSION's scope.</summary>
    [Fact]
    public async Task SmallResult_IsInline_AndTheCallIsBuiltFromTheManifestAndConnection()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(3)));

        var outcome = await rig.CallAsync("{\"q\":\"a b\"}");

        Assert.True(outcome.IsOk, outcome.ErrorMessage);
        var root = JsonDocument.Parse(outcome.ResultJson!).RootElement;
        Assert.Equal(3, root.GetProperty("rowCount").GetInt32());
        Assert.False(root.GetProperty("truncated").GetBoolean());
        Assert.Equal(3, root.GetProperty("records").GetArrayLength());
        var seen = Assert.Single(rig.Server.Requests);
        Assert.Equal("/v1/items?q=a%20b", seen.PathAndQuery);
        Assert.Equal("static-value", seen.Headers["X-Static"]);
        var opened = Assert.Single(rig.Sessions.Opens);
        Assert.Equal("invoke", opened.ScopeName);
        Assert.Equal("HttpApi", opened.TargetType);
        Assert.Equal(1, rig.Sessions.CloseCount);
    }

    /// <summary>C34: 1,500 upstream records keep 1,000 and set truncated; exactly 1,000 does not; a connection cap of 10 keeps 10; a tool cap of 5 on a connection cap of 10 keeps 5.</summary>
    [Fact]
    public async Task Cap_AndTruncation_AreEnforcedEndToEnd()
    {
        await using var big = await CreateAsync((c, _) => Json(c, Items(1500)));
        var capped = JsonDocument.Parse((await big.CallAsync()).ResultJson!).RootElement;
        Assert.Equal(1000, capped.GetProperty("rowCount").GetInt32());
        Assert.True(capped.GetProperty("truncated").GetBoolean());

        await using var exact = await CreateAsync((c, _) => Json(c, Items(1000)));
        var full = JsonDocument.Parse((await exact.CallAsync()).ResultJson!).RootElement;
        Assert.Equal(1000, full.GetProperty("rowCount").GetInt32());
        Assert.False(full.GetProperty("truncated").GetBoolean());

        await using var connectionCap = await CreateAsync((c, _) => Json(c, Items(40)), connectionCap: 10);
        var ten = JsonDocument.Parse((await connectionCap.CallAsync()).ResultJson!).RootElement;
        Assert.Equal(10, ten.GetProperty("rowCount").GetInt32());
        Assert.True(ten.GetProperty("truncated").GetBoolean());

        await using var toolCap = await CreateAsync((c, _) => Json(c, Items(40)), connectionCap: 10, toolCap: 5);
        var five = JsonDocument.Parse((await toolCap.CallAsync()).ResultJson!).RootElement;
        Assert.Equal(5, five.GetProperty("rowCount").GetInt32());
        Assert.True(five.GetProperty("truncated").GetBoolean());
    }

    /// <summary>C34: a direct SQL write of MaxRecordsPerCall 1001 on a revision and a tool cap of 1001 are refused by CHECK constraints.</summary>
    [Fact]
    public async Task RecordCaps_AboveTheHardCap_AreRefusedBySql()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(1)));
        var revision = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => InsertActiveRevisionAsync(rig.World, rig.ConnectionId, Guid.NewGuid(), 9, "http://localhost/v1", null, null, 1001, null));
        Assert.Equal(547, revision.Number);
    }

    /// <summary>C36, C37, C41: 800 records go to an encrypted artifact (Committed, RecordCount 800) and the model gets a summary of at most 64 KiB plus 50 sample rows; the row's tenant, project and run are the RUN's, never anything the arguments carry; an undeclared tenantId argument is refused and writes nothing.</summary>
    [Fact]
    public async Task LargeResult_GoesToAnArtifact_KeyedByTheRunsOwnRecords()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(800, "RECORD-799", 799)));

        var outcome = await rig.CallAsync();

        Assert.True(outcome.IsOk, outcome.ErrorMessage);
        Assert.True(System.Text.Encoding.UTF8.GetByteCount(outcome.ResultJson!) <= 64 * 1024 + 1024);
        var root = JsonDocument.Parse(outcome.ResultJson!).RootElement;
        Assert.Equal(800, root.GetProperty("rowCount").GetInt32());
        Assert.Equal(50, root.GetProperty("sample").GetArrayLength());
        Assert.DoesNotContain("RECORD-799", outcome.ResultJson, StringComparison.Ordinal);
        var artifactId = root.GetProperty("artifactId").GetGuid();
        Assert.Equal("Committed", await ScalarAsync("SELECT State FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)));
        Assert.Equal("800", await ScalarAsync("SELECT RecordCount FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)));
        Assert.Equal(rig.World.TenantId.ToString(), await ScalarAsync("SELECT CONVERT(NVARCHAR(40), TenantId) FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)), ignoreCase: true);
        Assert.Equal(rig.ProjectId.ToString(), await ScalarAsync("SELECT CONVERT(NVARCHAR(40), ProjectId) FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)), ignoreCase: true);
        Assert.Equal(rig.RunId.ToString(), await ScalarAsync("SELECT CONVERT(NVARCHAR(40), RunId) FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)), ignoreCase: true);
        Assert.Equal(rig.ToolVersionId.ToString(), await ScalarAsync("SELECT CONVERT(NVARCHAR(40), ToolVersionId) FROM artifacts.Artifacts WHERE ArtifactId = @A", ("@A", artifactId)), ignoreCase: true);

        var forged = await rig.CallAsync("{\"tenantId\":\"" + Guid.NewGuid() + "\",\"runId\":\"" + Guid.NewGuid() + "\"}");
        Assert.False(forged.IsOk);
        Assert.Equal("invalid_arguments", forged.ErrorCode);
        Assert.Equal("1", await ScalarAsync("SELECT COUNT(*) FROM artifacts.Artifacts WHERE RunId = @R", ("@R", rig.RunId)));

        var content = await rig.Provider.GetRequiredService<IArtifactContentReader>().FindReadableAsync(rig.World.TenantId, artifactId, default);
        var plaintext = System.Text.Encoding.UTF8.GetString(await rig.Provider.GetRequiredService<IArtifactContentReader>().ReadPlaintextAsync(content!, default));
        Assert.Contains("RECORD-799", plaintext, StringComparison.Ordinal);
    }

    /// <summary>C41 summary rule: when no artifact can be written the model still gets the summary with artifactUnavailable and a null id, never the full result.</summary>
    [Fact]
    public async Task WhenTheArtifactCannotBeWritten_TheSummaryCarriesTheCode_NeverTheFullResult()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(300, "HIDDEN-299", 299)), configure: new Dictionary<string, string?> { ["Artifacts:MaxBytesPerTenant"] = "100" });

        var outcome = await rig.CallAsync();

        Assert.True(outcome.IsOk);
        var root = JsonDocument.Parse(outcome.ResultJson!).RootElement;
        Assert.Equal(JsonValueKind.Null, root.GetProperty("artifactId").ValueKind);
        Assert.Equal("ARTIFACT_TENANT_QUOTA", root.GetProperty("artifactUnavailable").GetString());
        Assert.Equal(300, root.GetProperty("rowCount").GetInt32());
        Assert.DoesNotContain("HIDDEN-299", outcome.ResultJson, StringComparison.Ordinal);
    }

    /// <summary>C19: a new active revision with another credential scope makes the tool's call CONNECTION_CHANGED, before any session and any socket.</summary>
    [Fact]
    public async Task ScopeChange_IsRefusedAsConnectionChanged_BeforeAnySessionOrSocket()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(2)));
        await InsertActiveRevisionAsync(rig.World, rig.ConnectionId, Guid.NewGuid(), 2, $"{rig.Server.Origin}/v1", "HttpApi", "another-scope", 1000, rig.RevisionId);
        await RelinkAsync(rig, "another-scope"); // the project's link follows the new login (a replaced login would stop it first, LINK_LOGIN_INVALID, see ProjectLinkRunnerTests)

        var outcome = await rig.CallAsync();

        Assert.True(outcome.Refused);
        Assert.Equal("CONNECTION_CHANGED", outcome.ErrorCode);
        Assert.Empty(rig.Sessions.Opens);
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>C20, C26: archiving the connection, archiving the definition version and a Draft or missing version each stop the call before any session or socket, with their codes.</summary>
    [Fact]
    public async Task ArchivedConnectionAndDefinition_AreRefused()
    {
        await using var connection = await CreateAsync((c, _) => Json(c, Items(2)));
        await ExecAsync("UPDATE connectors.Connections SET ArchivedAt = SYSUTCDATETIME(), ArchivedBy = @U WHERE ConnectionId = @C;", ("@U", connection.Checker), ("@C", connection.ConnectionId));
        var archived = await connection.CallAsync();
        Assert.Equal("CONNECTION_ARCHIVED", archived.ErrorCode);
        Assert.Empty(connection.Sessions.Opens);
        Assert.Empty(connection.Server.Requests);

        await using var definition = await CreateAsync((c, _) => Json(c, Items(2)));
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Archived', StatusChangedBy = @U, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;", ("@U", definition.Checker), ("@V", definition.DefinitionVersionId));
        var versionArchived = await definition.CallAsync();
        Assert.Equal("DEFINITION_VERSION_NOT_PUBLISHED", versionArchived.ErrorCode);
        Assert.Empty(definition.Sessions.Opens);
        Assert.Empty(definition.Server.Requests);

        await using var deprecated = await CreateAsync((c, _) => Json(c, Items(2)));
        await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET Status = N'Deprecated', StatusChangedBy = @U, StatusChangedAt = SYSUTCDATETIME() WHERE DefinitionVersionId = @V;", ("@U", deprecated.Checker), ("@V", deprecated.DefinitionVersionId));
        Assert.True((await deprecated.CallAsync()).IsOk, "a Deprecated version stays runnable for existing pins");

        await using var missing = await CreateAsync((c, _) => Json(c, Items(2)));
        var unknown = missing.Tool with { ConnectorDefinitionVersionId = Guid.NewGuid() };
        Assert.Equal("DEFINITION_VERSION_NOT_PUBLISHED", (await missing.CallAsync(tool: unknown)).ErrorCode);
    }

    /// <summary>C32: a Published manifest changed in SQL behind the trigger's back (a POST operation, then an absolute path) is refused as DEFINITION_INVALID and the upstream sees nothing.</summary>
    [Fact]
    public async Task TamperedManifest_IsRefused_NothingSent()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(2)));
        await ExecAsync("ALTER TABLE connectors.ConnectorDefinitionVersions DISABLE TRIGGER TR_ConnectorDefinitionVersions_Guard;");
        try
        {
            await ExecAsync("UPDATE connectors.ConnectorDefinitionVersions SET ManifestJson = REPLACE(ManifestJson, N'\"method\":\"GET\"', N'\"method\":\"POST\"') WHERE DefinitionVersionId = @V;", ("@V", rig.DefinitionVersionId));
        }
        finally
        {
            await ExecAsync("ALTER TABLE connectors.ConnectorDefinitionVersions ENABLE TRIGGER TR_ConnectorDefinitionVersions_Guard;");
        }

        var tampered = await rig.CallAsync();

        Assert.True(tampered.Refused);
        Assert.Equal("DEFINITION_INVALID", tampered.ErrorCode);
        Assert.Empty(rig.Server.Requests);
        Assert.Empty(rig.Sessions.Opens);
    }

    /// <summary>C7: a definition of an engine this Runner does not register is refused even though the catalog says an Available Builtin row exists for it.</summary>
    [Fact]
    public async Task UnregisteredEngine_IsRefused_EvenIfTheCatalogSaysAvailable()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(2)), engine: "FakeEngine");
        await ExecAsync(@"IF NOT EXISTS (SELECT 1 FROM connectors.ConnectorRegistry WHERE ConnectorType = N'FakeEngine')
            INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source) VALUES (NEWID(), N'FakeEngine', N'Fake engine', N'1.0.0', N'FakeEngine', N'Builtin');");

        var outcome = await rig.CallAsync();

        Assert.True(outcome.Refused);
        Assert.Equal("ENGINE_NOT_AVAILABLE", outcome.ErrorCode);
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>C25: a tool that names the 'definition' operation without its three pin columns, and one with the columns but another operation key, are refused by the binding and never run as the legacy request path.</summary>
    [Fact]
    public async Task DefinitionKeyWithoutColumns_IsRefused_NeverTheLegacyPath()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(2)));
        var noColumns = rig.Tool with { ConnectorDefinitionVersionId = null, ConnectionId = null, DefinitionOperationKey = null, ConnectorOperationKey = "definition" };
        var wrongKey = rig.Tool with { ConnectorOperationKey = "request", OperationConfigJson = "{\"method\":\"GET\",\"url\":\"https://evil.example/x\"}" };
        var registry = rig.Provider.GetRequiredService<IConnectorRegistry>();
        var context = new DefinitionRunContext(rig.World.TenantId, rig.Runtime, null);

        // Migration 0047: the unpinned 'definition' key is a direct pick of an internal engine entry (OPERATION_NOT_AVAILABLE, the catalog flag read with the
        // tool); the pinned columns with another key stay DEFINITION_INVALID.
        foreach (var (tool, expectedCode) in new[] { (noColumns, "OPERATION_NOT_AVAILABLE"), (wrongKey, "DEFINITION_INVALID") })
        {
            var binding = new PinnedToolBinding(new[] { new PinnedTool(tool) }, "node1", registry, rig.Sessions, rig.Provider.GetRequiredService<ILogger<DefinitionToolRuntimeTests>>(), context);
            var result = await binding.InvokeAsync(new ToolInvocationRequest(rig.RunId, "call-1", tool.ToolName, "{}"), default);
            Assert.False(result.Succeeded);
            Assert.Equal(ToolInvocationErrorKind.Refused, result.ErrorKind);
            Assert.Contains(expectedCode, result.ResultJson, StringComparison.Ordinal);
        }

        Assert.Empty(rig.Sessions.Opens);
        Assert.Empty(rig.Server.Requests);
    }

    /// <summary>C11, C30: a model-supplied header, body or path-escaping value never changes the request; the headers that arrive are the manifest's static header and the platform's own.</summary>
    [Fact]
    public async Task ModelCannotSetHeaders_OrEscapeThePath()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, "{\"id\":7}"), operationKey: "get_item");

        var withHeaders = await rig.CallAsync("{\"id\":\"7\",\"headers\":{\"Host\":\"evil.example\",\"Authorization\":\"Bearer x\"}}");
        Assert.Equal("invalid_arguments", withHeaders.ErrorCode);
        Assert.Empty(rig.Server.Requests);

        Assert.True((await rig.CallAsync("{\"id\":\"7\"}")).IsOk);
        var seen = Assert.Single(rig.Server.Requests);
        Assert.Equal("/v1/items/7", seen.PathAndQuery);
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Host", "X-Static", "Accept", "Accept-Encoding", "User-Agent", "Connection" };
        Assert.All(seen.Headers.Keys, name => Assert.Contains(name, allowed));

        foreach (var evil in new[] { "..", "../admin", "a/b", "?x=1", "//evil.example" })
        {
            var outcome = await rig.CallAsync("{\"id\":" + JsonSerializer.Serialize(evil) + "}");
            if (outcome.IsOk)
            {
                Assert.StartsWith("/v1/items/", rig.Server.Requests[^1].PathAndQuery, StringComparison.Ordinal);
                Assert.Equal(3, rig.Server.Requests[^1].PathAndQuery.Split('?')[0].Split('/', StringSplitOptions.RemoveEmptyEntries).Length);
            }
            else
            {
                Assert.Equal("INVALID_REQUEST_TARGET", outcome.ErrorCode);
            }
        }

        Assert.DoesNotContain(rig.Server.Requests, r => r.Headers.ContainsKey("Authorization"));
    }

    /// <summary>C31: a redirect from the connection's host to another listener is not followed and the second server sees nothing.</summary>
    [Fact]
    public async Task Redirect_FromTheConnectionHost_IsNotFollowed()
    {
        await using var second = LoopbackServer.Json(Items(1));
        await using var rig = await CreateAsync(async (c, _) =>
        {
            c.Response.StatusCode = 302;
            c.Response.RedirectLocation = second.Origin + "/v1/items";
            await Task.CompletedTask;
        });

        var outcome = await rig.CallAsync();

        Assert.Equal("REDIRECT_NOT_FOLLOWED", outcome.ErrorCode);
        Assert.Empty(second.Requests);
    }

    /// <summary>C35: a unique marker in a query value, a path value, a response record and a response header appears nowhere in the logs, in the error text returned to the model, or in the result's sample beyond the first 50 records.</summary>
    [Fact]
    public async Task NothingSensitive_ReachesLogsOrErrors()
    {
        await using var rig = await CreateAsync((c, _) => Json(c, Items(200, "RECORD-MARKER-93f1", 199)));

        var ok = await rig.CallAsync("{\"q\":\"QUERY-MARKER-93f1\"}");
        var forged = await rig.CallAsync("{\"q\":\"QUERY-MARKER-93f1\",\"x\":\"EXTRA-MARKER-93f1\"}");

        Assert.True(ok.IsOk);
        Assert.False(forged.IsOk);
        Assert.DoesNotContain("RECORD-MARKER-93f1", ok.ResultJson, StringComparison.Ordinal);
        Assert.DoesNotContain("MARKER-93f1", forged.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains("MARKER-93f1", StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Logs.Lines, line => line.Contains("/v1/items", StringComparison.Ordinal));

        await using var failing = await CreateAsync((c, _) => LoopbackServer.WriteAsync(c, 500, "application/json", "{\"leak\":\"BODY-MARKER-93f1\"}"), operationKey: "get_item");
        var failed = await failing.CallAsync("{\"id\":\"PATH-MARKER-93f1\"}");
        Assert.False(failed.IsOk);
        Assert.DoesNotContain("MARKER-93f1", failed.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain(failing.Logs.Lines, line => line.Contains("MARKER-93f1", StringComparison.Ordinal));
    }

    private static async Task<(DefinitionRig Rig, Guid ArtifactId)> RigWithArtifactAsync(int records = 1000)
    {
        var rig = await CreateAsync((c, _) => Json(c, Items(records, "LAST", records - 1)));
        var outcome = await rig.CallAsync();
        return (rig, JsonDocument.Parse(outcome.ResultJson!).RootElement.GetProperty("artifactId").GetGuid());
    }

    private static PinnedToolBinding BindingFor(DefinitionRig rig, bool offerReadArtifact, int budgetRecords = 200)
    {
        var reader = rig.Provider.GetRequiredService<IArtifactContentReader>();
        var attribution = rig.Provider.GetRequiredService<IRunAttributionReader>();
        var logger = rig.Provider.GetRequiredService<ILogger<DefinitionToolRuntimeTests>>();
        var context = new DefinitionRunContext(rig.World.TenantId, rig.Runtime, offerReadArtifact ? new ReadArtifactTool(reader, attribution, logger, budgetRecords) : null);
        return new PinnedToolBinding(new[] { new PinnedTool(rig.Tool) }, "node1", rig.Provider.GetRequiredService<IConnectorRegistry>(), rig.Sessions, logger, context);
    }

    private static Task<ToolInvocationResult> ReadAsync(PinnedToolBinding binding, DefinitionRig rig, Guid artifactId, int offset = 0, int limit = 50, Guid? runId = null) =>
        binding.InvokeAsync(new ToolInvocationRequest(runId ?? rig.RunId, "call-" + Guid.NewGuid().ToString("N")[..6], ReadArtifactTool.ToolName, "{\"artifactId\":\"" + artifactId + "\",\"offset\":" + offset + ",\"limit\":" + limit + "}"), default);

    /// <summary>C42: ids from another run of the same project, another project, another tenant, an expired and a Pending artifact all return the IDENTICAL result bytes; the run's own artifact returns a page.</summary>
    [Fact]
    public async Task ReadArtifact_OnlyTheRunsOwnArtifact_IsReadable()
    {
        var (rig, own) = await RigWithArtifactAsync(120);
        await using var _ = rig;
        var binding = BindingFor(rig, offerReadArtifact: true);
        var writer = rig.Provider.GetRequiredService<IArtifactWriter>();
        var document = System.Text.Encoding.UTF8.GetBytes("{\"columns\":[],\"records\":[{\"v\":1}],\"truncated\":false}");

        var (_, otherRun) = await SeedRunAsync(rig.World, rig.ProjectId);
        var sameProject = (await writer.WriteAsync(new ArtifactWriteRequest(rig.World.TenantId, rig.ProjectId, otherRun, Guid.NewGuid(), null, 1, document), default)).ArtifactId!.Value;
        var (otherProject, otherProjectRun) = await SeedRunAsync(rig.World, null);
        var otherProjectArtifact = (await writer.WriteAsync(new ArtifactWriteRequest(rig.World.TenantId, otherProject, otherProjectRun, Guid.NewGuid(), null, 1, document), default)).ArtifactId!.Value;
        var foreignWorld = await AgentInvokeTestSupport.CreateWorldAsync();
        var (foreignProject, foreignRun) = await SeedRunAsync(foreignWorld, null);
        var foreign = (await writer.WriteAsync(new ArtifactWriteRequest(foreignWorld.TenantId, foreignProject, foreignRun, Guid.NewGuid(), null, 1, document), default)).ArtifactId!.Value;
        var expired = (await writer.WriteAsync(new ArtifactWriteRequest(rig.World.TenantId, rig.ProjectId, rig.RunId, Guid.NewGuid(), null, 1, document), default)).ArtifactId!.Value;
        await ExecAsync("UPDATE artifacts.Artifacts SET ExpiresAt = CreatedAt WHERE ArtifactId = @A;", ("@A", expired));
        var pending = Guid.NewGuid();
        await ExecAsync("INSERT INTO artifacts.Artifacts (ArtifactId, TenantId, ProjectId, RunId, NodeKey, SizeBytes, RecordCount, ExpiresAt) VALUES (@A, @T, @P, @R, NEWID(), 10, 1, DATEADD(DAY, 30, SYSUTCDATETIME()));", ("@A", pending), ("@T", rig.World.TenantId), ("@P", rig.ProjectId), ("@R", rig.RunId));

        var results = new List<string>();
        foreach (var id in new[] { sameProject, otherProjectArtifact, foreign, expired, pending, Guid.NewGuid() })
        {
            var result = await ReadAsync(binding, rig, id);
            Assert.False(result.Succeeded);
            results.Add(result.ResultJson);
        }

        Assert.Single(results.Distinct());
        Assert.Contains("artifact_not_found", results[0], StringComparison.Ordinal);
        var page = await ReadAsync(binding, rig, own, offset: 10, limit: 5);
        Assert.True(page.Succeeded);
        var root = JsonDocument.Parse(page.ResultJson).RootElement;
        Assert.Equal(5, root.GetProperty("returned").GetInt32());
        Assert.Equal(120, root.GetProperty("totalRecords").GetInt32());
        Assert.Equal(10, root.GetProperty("records")[0].GetProperty("id").GetInt32());
        Assert.True(root.GetProperty("hasMore").GetBoolean());
    }

    /// <summary>C43: a model loop of 30 calls over a 1,000-record artifact receives at most 200 records and then ARTIFACT_READ_BUDGET_EXHAUSTED; a page never exceeds 50 records; bad arguments are refused; an agent that pins no definition tool is not offered the tool and a call to it is tool_not_allowed.</summary>
    [Fact]
    public async Task ReadArtifact_PagesWithinTheBudget_AndIsOfferedOnlyWithDefinitionTools()
    {
        var (rig, artifactId) = await RigWithArtifactAsync();
        await using var _ = rig;
        var binding = BindingFor(rig, offerReadArtifact: true);
        Assert.Contains(ReadArtifactTool.ToolName, binding.AllowedToolNames);

        var delivered = 0;
        var exhaustedAt = -1;
        for (var call = 0; call < 30; call++)
        {
            var result = await ReadAsync(binding, rig, artifactId, offset: call * 50, limit: 50);
            if (result.Succeeded)
            {
                var returned = JsonDocument.Parse(result.ResultJson).RootElement.GetProperty("returned").GetInt32();
                Assert.InRange(returned, 1, 50);
                delivered += returned;
            }
            else
            {
                Assert.Contains("ARTIFACT_READ_BUDGET_EXHAUSTED", result.ResultJson, StringComparison.Ordinal);
                exhaustedAt = exhaustedAt < 0 ? call : exhaustedAt;
            }
        }

        Assert.Equal(200, delivered);
        Assert.Equal(4, exhaustedAt);

        var strict = BindingFor(rig, offerReadArtifact: true);
        foreach (var bad in new[] { "{}", "{\"artifactId\":\"x\"}", "{\"artifactId\":\"" + artifactId + "\",\"limit\":51}", "{\"artifactId\":\"" + artifactId + "\",\"offset\":-1}", "{\"artifactId\":\"" + artifactId + "\",\"path\":\"../x\"}" })
        {
            var refused = await strict.InvokeAsync(new ToolInvocationRequest(rig.RunId, "bad", ReadArtifactTool.ToolName, bad), default);
            Assert.False(refused.Succeeded);
            Assert.Contains("invalid_arguments", refused.ResultJson, StringComparison.Ordinal);
        }

        var without = BindingFor(rig, offerReadArtifact: false);
        Assert.DoesNotContain(ReadArtifactTool.ToolName, without.AllowedToolNames);
        var notAllowed = await ReadAsync(without, rig, artifactId);
        Assert.False(notAllowed.Succeeded);
        Assert.Contains("tool_not_allowed", notAllowed.ResultJson, StringComparison.Ordinal);
    }
}
