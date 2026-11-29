// File: EmailSendDtfTests.cs
// build-send-email-step: the "Send email" step under the REAL Durable Task Framework (the real WorkflowOrchestration, graph source, node-execution activity, run status recorder and a SQL task hub),
// with the REAL EmailSendNodeExecutor, the REAL composer and sanitiser and the REAL MailKit adapter (SmtpMailSender) talking STARTTLS to the in-process fake SMTP listener on a 62xx port. The only
// doubles are the ports that need other processes: the connection reader, the link gate, the SMTP login source (the Broker and the link classes have their own tests in the CredentialBroker suite),
// the audit and the send-once record (the real SQL store has its own test). The tests run inside the seeded Dev Tenant and create no tenant, user or database; every workflow and run row they add is
// removed when the class ends. Shapes proved:
//   * Start - Send email - End, with the To address and the subject coming from run input bindings, and a later step reading the step's outputs (messageId, recipientCount, sent);
//   * For Each over a list, then Send email inside the body: one message per item, each with its own Message-Id and its own send record;
//   * a failed send stops the run Failed (a System failure) after exactly ONE connection (no retry, even when a hand-edited graph carries MaxAttempts), while "Continue and record the error" walks on
//     with sent = false and the error text available to the next step;
//   * an activity re-run after a recorded send (a crash re-run) returns the recorded result and the server still holds ONE message.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Tests;
using DurableTask.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.ControlFlowSeeding;

/// <summary>One shared host with the real send executor over the fake SMTP listener.</summary>
public sealed class EmailSendHostFixture : IAsyncLifetime
{
    /// <summary>The seeded Dev Tenant (no tenant is created).</summary>
    public static readonly Guid TenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    /// <summary>The project every run is attributed to by the fake attribution reader.</summary>
    public static readonly Guid ProjectId = Guid.NewGuid();

    /// <summary>The mailbox connection the steps send from.</summary>
    public static readonly Guid ConnectionId = Guid.NewGuid();

    private readonly List<Guid> _workflows = new();
    private readonly List<Guid> _runs = new();

    /// <summary>The fake SMTP server (62581).</summary>
    public FakeSmtpServer Smtp { get; private set; } = null!;

    /// <summary>Records the toolkit calls (the step that reads the outputs).</summary>
    public RecordingToolkitExecutor Toolkit { get; } = new();

    /// <summary>Shared invocation log for the generic test executors.</summary>
    public ExecutionLog Log { get; } = new();

    /// <summary>The in-memory send-once record.</summary>
    public InMemorySendStore Store { get; } = new();

    /// <summary>The recording audit.</summary>
    public RecordingEmailAudit Audit { get; } = new();

    /// <summary>The scripted gate.</summary>
    public ScriptedLinkGate Gate { get; } = new() { ConnectionName = "AP mailbox" };

    /// <summary>The real executor under test.</summary>
    public EmailSendNodeExecutor Executor { get; private set; } = null!;

    /// <summary>The running host.</summary>
    public InProcessDtfHost Host { get; private set; } = null!;

    /// <inheritdoc/>
    public async Task InitializeAsync()
    {
        Smtp = new FakeSmtpServer(62581);
        var connections = new FakeSendConnections
        {
            Facts = new SendConnectionFacts(ConnectionId, "AP mailbox", Guid.NewGuid(), "Mailbox", "ap-mailbox", "127.0.0.1", Smtp.Port, "startTls", "ap-robot@corp.example"),
        };
        var attribution = new FakeAttribution { ProjectId = ProjectId };
        var artifacts = new FakeArtifactStore();
        var options = new EmailIntakeOptions();
        options.Development.AllowLoopback = true;
        options.Development.PinnedSpkiSha256 = Smtp.SpkiSha256;
        var sender = new AgentPlatform.EmailIntake.MailKit.SmtpMailSender(new MailboxTargetPolicy(options, "Development"));
        Executor = new EmailSendNodeExecutor(
            connections, Gate, new FakeLoginNames(), new RunArtifactScope(artifacts, attribution, null), artifacts, Store, new ScriptedLogins(), sender, Audit, attribution, NullLogger<EmailSendNodeExecutor>.Instance);
        Host = await InProcessDtfHost.StartAsync(AllExecutors(Log).Append(Toolkit).Append(Executor));
    }

    /// <summary>Remembers a seeded workflow and run so they are removed at the end.</summary>
    public void Track(Guid workflowId, Guid runId)
    {
        _workflows.Add(workflowId);
        _runs.Add(runId);
    }

