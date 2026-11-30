// File: RunHistoryContractTests.cs
// Pins the part of the Durable Task history that the Gateway's live run view
// (WebApiGateway RunHistoryParser) depends on: each ordinary node runs as one
// "...NodeExecutionActivity" activity whose TaskScheduled input is a JSON array holding the
// NodeContext (NodeId, NodeType, NodeVisitCount) and whose TaskCompleted result is the NodeResult
// (numeric Status, ErrorCategory, ErrorMessage, OutputSummary). The Gateway cannot reference this
// project, so this test is the tripwire: renaming one of those properties or the activity fails
// HERE, loudly, instead of silently blanking Studio's per-node status.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;

using AgentPlatform.AgentRunner.Tests.TestSupport;

using Xunit;

using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>Contract test for the history shape the Gateway parses.</summary>
public sealed class RunHistoryContractTests : IClassFixture<ControlFlowHostFixture>
{
    private readonly ControlFlowHostFixture _fx;

    /// <summary>Receives the shared in-process DTF host.</summary>
    public RunHistoryContractTests(ControlFlowHostFixture fixture) => _fx = fixture;

    /// <summary>A succeeded node and a failed node both appear in the history in the shape the Gateway reads.</summary>
    [Fact]
    public async Task NodeActivities_AreRecordedInTheShapeTheGatewayParses()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (_, version) = await SeedWorkflowAsync(connection, _fx.TenantId, Guid.NewGuid(), "ok",
            new[] { N("ok", "test.echo"), N("bad", "test.fail"), N("end", "terminal") },
            new[] { E("ok", "bad"), E("bad", "end", "OnFailure") }, rows: _fx.Rows);
        var runId = Guid.NewGuid();

        await _fx.Host.RunAsync(runId, version, "{}", TimeSpan.FromSeconds(60));
        var history = JsonDocument.Parse(await _fx.Host.GetHistoryJsonAsync(runId)).RootElement;

        var scheduled = history.EnumerateArray()
            .Where(e => e.GetProperty("EventType").GetInt32() == 4 && e.GetProperty("Name").GetString()!.EndsWith("NodeExecutionActivity", StringComparison.Ordinal))
            .ToList();
        Assert.Equal(new[] { "ok", "bad", "end" }, scheduled.Select(e => NodeContext(e).GetProperty("NodeId").GetString()));
        var first = NodeContext(scheduled[0]);
        Assert.Equal("test.echo", first.GetProperty("NodeType").GetString());
        Assert.Equal(1, first.GetProperty("NodeVisitCount").GetInt32());

        var results = history.EnumerateArray().Where(e => e.GetProperty("EventType").GetInt32() == 5).ToList();
        var failedTaskId = scheduled[1].GetProperty("EventId").GetInt32();
        var failed = JsonDocument.Parse(results.Single(r => r.GetProperty("TaskScheduledId").GetInt32() == failedTaskId).GetProperty("Result").GetString()!).RootElement;
        Assert.Equal(1, failed.GetProperty("Status").GetInt32());              // NodeExecutionStatus.Failed
        Assert.Equal(1, failed.GetProperty("ErrorCategory").GetInt32());       // NodeErrorCategory.ToolFailure
        Assert.Equal("bad failed on purpose", failed.GetProperty("ErrorMessage").GetString());
        Assert.True(scheduled[0].TryGetProperty("Timestamp", out _));
    }

    /// <summary>
    /// The properties the Gateway's step details endpoint (RunHistoryParser.ExtractStep) reads are all present in a real
    /// run's history: the NodeContext's Properties, PreviousOutputPayloadJson, Attempt and MaxAttempts, and the NodeResult's
    /// OutputPayloadJson. The second node receives the first node's output as its previous output.
    /// </summary>
    [Fact]
    public async Task NodeActivities_CarryTheStepDetailFieldsTheGatewayReads()
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var (_, version) = await SeedWorkflowAsync(connection, _fx.TenantId, Guid.NewGuid(), "first",
            new[] { N("first", "test.echo"), N("second", "test.echo"), N("end", "terminal") },
            new[] { E("first", "second"), E("second", "end") }, rows: _fx.Rows);
        var runId = Guid.NewGuid();

        await _fx.Host.RunAsync(runId, version, "{}", TimeSpan.FromSeconds(60));
        var history = JsonDocument.Parse(await _fx.Host.GetHistoryJsonAsync(runId)).RootElement;

        var scheduled = history.EnumerateArray()
            .Where(e => e.GetProperty("EventType").GetInt32() == 4 && e.GetProperty("Name").GetString()!.EndsWith("NodeExecutionActivity", StringComparison.Ordinal))
            .ToList();
        var second = NodeContext(scheduled[1]);
        Assert.Equal(JsonValueKind.Object, second.GetProperty("Properties").ValueKind);
        Assert.Equal(1, second.GetProperty("Attempt").GetInt32());
        Assert.Equal(1, second.GetProperty("MaxAttempts").GetInt32());
        Assert.Equal("{\"node\":\"first\"}", second.GetProperty("PreviousOutputPayloadJson").GetString());

        var firstTaskId = scheduled[0].GetProperty("EventId").GetInt32();
        var result = history.EnumerateArray().Single(e => e.GetProperty("EventType").GetInt32() == 5 && e.GetProperty("TaskScheduledId").GetInt32() == firstTaskId);
        var output = JsonDocument.Parse(result.GetProperty("Result").GetString()!).RootElement;
        Assert.Equal("{\"node\":\"first\"}", output.GetProperty("OutputPayloadJson").GetString());
    }

    /// <summary>Reads the NodeContext out of a scheduled activity event, the same way the Gateway's parser does.</summary>
    private static JsonElement NodeContext(JsonElement scheduled) =>
        JsonDocument.Parse(scheduled.GetProperty("Input").GetString()!).RootElement[0];
}
