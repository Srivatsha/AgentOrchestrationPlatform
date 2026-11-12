// File: RunTimelineTests.cs
// Unit tests for the live-run-view read model. The parser tests run against a Durable Task history
// captured from a REAL run of the real orchestration (Fixtures/run-history-real-sample.json: an
// echo node, a durable wait, a failing node routed OnFailure to a terminal), so they pin the actual
// wire format rather than a hand-imagined one. The approval/resume cases extend that real shape.
// RunTimelineService is exercised with hand-written fakes, matching this suite's convention.

using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Xunit;
using RunSummary = AgentPlatform.WebApiGateway.Application.Dtos.RunSummary;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Fake trace source returning a scripted trace.</summary>
public sealed class FakeRunTraceSource : IRunTraceSource
{
    /// <summary>The trace returned.</summary>
    public RunTrace Trace { get; set; } = new(null, null);

    /// <summary>Histories by engine instance id, for sub-workflow children (an unknown id has no history yet).</summary>
    public Dictionary<string, string> Instances { get; } = new();

    /// <summary>Instance ids whose read throws.</summary>
    public HashSet<string> FailingInstances { get; } = new();

    /// <summary>Explicit child lists by parent instance id; a parent not listed gets the direct children found among <see cref="Instances"/> (an id one ":" segment longer).</summary>
    public Dictionary<string, List<string>> Children { get; } = new();

    /// <summary>How many child listings were made.</summary>
    public int ChildListings { get; private set; }

    /// <summary>How many instance reads were made.</summary>
    public int InstanceReads { get; private set; }

    /// <summary>When set, the run's own read throws it.</summary>
    public Exception? ThrowOnRun { get; set; }

    /// <inheritdoc />
    public Task<RunTrace> GetTraceAsync(RunId runId, CancellationToken cancellationToken = default) =>
        ThrowOnRun is null ? Task.FromResult(Trace) : Task.FromException<RunTrace>(ThrowOnRun);

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetChildInstanceIdsAsync(string parentInstanceId, CancellationToken cancellationToken = default)
    {
        ChildListings++;
        if (Children.TryGetValue(parentInstanceId, out var listed))
        {
            return Task.FromResult<IReadOnlyList<string>>(listed);
        }

        var direct = Instances.Keys.Where(k => k.StartsWith(parentInstanceId + ":", StringComparison.Ordinal) && !k[(parentInstanceId.Length + 1)..].Contains(':')).ToList();
        return Task.FromResult<IReadOnlyList<string>>(direct);
    }

    /// <inheritdoc />
    public Task<RunTrace> GetInstanceTraceAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        InstanceReads++;
        if (FailingInstances.Contains(instanceId))
        {
            return Task.FromException<RunTrace>(new InvalidOperationException("engine down"));
        }

        return Task.FromResult(new RunTrace(Instances.TryGetValue(instanceId, out var history) ? history : null, null));
    }
}

/// <summary>Fake approval reader returning a scripted wait and counting calls.</summary>
public sealed class FakeRunApprovalWaitReader : IRunApprovalWaitReader
{
    /// <summary>The wait returned.</summary>
    public RunApprovalWait? Wait { get; set; }

    /// <summary>How many times it was asked.</summary>
    public int Calls { get; private set; }

    /// <inheritdoc />
    public Task<RunApprovalWait?> GetPendingAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default)
    {
        Calls++;
        return Task.FromResult(Wait);
    }
}

/// <summary>Fake timeline service for controller tests.</summary>
public sealed class FakeRunTimelineService : IRunTimelineService
{
    /// <summary>The timeline returned unless <see cref="ThrowNotFound"/>.</summary>
    public RunTimeline? Result { get; set; }

    /// <summary>When true, throws <see cref="Domain.Exceptions.RunNotFoundException"/>.</summary>
    public bool ThrowNotFound { get; set; }

    /// <inheritdoc />
    public Task<RunTimeline> GetTimelineAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default) =>
        ThrowNotFound ? throw new Domain.Exceptions.RunNotFoundException(runId.ToString()) : Task.FromResult(Result!);
}