    /// <inheritdoc/>
    public async Task DisposeAsync()
    {
        await Host.DisposeAsync();
        await Smtp.DisposeAsync();
        try
        {
            await using var connection = await SqlTestSupport.OpenConnectionAsync();
            foreach (var runId in _runs)
            {
                await ExecAsync(connection, "DELETE FROM execution.RunOutputs WHERE RunId = @I; DELETE FROM execution.RunHistory WHERE RunId = @I;", runId);
            }

            foreach (var workflowId in _workflows)
            {
                await ExecAsync(connection, "DELETE FROM registry.WorkflowPromotions WHERE WorkflowId = @I; DELETE FROM registry.CredentialScopeDeclarations WHERE WorkflowVersionId IN (SELECT WorkflowVersionId FROM registry.WorkflowVersions WHERE WorkflowId = @I); DELETE FROM registry.WorkflowVersions WHERE WorkflowId = @I; DELETE FROM registry.WorkflowDefinitions WHERE WorkflowId = @I;", workflowId);
            }
        }
        catch (Exception)
        {
            // cleanup only: a row a guard refuses to delete stays and is swept by the dev cleanup script
        }
    }

    /// <summary>Runs one SQL statement with the id as its only parameter (cleanup).</summary>
    /// <param name="connection">The connection.</param>
    /// <param name="sql">The sql.</param>
    /// <param name="id">The id.</param>
    private static async Task ExecAsync(Microsoft.Data.SqlClient.SqlConnection connection, string sql, Guid id)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddWithValue("@I", id);
        await command.ExecuteNonQueryAsync();
    }
}

/// <summary>The send step under the real DTF.</summary>
public sealed class EmailSendDtfTests : IClassFixture<EmailSendHostFixture>
{
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(120);

    private readonly EmailSendHostFixture _fx;

    /// <summary>Receives the shared host.</summary>
    /// <param name="fixture">The fixture.</param>
    public EmailSendDtfTests(EmailSendHostFixture fixture) => _fx = fixture;

    /// <summary>Builds the properties of a send step: the fixed ones plus the given overrides (a later key replaces an earlier one).</summary>
    /// <param name="Key">The key.</param>
    /// <param name="Value">The value.</param>
    /// <returns>The key and value pairs.</returns>
    private static (string Key, string Value)[] SendProps(params (string Key, string Value)[] more) =>
        new[]
        {
            ("ConnectionId", EmailSendHostFixture.ConnectionId.ToString("D")),
            ("To", "ap-team@demo.local; {{input.requesterEmail}}"),
            ("Subject", "Invoices for {{input.period}}"),
            ("Body", "The exception report for {{input.period}} is ready."),
        }.Concat(more).ToArray();

