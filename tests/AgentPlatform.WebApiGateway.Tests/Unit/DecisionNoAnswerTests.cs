// File: DecisionNoAnswerTests.cs
// Tests for G7: a decision step that answers "No" is recorded by the Runner as Status Failed with no error
// category (a routing answer). The read model must show it as a completed step with its answer, never as a
// failed step or a STEP_FAILED issue, while a decision that genuinely errors (it carries a category) stays
// failed and stays an issue. Older runs are covered because the fix is in the read layer, over the history.

using System.Text.Json;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Application.Services;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Tests that a decision's "No" is a normal answer in the run read model.</summary>
public sealed class DecisionNoAnswerTests
{
    /// <summary>Builds a scheduled-activity history event for a node.</summary>
    private static string Scheduled(string nodeId, string nodeType, int eventId) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 4,
            ["Name"] = "AgentPlatform.AgentRunner.Infrastructure.Orchestration.NodeExecutionActivity",
            ["EventId"] = eventId,
            ["Timestamp"] = "2026-11-29T10:00:00Z",
            ["Input"] = JsonSerializer.Serialize(new object[]
            {
                new Dictionary<string, object?> { ["NodeId"] = nodeId, ["NodeType"] = nodeType, ["NodeVisitCount"] = 1 },
            }),
        });

    /// <summary>Builds a completed-activity history event.</summary>
    private static string Completed(int scheduledId, string resultJson) =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["EventType"] = 5, ["TaskScheduledId"] = scheduledId, ["Timestamp"] = "2026-11-29T10:00:01Z", ["Result"] = resultJson });

    /// <summary>A history of one node whose result is the given JSON.</summary>
    private static string History(string nodeType, string resultJson) =>
        "[" + Scheduled("rows_clean", nodeType, 1) + "," + Completed(1, resultJson) + "]";

    /// <summary>The Runner's "No" result: Status Failed (1), no ErrorCategory.</summary>
    private const string NoResult = "{\"NodeId\":\"rows_clean\",\"Status\":1,\"OutputPayloadJson\":\"{\\\"matched\\\":false}\",\"OutputSummary\":\"Decision 'rows_clean': no.\"}";

    /// <summary>Builds the facts of the one step in a history, as the Steps tab does.</summary>
    private static IReadOnlyList<RunStepFacts> Facts(string history)
    {
        var step = RunHistoryParser.ExtractStep(history, "rows_clean", 1)!;
        return RunStepsAnalysis.BuildFacts(new[] { new ParsedStepVisit("rows_clean", 1, step, "Decision 'rows_clean': no.") }, Array.Empty<RunNodeStep>());
    }

    /// <summary>The timeline shows a "No" decision as Succeeded, with its summary and no error.</summary>
    [Fact]
    public void Parse_DecisionNo_IsSucceeded_NotFailed()
    {
        var node = Assert.Single(RunHistoryParser.Parse(History("decision", NoResult)).Nodes);

        Assert.Equal(RunNodeState.Succeeded, node.State);
        Assert.NotNull(node.CompletedAt);
        Assert.Equal("Decision 'rows_clean': no.", node.Summary);
        Assert.Null(node.ErrorCategory);
        Assert.Null(node.ErrorMessage);
    }

    /// <summary>The Steps tab shows the "No" decision as Succeeded, with no problem flag and no issue.</summary>
    [Fact]
    public void Steps_DecisionNo_IsNotAnIssue()
    {
        var facts = Facts(History("decision", NoResult));

        var fact = Assert.Single(facts);
        Assert.Equal(RunNodeState.Succeeded, fact.State);
        Assert.False(fact.HasProblems);
        Assert.Empty(RunStepsAnalysis.BuildIssues(facts, t => t));
    }

    /// <summary>A decision that errors carries a category, so it stays Failed and stays an issue with that category.</summary>
    [Fact]
    public void Steps_DecisionThatErrors_StaysFailedAndIsAnIssue()
    {
        var result = "{\"NodeId\":\"rows_clean\",\"Status\":1,\"ErrorCategory\":3,\"ErrorMessage\":\"Bad expression\",\"OutputSummary\":\"Decision failed\"}";
        var facts = Facts(History("decision", result));

        var fact = Assert.Single(facts);
        Assert.Equal(RunNodeState.Failed, fact.State);
        Assert.True(fact.HasProblems);
        var issue = Assert.Single(RunStepsAnalysis.BuildIssues(facts, t => t));
        Assert.Equal("Validation", issue.Code);
    }

    /// <summary>A decision whose activity threw is still a failed step (a crash, not an answer).</summary>
    [Fact]
    public void Parse_DecisionActivityThrew_IsFailed()
    {
        var failedEvent = JsonSerializer.Serialize(new Dictionary<string, object?> { ["EventType"] = 6, ["TaskScheduledId"] = 1, ["Timestamp"] = "2026-11-29T10:00:01Z", ["Reason"] = "boom" });
        var history = "[" + Scheduled("rows_clean", "decision", 1) + "," + failedEvent + "]";

        var node = Assert.Single(RunHistoryParser.Parse(history).Nodes);

        Assert.Equal(RunNodeState.Failed, node.State);
        Assert.Equal("Unknown", node.ErrorCategory);
    }

    /// <summary>Only a decision gets this reading: any other node that fails without a category is unchanged.</summary>
    [Fact]
    public void Parse_NonDecisionFailedWithoutCategory_StaysFailed()
    {
        var node = Assert.Single(RunHistoryParser.Parse(History("terminal", NoResult)).Nodes);

        Assert.Equal(RunNodeState.Failed, node.State);
    }
}