/// <summary>Tests for <see cref="RunHistoryParser"/> and <see cref="RunTimelineService"/>.</summary>
public sealed class RunTimelineTests
{
    /// <summary>Reads a history captured from a real run, so the parser is tested against what the engine really writes.</summary>
    private static string RealSample() =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Unit", "Fixtures", "run-history-real-sample.json"));

    /// <summary>Builds a run summary in the given status.</summary>
    private static RunSummary Summary(RunStatus status, string? output = null) =>
        new(RunId.New(), status, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow.AddMinutes(-1), status is RunStatus.Completed or RunStatus.Failed ? DateTime.UtcNow : null, output);

    /// <summary>The real history yields one step per node ACTIVITY, in order, with the failing node's category and message.</summary>
    [Fact]
    public void Parse_RealHistory_ProducesStepsInOrder_WithFailureDetails()
    {
        var parsed = RunHistoryParser.Parse(RealSample());

        Assert.Equal(new[] { "a", "f", "end" }, parsed.Nodes.Select(n => n.NodeId));
        Assert.Equal(new[] { "test.echo", "test.fail", "terminal" }, parsed.Nodes.Select(n => n.NodeType));
        Assert.Equal(RunNodeState.Succeeded, parsed.Nodes[0].State);
        Assert.Equal("echo a", parsed.Nodes[0].Summary);
        Assert.NotNull(parsed.Nodes[0].CompletedAt);
        Assert.True(parsed.Nodes[0].CompletedAt >= parsed.Nodes[0].StartedAt);

        var failed = parsed.Nodes[1];
        Assert.Equal(RunNodeState.Failed, failed.State);
        Assert.Equal("ToolFailure", failed.ErrorCategory);
        Assert.Equal("f failed on purpose", failed.ErrorMessage);

        Assert.Equal(RunNodeState.Succeeded, parsed.Nodes[2].State);
        Assert.Null(parsed.WaitingUntilUtc); // the 1s timer fired before the run ended
    }

    /// <summary>Null, blank, non-JSON and non-array input all parse to "nothing", never throw.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"a\":1}")]
    public void Parse_UnusableInput_ReturnsEmpty(string? json)
    {
        var parsed = RunHistoryParser.Parse(json);
        Assert.Empty(parsed.Nodes);
        Assert.Null(parsed.WaitingUntilUtc);
    }