    /// <summary>Seeds a workflow version and a Running run for a graph in the test database and remembers them for cleanup.</summary>
    /// <param name="start">The start.</param>
    /// <param name="nodes">The nodes.</param>
    /// <param name="edges">The edges.</param>
    /// <returns>The run and the version.</returns>
    /// <remarks>
    /// Steps: new workflow, version and run ids; insert the definition, the version with the graph and the run through the shared SQL helpers; track the ids so the fixture removes them; return the run and version.
    /// </remarks>
    private async Task<(Guid RunId, Guid VersionId)> SeedAsync(string start, IReadOnlyList<SqlTestSupport.GraphNodeSeed> nodes, IReadOnlyList<SqlTestSupport.GraphEdgeSeed> edges)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        var workflowId = Guid.NewGuid();
        var (_, versionId) = await SeedWorkflowAsync(connection, EmailSendHostFixture.TenantId, workflowId, start, nodes, edges);
        var runId = Guid.NewGuid();
        await SqlTestSupport.SeedRunHistoryAsync(connection, runId, EmailSendHostFixture.TenantId, versionId);
        await using var queue = connection.CreateCommand();
        queue.CommandText = "UPDATE execution.RunHistory SET Status = 'Queued', StartedAt = NULL WHERE RunId = @R;";
        queue.Parameters.AddWithValue("@R", runId);
        await queue.ExecuteNonQueryAsync();
        _fx.Track(workflowId, runId);
        return (runId, versionId);
    }

    /// <summary>Reads a run's status.</summary>
    /// <param name="runId">The run id.</param>
    /// <returns>The status text.</returns>
    private static async Task<string> StatusOfAsync(Guid runId)
    {
        await using var connection = await SqlTestSupport.OpenConnectionAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT Status FROM execution.RunHistory WHERE RunId = @R;";
        command.Parameters.AddWithValue("@R", runId);
        return (string)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Start - Send email - End: the bound To and subject reach the server, the run completes, a later step reads messageId, recipientCount and sent, and the message holds no Bcc.</summary>
    [Fact]
    public async Task StartSendEnd_DeliversTheMessage_AndLaterStepsReadTheOutputs()
    {
        var before = _fx.Smtp.Received.Count;
        var (runId, version) = await SeedAsync(
            "send",
            new[]
            {
                N("send", EmailSendNodeExecutor.NodeType, SendProps(("Bcc", "audit@demo.local"))),
                N("after", "toolkit.http", ("Url", "https://x.test/{{nodes.send.output.recipientCount}}/{{nodes.send.output.sent}}"), ("Body", "{{nodes.send.output.messageId}}")),
                N("end", "terminal"),
            },
            new[] { E("send", "after"), E("after", "end") });

        var outcome = await _fx.Host.RunAsync(runId, version, "{\"requesterEmail\":\"requester@demo.local\",\"period\":\"October\"}", RunTimeout, failureStopsRun: true);

        Assert.Equal(OrchestrationStatus.Completed, outcome.Status);
        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        var received = _fx.Smtp.Received.Skip(before).Single(m => m.Data.Contains("Invoices for October", StringComparison.Ordinal));
        Assert.Equal(new[] { "ap-team@demo.local", "requester@demo.local", "audit@demo.local" }, received.Recipients);
        Assert.Contains("The exception report for October is ready.", received.Data, StringComparison.Ordinal);
        Assert.DoesNotContain("audit@demo.local", received.Data, StringComparison.Ordinal);
        var call = _fx.Toolkit.Calls.Single(c => c.RunId == runId && c.NodeId == "after");
        Assert.Equal("https://x.test/3/true", call.Properties["Url"]);
        Assert.Contains(call.Properties["Body"], received.Data, StringComparison.Ordinal);
        Assert.Equal("Completed", await StatusOfAsync(runId));
        Assert.Equal("Sent", _fx.Store.StatusOf(runId, "send", 1));
    }

    /// <summary>For Each, then Send email in the body (the mockup's shape): one message per item, each with its own Message-Id and its own send record (NodeVisitCount separates the iterations).</summary>
    [Fact]
    public async Task ForEach_ThenSend_SendsOnePerItem()
    {
        var before = _fx.Smtp.Received.Count;
        var (runId, version) = await SeedAsync(
            "loop",
            new[]
            {
                N("loop", "loop.foreach", ("Source", "input"), ("Path", "owners")),
                N("send", EmailSendNodeExecutor.NodeType, ("ConnectionId", EmailSendHostFixture.ConnectionId.ToString("D")), ("To", "{{item.email}}"), ("Subject", "Open item for {{item.name}} ({{index}} of {{count}})"), ("Body", "Hello {{item.name}}")),
                N("end", "terminal"),
            },
            new[] { E("loop", "send", "OnSuccess"), E("send", "loop", "OnSuccess"), E("loop", "end", "Always") });

        var outcome = await _fx.Host.RunAsync(runId, version, "{\"owners\":[{\"name\":\"Ann\",\"email\":\"ann@demo.local\"},{\"name\":\"Bob\",\"email\":\"bob@demo.local\"},{\"name\":\"Cy\",\"email\":\"cy@demo.local\"}]}", RunTimeout, failureStopsRun: true);

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        var mine = _fx.Smtp.Received.Skip(before).Where(m => m.Data.Contains("Open item for", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, mine.Count);
        Assert.Equal(new[] { "ann@demo.local", "bob@demo.local", "cy@demo.local" }, mine.Select(m => m.Recipients.Single()).OrderBy(x => x));
        Assert.Equal(3, mine.Select(m => m.Data.Split("Message-Id: <")[1].Split('>')[0]).Distinct().Count());
        Assert.Equal(new[] { "Sent", "Sent", "Sent" }, new[] { 1, 2, 3 }.Select(v => _fx.Store.StatusOf(runId, "send", v)));
    }

    /// <summary>A failed send stops the run Failed (a System failure with the node's category), after exactly ONE connection, even though a hand-edited graph carries MaxAttempts.</summary>
    [Fact]
    public async Task FailedSend_StopsTheRun_AndIsNotRetried()
    {
        var (runId, version) = await SeedFailingAsync(continueOnFailure: false);
        var connectionsBefore = _fx.Smtp.Connections;
        var receivedBefore = _fx.Smtp.Received.Count;
        _fx.Smtp.RefuseData = true;
        RunOutcome outcome;
        try
        {
            outcome = await _fx.Host.RunAsync(runId, version, "{\"requesterEmail\":\"requester@demo.local\",\"period\":\"October\"}", RunTimeout, failureStopsRun: true);
        }
        finally
        {
            _fx.Smtp.RefuseData = false;
        }

        Assert.False(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.Equal("send", outcome.Output.FailedNodeId);
        Assert.Equal("ToolFailure", outcome.Output.FailureCategory);
        Assert.Contains("The mail server refused the message.", outcome.Output.FailureReason, StringComparison.Ordinal);
        Assert.Equal("Failed", await StatusOfAsync(runId));
        Assert.Equal(1, _fx.Smtp.Connections - connectionsBefore);
        Assert.Equal(receivedBefore, _fx.Smtp.Received.Count);
        Assert.DoesNotContain(_fx.Toolkit.Calls, c => c.RunId == runId);
        Assert.Equal("Failed", _fx.Store.StatusOf(runId, "send", 1));
    }

    /// <summary>"Continue and record the error": the run walks on with sent = false and the plain error available to the next step, and ends Completed.</summary>
    [Fact]
    public async Task ContinueAndRecordTheError_WalksOn_WithSentFalse()
    {
        var (runId, version) = await SeedFailingAsync(continueOnFailure: true);
        var connectionsBefore = _fx.Smtp.Connections;
        _fx.Smtp.RefuseData = true;
        RunOutcome outcome;
        try
        {
            outcome = await _fx.Host.RunAsync(runId, version, "{\"requesterEmail\":\"requester@demo.local\",\"period\":\"October\"}", RunTimeout, failureStopsRun: true);
        }
        finally
        {
            _fx.Smtp.RefuseData = false;
        }

        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.Equal("Completed", await StatusOfAsync(runId));
        var call = _fx.Toolkit.Calls.Single(c => c.RunId == runId && c.NodeId == "after");
        Assert.Equal("https://x.test/false", call.Properties["Url"]);
        Assert.Equal("The mail server refused the message.", call.Properties["Body"]);
        Assert.Equal(1, _fx.Smtp.Connections - connectionsBefore);
    }

    /// <summary>Seeds a run whose send step fails (a refused recipient) with or without continue-on-failure.</summary>
    /// <param name="continueOnFailure">The continue on failure.</param>
    /// <returns>The run and the version.</returns>
    /// <remarks>
    /// Steps: build a graph of start, the send step with an address the fake server refuses, and end; set the continue-on-failure property as asked; seed it.
    /// </remarks>
    private Task<(Guid RunId, Guid VersionId)> SeedFailingAsync(bool continueOnFailure)
    {
        var props = SendProps(("MaxAttempts", "5"), ("BackoffSeconds", "1")).Concat(continueOnFailure ? new[] { ("ContinueOnFailure", "true") } : Array.Empty<(string, string)>()).ToArray();
        return SeedAsync(
            "send",
            new[]
            {
                N("send", EmailSendNodeExecutor.NodeType, props),
                N("after", "toolkit.http", ("Url", "https://x.test/{{nodes.send.output.sent}}"), ("Body", "{{nodes.send.output.error}}")),
                N("end", "terminal"),
            },
            new[] { E("send", "after"), E("after", "end") });
    }

    /// <summary>An activity re-run after a recorded send (a crash re-run, the same run, node and NodeVisitCount) returns the recorded result and the server still holds ONE message.</summary>
    [Fact]
    public async Task ActivityRerun_AfterARecordedSend_DoesNotSendAgain()
    {
        var before = _fx.Smtp.Received.Count;
        var (runId, version) = await SeedAsync(
            "send",
            new[] { N("send", EmailSendNodeExecutor.NodeType, SendProps()), N("end", "terminal") },
            new[] { E("send", "end") });
        var outcome = await _fx.Host.RunAsync(runId, version, "{\"requesterEmail\":\"requester@demo.local\",\"period\":\"November\"}", RunTimeout, failureStopsRun: true);
        Assert.True(outcome.Output!.Succeeded, outcome.RawOutput);
        Assert.Single(_fx.Smtp.Received.Skip(before).Where(m => m.Data.Contains("Invoices for November", StringComparison.Ordinal)));

        var resolved = new Dictionary<string, string>
        {
            ["ConnectionId"] = EmailSendHostFixture.ConnectionId.ToString("D"),
            ["To"] = "ap-team@demo.local; requester@demo.local",
            ["Subject"] = "Invoices for November",
            ["Body"] = "The exception report for November is ready.",
        };
        var rerun = await _fx.Executor.ExecuteAsync(new NodeContext(runId, EmailSendHostFixture.TenantId, "send", EmailSendNodeExecutor.NodeType, resolved, 1, null, null), CancellationToken.None);

        Assert.Equal(NodeExecutionStatus.Succeeded, rerun.Status);
        using var document = JsonDocument.Parse(rerun.OutputPayloadJson!);
        Assert.True(document.RootElement.GetProperty("sent").GetBoolean());
        Assert.Single(_fx.Smtp.Received.Skip(before).Where(m => m.Data.Contains("Invoices for November", StringComparison.Ordinal)));
    }
}