    /// <summary>Builds a scheduled-activity history event for a node.</summary>
    private static string ActivityHistory(string nodeId, string nodeType, int eventId, string? resumePayload, string at) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["EventType"] = 4,
            ["Name"] = "AgentPlatform.AgentRunner.Infrastructure.Orchestration.NodeExecutionActivity",
            ["EventId"] = eventId,
            ["Timestamp"] = at,
            ["Input"] = JsonSerializer.Serialize(new object[]
            {
                new Dictionary<string, object?> { ["NodeId"] = nodeId, ["NodeType"] = nodeType, ["NodeVisitCount"] = 1, ["ExternalEventPayloadJson"] = resumePayload },
            }),
        });

    /// <summary>Builds a completed-activity history event.</summary>
    private static string Completed(int scheduledId, string at, string resultJson) =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["EventType"] = 5, ["TaskScheduledId"] = scheduledId, ["Timestamp"] = at, ["Result"] = resultJson });

    /// <summary>An approval node that returned AwaitingExternalEvent reads as WaitingOnApproval, not as finished.</summary>
    [Fact]
    public void Parse_ApprovalNodeAwaitingEvent_IsWaitingOnApproval()
    {
        var history = "[" + string.Join(",",
            ActivityHistory("gate", "approval.human", 1, null, "2026-11-03T10:00:00Z"),
            Completed(1, "2026-11-03T10:00:01Z", "{\"NodeId\":\"gate\",\"Status\":2,\"OutputSummary\":\"awaiting\",\"ExternalEventName\":\"ApprovalResolved\"}")) + "]";

        var step = Assert.Single(RunHistoryParser.Parse(history).Nodes);

        Assert.Equal(RunNodeState.WaitingOnApproval, step.State);
        Assert.Null(step.CompletedAt);
    }

    /// <summary>The second invocation of an approval node (after resolution) re-opens the same step rather than adding a row, and finishing it marks it Succeeded.</summary>
    [Fact]
    public void Parse_ApprovalResume_ReusesTheSameStep()
    {
        var history = "[" + string.Join(",",
            ActivityHistory("gate", "approval.human", 1, null, "2026-11-03T10:00:00Z"),
            Completed(1, "2026-11-03T10:00:01Z", "{\"NodeId\":\"gate\",\"Status\":2,\"ExternalEventName\":\"ApprovalResolved\"}"),
            ActivityHistory("gate", "approval.human", 2, "{\"decision\":\"Approved\"}", "2026-11-03T10:30:00Z"),
            Completed(2, "2026-11-03T10:30:01Z", "{\"NodeId\":\"gate\",\"Status\":0,\"OutputSummary\":\"Approved\"}")) + "]";

        var step = Assert.Single(RunHistoryParser.Parse(history).Nodes);

        Assert.Equal(RunNodeState.Succeeded, step.State);
        Assert.Equal("Approved", step.Summary);
        Assert.Equal(DateTime.Parse("2026-11-03T10:00:00Z").ToUniversalTime(), step.StartedAt.ToUniversalTime()); // keeps the ORIGINAL start
    }

    /// <summary>A scheduled-but-unfinished node is Running; an activity that threw (TaskFailed) is Failed with the reason.</summary>
    [Fact]
    public void Parse_RunningAndCrashedActivities()
    {
        var crash = JsonSerializer.Serialize(new Dictionary<string, object?> { ["EventType"] = 6, ["TaskScheduledId"] = 1, ["Timestamp"] = "2026-11-03T10:00:02Z", ["Reason"] = "boom" });
        var history = "[" + string.Join(",",
            ActivityHistory("x", "toolkit.http", 1, null, "2026-11-03T10:00:00Z"),
            ActivityHistory("y", "toolkit.http", 2, null, "2026-11-03T10:00:03Z"),
            crash) + "]";

        var steps = RunHistoryParser.Parse(history).Nodes;

        Assert.Equal(RunNodeState.Failed, steps[0].State);
        Assert.Equal("boom", steps[0].ErrorMessage);
        Assert.Equal(RunNodeState.Running, steps[1].State);
    }

    /// <summary>An unfired durable timer surfaces as WaitingUntilUtc.</summary>
    [Fact]
    public void Parse_OpenTimer_SetsWaitingUntil()
    {
        var timer = JsonSerializer.Serialize(new Dictionary<string, object?> { ["EventType"] = 10, ["EventId"] = 7, ["FireAt"] = "2026-11-03T12:00:00Z" });

        var parsed = RunHistoryParser.Parse("[" + timer + "]");

        Assert.Equal(DateTime.Parse("2026-11-03T12:00:00Z").ToUniversalTime(), parsed.WaitingUntilUtc!.Value.ToUniversalTime());
    }

    /// <summary>A finished node's timeout timer stays open in history until it would have fired, but nothing is waiting on it while the next node runs.</summary>
    [Fact]
    public void Parse_StaleTimeoutTimer_WhileANodeRuns_IsNotAWait()
    {
        var timer = JsonSerializer.Serialize(new Dictionary<string, object?> { ["EventType"] = 10, ["EventId"] = 7, ["FireAt"] = "2026-11-03T12:00:00Z" });

        var parsed = RunHistoryParser.Parse("[" + timer + "," + ActivityHistory("next", "toolkit.http", 8, null, "2026-11-03T10:00:03Z") + "]");

        Assert.Null(parsed.WaitingUntilUtc);
    }

    /// <summary>A run paused on a person isn't waiting on a timer, even with a stale one open.</summary>
    [Fact]
    public void Parse_StaleTimer_WhilePausedOnApproval_IsNotAWait()
    {
        var timer = JsonSerializer.Serialize(new Dictionary<string, object?> { ["EventType"] = 10, ["EventId"] = 7, ["FireAt"] = "2026-11-03T12:00:00Z" });
        var history = "[" + string.Join(",",
            timer,
            ActivityHistory("gate", "approval.human", 1, null, "2026-11-03T10:00:00Z"),
            Completed(1, "2026-11-03T10:00:01Z", "{\"NodeId\":\"gate\",\"Status\":2,\"ExternalEventName\":\"ApprovalResolved\"}")) + "]";

        Assert.Null(RunHistoryParser.Parse(history).WaitingUntilUtc);
    }

    /// <summary>With a stale timer and a real wait both open, the earliest is the real wait.</summary>
    [Fact]
    public void Parse_TwoOpenTimers_ReportsTheEarliest()
    {
        var stale = JsonSerializer.Serialize(new Dictionary<string, object?> { ["EventType"] = 10, ["EventId"] = 7, ["FireAt"] = "2026-11-03T12:00:00Z" });
        var wait = JsonSerializer.Serialize(new Dictionary<string, object?> { ["EventType"] = 10, ["EventId"] = 8, ["FireAt"] = "2026-11-03T10:05:00Z" });

        var parsed = RunHistoryParser.Parse("[" + stale + "," + wait + "]");

        Assert.Equal(DateTime.Parse("2026-11-03T10:05:00Z").ToUniversalTime(), parsed.WaitingUntilUtc!.Value.ToUniversalTime());
    }

    /// <summary>A completed orchestration whose workflow ended on a failed node is reported as a FAILED run with the node's reason, even though DTF says Completed.</summary>
    [Fact]
    public async Task Timeline_CompletedOrchestration_WithSucceededFalse_IsAFailedOutcome()
    {
        var output = "{\"$type\":\"x\",\"FinalNodeId\":\"f\",\"Succeeded\":false,\"OutputSummary\":\"f failed on purpose\"}";
        var service = new RunTimelineService(
            new FakeWorkflowRunReader { ResultSummary = Summary(RunStatus.Completed, output) },
            new FakeRunTraceSource { Trace = new RunTrace(RealSample(), null) },
            new FakeRunApprovalWaitReader(), new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());

        var timeline = await service.GetTimelineAsync(RunId.New(), new TenantId(Guid.NewGuid()));

        Assert.True(timeline.IsTerminal);
        Assert.Equal("Failed", timeline.Outcome);
        Assert.Equal("f failed on purpose", timeline.OutcomeSummary);
        Assert.Equal("f", timeline.FinalNodeId);
        Assert.Equal(3, timeline.Nodes.Count);
    }

    /// <summary>Steps with no activity record come from the output and merge in time order, so a binding failure's reason reaches the reader.</summary>
    [Fact]
    public async Task Timeline_MergesInlineStepsFromTheOutput_InTimeOrder()
    {
        var history = "[" + ActivityHistory("done", "terminal", 1, null, "2026-11-03T10:00:05Z") + "]";
        var output = """
            {"FinalNodeId":"done","Succeeded":false,"InlineSteps":[
              {"NodeId":"calc","NodeType":"transform.set","Visit":1,"Succeeded":true,"StartedAt":"2026-11-03T10:00:01Z","CompletedAt":"2026-11-03T10:00:01Z","Summary":"Transform 'calc' set 1 field(s)."},
              {"NodeId":"check","NodeType":"decision","Visit":1,"Succeeded":false,"StartedAt":"2026-11-03T10:00:02Z","CompletedAt":"2026-11-03T10:00:02Z","ErrorCategory":"Validation","ErrorMessage":"Node 'check' could not resolve its data bindings."}
            ]}
            """;
        var service = new RunTimelineService(
            new FakeWorkflowRunReader { ResultSummary = Summary(RunStatus.Completed, output) },
            new FakeRunTraceSource { Trace = new RunTrace(history, null) },
            new FakeRunApprovalWaitReader(), new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());

        var timeline = await service.GetTimelineAsync(RunId.New(), new TenantId(Guid.NewGuid()));

        Assert.Equal(new[] { "calc", "check", "done" }, timeline.Nodes.Select(n => n.NodeId));
        Assert.Equal(RunNodeState.Failed, timeline.Nodes[1].State);
        Assert.Contains("could not resolve", timeline.Nodes[1].ErrorMessage);
    }

    /// <summary>The engine's times win over the persisted ones, which are only when the Gateway first observed each status.</summary>
    [Fact]
    public async Task Timeline_PrefersEngineTimes()
    {
        var engineStart = new DateTime(2026, 11, 3, 10, 0, 0, DateTimeKind.Utc);
        var engineEnd = engineStart.AddSeconds(3);
        var service = new RunTimelineService(
            new FakeWorkflowRunReader { ResultSummary = Summary(RunStatus.Completed) },
            new FakeRunTraceSource { Trace = new RunTrace("[]", null, engineStart, engineEnd) },
            new FakeRunApprovalWaitReader(), new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());

        var timeline = await service.GetTimelineAsync(RunId.New(), new TenantId(Guid.NewGuid()));

        Assert.Equal(engineStart, timeline.StartedAt);
        Assert.Equal(engineEnd, timeline.CompletedAt);
    }

    /// <summary>A run that crashed in the engine is Failed and carries only the first line of the engine text.</summary>
    [Fact]
    public async Task Timeline_FailedOrchestration_UsesFirstLineOfEngineText()
    {
        var service = new RunTimelineService(
            new FakeWorkflowRunReader { ResultSummary = Summary(RunStatus.Failed) },
            new FakeRunTraceSource { Trace = new RunTrace("[]", "Boom happened\n   at Some.Stack.Frame()") },
            new FakeRunApprovalWaitReader(), new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());

        var timeline = await service.GetTimelineAsync(RunId.New(), new TenantId(Guid.NewGuid()));

        Assert.Equal("Failed", timeline.Outcome);
        Assert.Equal("Boom happened", timeline.OutcomeSummary);
    }

    /// <summary>A running run paused on an approval node attaches the pending approval (with its SLA); a run with no such node never asks.</summary>
    [Fact]
    public async Task Timeline_PausedOnApproval_AttachesApproval_OnlyWhenNeeded()
    {
        var history = "[" + string.Join(",",
            ActivityHistory("gate", "approval.human", 1, null, "2026-11-03T10:00:00Z"),
            Completed(1, "2026-11-03T10:00:01Z", "{\"NodeId\":\"gate\",\"Status\":2,\"ExternalEventName\":\"ApprovalResolved\"}")) + "]";
        var wait = new RunApprovalWait(Guid.NewGuid().ToString(), "gate", "role:Approver", DateTime.UtcNow, DateTime.UtcNow.AddHours(4));
        var approvals = new FakeRunApprovalWaitReader { Wait = wait };
        var service = new RunTimelineService(
            new FakeWorkflowRunReader { ResultSummary = Summary(RunStatus.Running) },
            new FakeRunTraceSource { Trace = new RunTrace(history, null) },
            approvals, new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());

        var timeline = await service.GetTimelineAsync(RunId.New(), new TenantId(Guid.NewGuid()));

        Assert.False(timeline.IsTerminal);
        Assert.Null(timeline.Outcome);
        Assert.Equal(wait, timeline.Approval);

        var noApproval = new FakeRunApprovalWaitReader { Wait = wait };
        var plain = new RunTimelineService(
            new FakeWorkflowRunReader { ResultSummary = Summary(RunStatus.Running) },
            new FakeRunTraceSource { Trace = new RunTrace(RealSample(), null) },
            noApproval, new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());
        await plain.GetTimelineAsync(RunId.New(), new TenantId(Guid.NewGuid()));
        Assert.Equal(0, noApproval.Calls);
    }

    /// <summary>No engine history yet (just dispatched) is reported honestly as HistoryAvailable=false.</summary>
    [Fact]
    public async Task Timeline_NoHistoryYet_IsFlagged()
    {
        var service = new RunTimelineService(
            new FakeWorkflowRunReader { ResultSummary = Summary(RunStatus.Queued) },
            new FakeRunTraceSource(),
            new FakeRunApprovalWaitReader(), new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());

        var timeline = await service.GetTimelineAsync(RunId.New(), new TenantId(Guid.NewGuid()));

        Assert.False(timeline.HistoryAvailable);
        Assert.Empty(timeline.Nodes);
    }

    /// <summary>A run of another tenant surfaces as RunNotFoundException from the reader and is not swallowed.</summary>
    [Fact]
    public async Task Timeline_RunOfAnotherTenant_Throws()
    {
        var service = new RunTimelineService(
            new FakeWorkflowRunReader { ThrowNotFound = true },
            new FakeRunTraceSource(),
            new FakeRunApprovalWaitReader(), new PassThroughRunPayloadRedactor(), new NoSecretsMaskerFactory());

        await Assert.ThrowsAsync<Domain.Exceptions.RunNotFoundException>(() => service.GetTimelineAsync(RunId.New(), new TenantId(Guid.NewGuid())));
    }

    /// <summary>
    /// The token a trigger mints validates under EXACTLY the parameters the Gateway uses (issuer,
    /// audience, HS256 key, lifetime) and carries the claims its policies and tenancy read.
    /// </summary>
    [Fact]
    public void ServiceTokenIssuer_MintsATokenTheGatewayAccepts()
    {
        var key = Convert.ToBase64String(new byte[32].Select((_, i) => (byte)(i + 7)).ToArray());
        var options = new AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering.ServiceTokenOptions { SigningKeyBase64 = key };
        var issuer = new AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering.ServiceTokenIssuer(Microsoft.Extensions.Options.Options.Create(options), TimeProvider.System);
        var triggerId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();

        var token = issuer.Issue(triggerId, tenantId);

        var handler = new JwtSecurityTokenHandler { MapInboundClaims = false };
        var principal = handler.ValidateToken(token, new Microsoft.IdentityModel.Tokens.TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = options.Issuer,
            ValidateAudience = true,
            ValidAudience = options.Audience,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(Convert.FromBase64String(key)),
            ValidateLifetime = true,
        }, out _);

        Assert.Equal(tenantId.ToString(), principal.FindFirst("tenant_id")!.Value);
        Assert.Equal(triggerId.ToString(), principal.FindFirst("sub")!.Value);
        Assert.Null(principal.FindFirst("role"));
    }

    /// <summary>A token signed with a different key is rejected - the issuer is only as trusted as the shared key.</summary>
    [Fact]
    public void ServiceTokenIssuer_TokenWithWrongKey_IsRejected()
    {
        var options = new AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering.ServiceTokenOptions { SigningKeyBase64 = Convert.ToBase64String(new byte[32].Select(_ => (byte)1).ToArray()) };
        var token = new AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering.ServiceTokenIssuer(Microsoft.Extensions.Options.Options.Create(options), TimeProvider.System)
            .Issue(Guid.NewGuid(), Guid.NewGuid());

        Assert.ThrowsAny<Exception>(() => new JwtSecurityTokenHandler().ValidateToken(token, new Microsoft.IdentityModel.Tokens.TokenValidationParameters
        {
            ValidateIssuer = false,
            ValidateAudience = false,
            IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(new byte[32].Select(_ => (byte)2).ToArray()),
        }, out _));
    }

    /// <summary>Without a configured key the issuer refuses to sign instead of using a default.</summary>
    [Fact]
    public void ServiceTokenIssuer_NoKey_Throws()
    {
        var issuer = new AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering.ServiceTokenIssuer(
            Microsoft.Extensions.Options.Options.Create(new AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering.ServiceTokenOptions()), TimeProvider.System);

        Assert.Throws<InvalidOperationException>(() => issuer.Issue(Guid.NewGuid(), Guid.NewGuid()));
    }
}
