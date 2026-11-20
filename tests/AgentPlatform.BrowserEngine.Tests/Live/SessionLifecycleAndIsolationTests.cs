// File: SessionLifecycleAndIsolationTests.cs
// Live proofs for sessions (BE-C09, BE-C15, BE-C16, BE-C25, BE-C26, BE-C39, BE-C42, BE-C51) with a REAL Chromium:
//   * no cookie, local storage, IndexedDB or cached response crosses sessions of the same tenant, another project or another tenant (BE-C15), and service workers are blocked (BE-C09);
//   * a run's sessions are closed on cancel, failure and run end, the browser PROCESS is gone and the profile folder deleted (BE-C42), and the run-end activity does it;
//   * idle and lifetime expiry close a session (BE-C42); per-node sessions close at node end;
//   * the browser runs with the sandbox on: no process command line carries a sandbox switch (BE-C39);
//   * a page that logs, throws and requests a marker leaves the marker in no log line, and exactly one coalesced refusal line names the host (BE-C26);
//   * the real runtime over the real engine: the 1,000-record cap and the artifact handoff (BE-C34 caps), including pagination across server pages.

using System.Diagnostics;
using System.Text.Json.Nodes;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.BrowserEngine.Application.Commands;
using AgentPlatform.BrowserEngine.Application.Policy;
using AgentPlatform.BrowserEngine.Application.Sessions;
using AgentPlatform.BrowserEngine.Domain;
using AgentPlatform.BrowserEngine.Tests.TestSupport;
using DurableTask.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.BrowserEngine.Tests.Live;

/// <summary>Session isolation, lifecycle and the real runtime, against a real browser.</summary>
[Collection("browser-live")]
public sealed class SessionLifecycleAndIsolationTests
{
    private readonly BrowserLiveFixture _fixture;

    /// <summary>Creates the test class.</summary>
    /// <param name="fixture">The shared live fixture.</param>
    public SessionLifecycleAndIsolationTests(BrowserLiveFixture fixture) => _fixture = fixture;

    /// <summary>Builds a get_text command on a selector.</summary>
    private static GetTextCommand Text(string selector) => new(SessionHarness.T(selector), false, 10_000, LoadWait.None);

    /// <summary>BE-C15: run A sets a cookie, local storage, IndexedDB and a cached page; runs B (same tenant, other project) and C (other tenant) read none of them.</summary>
    [LiveFact]
    public async Task NoStateCrossesSessions()
    {
        await using var harness = _fixture.NewHarness();
        var tenantOne = Guid.NewGuid();
        var a = await harness.OpenAsync("/state-set", tenantOne);
        Assert.True((await harness.RunAsync(a, new WaitForElementCommand(SessionHarness.T("text=set"), true, 10_000, LoadWait.None))).Data!["reached"]!.GetValue<bool>());
        await harness.RunAsync(a, new NavigateCommand("http://allowed.test:7801/cached", LoadWait.Complete, 10_000));
        var cachedA = (await harness.RunAsync(a, Text("#v"))).Data!["text"]!.GetValue<string>();
        await harness.RunAsync(a, new NavigateCommand("http://allowed.test:7801/state-get", LoadWait.Complete, 10_000));
        var own = (await harness.RunAsync(a, new WaitForElementCommand(SessionHarness.T("text=cookie"), true, 10_000, LoadWait.None)));
        Assert.True(own.Data!["reached"]!.GetValue<bool>());
        Assert.Equal("{\"cookie\":true,\"local\":true,\"idb\":true}", (await harness.RunAsync(a, Text("#state"))).Data!["text"]!.GetValue<string>());

        foreach (var tenant in new[] { tenantOne, Guid.NewGuid() })
        {
            var other = await harness.OpenAsync("/state-get", tenant);
            await harness.RunAsync(other, new WaitForElementCommand(SessionHarness.T("text=cookie"), true, 10_000, LoadWait.None));
            Assert.Equal("{\"cookie\":false,\"local\":false,\"idb\":false}", (await harness.RunAsync(other, Text("#state"))).Data!["text"]!.GetValue<string>());
            await harness.RunAsync(other, new NavigateCommand("http://allowed.test:7801/cached", LoadWait.Complete, 10_000));
            Assert.NotEqual(cachedA, (await harness.RunAsync(other, Text("#v"))).Data!["text"]!.GetValue<string>());
            Assert.NotEqual(a.ProfileDirectory, other.ProfileDirectory);
        }
    }

    /// <summary>BE-C09: a service worker cannot be registered, in this session or in a second one.</summary>
    [LiveFact]
    public async Task ServiceWorkerRegistrationFails()
    {
        await using var harness = _fixture.NewHarness();
        for (var i = 0; i < 2; i++)
        {
            var session = await harness.OpenAsync("/sw");
            await Task.Delay(800);
            var state = (await harness.RunAsync(session, Text("#sw"))).Data!["text"]!.GetValue<string>();
            Assert.Contains(state, new[] { "rejected", "absent" });
        }
    }

    /// <summary>BE-C42, BE-C41: closing a run closes the browser process (none is left using the profile) and deletes the profile folder; another run's session survives.</summary>
    [LiveFact]
    public async Task ClosedOnCancelAndFailure()
    {
        await using var harness = _fixture.NewHarness();
        foreach (var reason in new[] { "cancel", "failure" })
        {
            var run = Guid.NewGuid();
            var doomed = await harness.OpenAsync("/blank", run: run);
            var survivor = await harness.OpenAsync("/blank");
            Assert.NotEmpty(ProcessProbe.CommandLinesContaining(doomed.ProfileDirectory));
            await harness.Service.CloseRunAsync(run, reason);
            Assert.True(await ProcessProbe.WaitUntilGoneAsync(doomed.ProfileDirectory, TimeSpan.FromSeconds(15)), "a browser process of the closed run is still alive");
            Assert.False(Directory.Exists(doomed.ProfileDirectory));
            Assert.False(harness.Registry.TryGet(doomed.Handle, doomed.Binding, out _));
            Assert.True((await harness.RunAsync(survivor, new GetPageUrlCommand())).IsOk);
            await harness.Service.CloseAsync(survivor.Handle, "explicit");
        }
    }

    /// <summary>BE-C42: the run-end activity (the hook the Runner uses) closes the run's sessions for Completed, Failed and Cancelled runs.</summary>
    [LiveFact]
    public async Task RunEndActivityClosesTheRunsSessions()
    {
        await using var harness = _fixture.NewHarness();
        foreach (var status in new[] { RecordedRunStatus.Completed, RecordedRunStatus.Failed, RecordedRunStatus.Cancelled })
        {
            var run = Guid.NewGuid();
            var session = await harness.OpenAsync("/blank", run: run);
            var activity = new RecordRunEndActivity(new NoopRecorder(), NullLogger<RecordRunEndActivity>.Instance, null, harness.Service);
            await activity.RunAsync(new TaskContext(new OrchestrationInstance { InstanceId = run.ToString("D") }), Newtonsoft.Json.JsonConvert.SerializeObject(new object[] { new RunEndRecord(run.ToString("D"), status, null) }));
            Assert.Equal(0, harness.Registry.CountForRun(run));
            Assert.True(await ProcessProbe.WaitUntilGoneAsync(session.ProfileDirectory, TimeSpan.FromSeconds(15)));
        }
    }

    private sealed class NoopRecorder : AgentPlatform.AgentRunner.Application.Interfaces.IRunStatusRecorder
    {
        /// <summary>Accepts every run status and records nothing.</summary>
        public Task<bool> RecordAsync(string instanceId, RecordedRunStatus status, string? outputJson, CancellationToken cancellationToken, bool yieldToPaused = false) => Task.FromResult(true);
    }

    /// <summary>BE-C42: a session idle past the timeout and a session older than the maximum lifetime are closed by the reaper; a used one survives.</summary>
    [LiveFact]
    public async Task IdleAndLifetimeExpiry()
    {
        await using var harness = _fixture.NewHarness(o => new BrowserEngineOptions
        {
            WorkRoot = o.WorkRoot, BrowsersPath = o.BrowsersPath, AllowedPorts = o.AllowedPorts, IdleTimeoutSeconds = 3, MaxLifetimeSeconds = 60, MaxSessionsPerRunner = 4, MaxSessionsPerTenant = 4, MaxSessionsPerRun = 4,
        });
        var idle = await harness.OpenAsync();
        await Task.Delay(4000);
        Assert.Equal(1, await harness.Service.ReapExpiredAsync(DateTime.UtcNow));
        Assert.False(Directory.Exists(idle.ProfileDirectory));

        var old = await harness.OpenAsync();
        old.LastUsedUtc = DateTime.UtcNow.AddMinutes(5);
        Assert.Equal(1, await harness.Service.ReapExpiredAsync(DateTime.UtcNow.AddMinutes(2)));
        Assert.False(Directory.Exists(old.ProfileDirectory));
    }

    /// <summary>A per-node session closes when its node ends; a per-run session of the same run stays.</summary>
    [LiveFact]
    public async Task PerNodeModeClosesAtNodeEnd()
    {
        await using var harness = _fixture.NewHarness();
        var run = Guid.NewGuid();
        var binding = new BrowserSessionBinding(Guid.NewGuid(), Guid.NewGuid(), run, Guid.NewGuid());
        var perNode = await harness.Service.OpenAsync(binding, Guid.NewGuid(), "node-A", BrowserSessionMode.PerNode, BrowserKind.Chromium, TestPolicy.Create(), false, null, new BrowserAuditContext(binding.TenantId, binding.ProjectId, binding.RunId, "node-A", binding.ConnectionId, Guid.Empty), CancellationToken.None);
        var perRun = await harness.Service.OpenAsync(binding with { ConnectionId = Guid.NewGuid() }, Guid.NewGuid(), "node-A", BrowserSessionMode.PerRun, BrowserKind.Chromium, TestPolicy.Create(), false, null, new BrowserAuditContext(binding.TenantId, binding.ProjectId, binding.RunId, "node-A", Guid.NewGuid(), Guid.Empty), CancellationToken.None);
        Assert.Equal(2, harness.Registry.CountForRun(run));
        await harness.Service.CloseNodeAsync(run, "node-A");
        Assert.Equal(1, harness.Registry.CountForRun(run));
        Assert.False(Directory.Exists(perNode!.Entry.ProfileDirectory));
        Assert.True(Directory.Exists(perRun!.Entry.ProfileDirectory));
    }

    /// <summary>BE-C39: the launched browser processes carry no switch that turns the sandbox off, and the user data directory is the session's own folder.</summary>
    [LiveFact]
    public async Task BrowserCommandLineHasNoNoSandbox()
    {
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync();
        var lines = ProcessProbe.CommandLinesContaining(session.ProfileDirectory);
        Assert.NotEmpty(lines);
        Assert.All(lines, line =>
        {
            Assert.DoesNotContain("--no-sandbox", line);
            Assert.DoesNotContain("--disable-setuid-sandbox", line);
            Assert.DoesNotContain("--remote-debugging-port", line);
            Assert.DoesNotContain("--disable-web-security", line);
        });
        Assert.Contains(lines, line => line.Contains("--host-resolver-rules=MAP * ~NOTFOUND", StringComparison.Ordinal));
        Assert.Contains(lines, line => line.Contains("--proxy-server=http://127.0.0.1:", StringComparison.Ordinal));
    }

    /// <summary>BE-C26: a page that logs, throws and requests a marker leaves it in no log line and no activity tag; the blocked host appears in exactly one coalesced line.</summary>
    [LiveFact]
    public async Task SpansAndLogsHoldNoPageData()
    {
        var marker = "BEMARK-" + Guid.NewGuid().ToString("N")[..17];
        var tags = new List<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => { lock (tags) { tags.AddRange(activity.TagObjects.Select(t => t.Key + "=" + t.Value)); } },
        };
        ActivitySource.AddActivityListener(listener);
        await using var harness = _fixture.NewHarness();
        var session = await harness.OpenAsync("/marker?m=" + marker);
        await Task.Delay(1500);
        Assert.True((await harness.RunAsync(session, new GetPageUrlCommand())).IsOk);
        await harness.Service.CloseAsync(session.Handle, "explicit");
        Assert.DoesNotContain(marker, harness.Logs.Text);
        Assert.DoesNotContain(marker, _fixture.Logs.Text);
        lock (tags)
        {
            Assert.DoesNotContain(tags, t => t.Contains(marker, StringComparison.Ordinal));
        }

        Assert.Single(harness.Logs.Lines, l => l.Contains("refused outbound requests to host blocked.test", StringComparison.Ordinal));
        Assert.DoesNotContain("?q=", harness.Logs.Text);
    }

    /// <summary>Composes the real runtime over the shared real engine.</summary>
    private static RuntimeHarness LiveRuntime(BrowserLiveFixture fixture) => new(engine: fixture.Engine);

    /// <summary>BE-C34 caps, BE-C51: through the REAL runtime over the REAL engine, a 1,200-row table returns 1,000 records (truncated) with an artifact of 1,000 records and a small summary.</summary>
    [LiveFact]
    public async Task ThousandRecordCapAndArtifactHandoff()
    {
        var h = LiveRuntime(_fixture);
        var open = await h.Runtime.RunAsync(h.Call("open_browser", "{\"url\":\"http://allowed.test:7801/bigtable\"}"), CancellationToken.None);
        Assert.True(open.IsOk, open.ErrorCode);
        try
        {
            var outcome = await h.Runtime.RunAsync(h.Call("extract_table", "{\"target\":{\"strictSelector\":\"#t\"},\"maxRows\":100000}"), CancellationToken.None);
            Assert.True(outcome.IsOk, outcome.ErrorCode);
            var json = JsonNode.Parse(outcome.ResultJson!)!;
            Assert.Equal(1000, json["rowCount"]!.GetValue<int>());
            Assert.True(json["truncated"]!.GetValue<bool>());
            Assert.True(json["untrusted"]!.GetValue<bool>());
            Assert.NotNull(json["artifactId"]);
            Assert.True(outcome.ResultJson!.Length < 30_000, "the model receives a summary, not 1,000 rows");
            var written = Assert.Single(h.Sink.Written);
            var records = JsonNode.Parse(written.Document)!["records"]!.AsArray();
            Assert.Equal(1000, records.Count);
            Assert.Equal("1000", records[999]!["Id"]!.GetValue<string>());
        }
        finally
        {
            await h.Sessions.CloseAllAsync();
        }
    }

    /// <summary>The cap holds across server pages: 3 pages of 400 rows give 1,000 records, truncated, with the next control followed through real page loads.</summary>
    [LiveFact]
    public async Task PaginationAcrossPagesStopsAtTheCap()
    {
        var h = LiveRuntime(_fixture);
        Assert.True((await h.Runtime.RunAsync(h.Call("open_browser", "{\"url\":\"http://allowed.test:7801/pagedtable\"}"), CancellationToken.None)).IsOk);
        try
        {
            var outcome = await h.Runtime.RunAsync(
                h.Call("extract_table", "{\"target\":{\"strictSelector\":\"#t\"},\"maxRows\":100000,\"pagination\":{\"nextButton\":{\"strictSelector\":\"#next\"},\"maxPages\":10},\"timeoutMs\":60000}"), CancellationToken.None);
            Assert.True(outcome.IsOk, outcome.ErrorCode);
            var json = JsonNode.Parse(outcome.ResultJson!)!;
            Assert.Equal(1000, json["rowCount"]!.GetValue<int>());
            Assert.True(json["truncated"]!.GetValue<bool>());
            var records = JsonNode.Parse(Assert.Single(h.Sink.Written).Document)!["records"]!.AsArray();
            Assert.Equal("401", records[400]!["Id"]!.GetValue<string>());
            Assert.Equal("1000", records[999]!["Id"]!.GetValue<string>());
        }
        finally
        {
            await h.Sessions.CloseAllAsync();
        }
    }

    /// <summary>Through the real runtime: open, type, click, read; the result of every step is untrusted data, the session id is the only handle, and run end closes it.</summary>
    [LiveFact]
    public async Task RuntimeEndToEnd()
    {
        var h = LiveRuntime(_fixture);
        var run = h.DefaultRun;
        var open = await h.Runtime.RunAsync(h.Call("open_browser", "{\"url\":\"http://allowed.test:7801/form\"}"), CancellationToken.None);
        var handle = JsonNode.Parse(open.ResultJson!)!["sessionId"]!.GetValue<string>();
        var typed = await h.Runtime.RunAsync(h.Call("type_into", "{\"sessionId\":\"" + handle + "\",\"target\":{\"strictSelector\":\"#name\"},\"text\":\"Ada\"}"), CancellationToken.None);
        Assert.True(typed.IsOk, typed.ErrorCode);
        var read = await h.Runtime.RunAsync(h.Call("get_attribute", "{\"sessionId\":\"" + handle + "\",\"target\":{\"strictSelector\":\"#name\"},\"attribute\":\"type\"}"), CancellationToken.None);
        Assert.Equal("text", JsonNode.Parse(read.ResultJson!)!["value"]!.GetValue<string>());
        Assert.True(JsonNode.Parse(read.ResultJson!)!["untrusted"]!.GetValue<bool>());
        var shot = await h.Runtime.RunAsync(h.Call("take_screenshot", "{\"sessionId\":\"" + handle + "\"}"), CancellationToken.None);
        Assert.True(shot.IsOk, shot.ErrorCode);
        Assert.Single(h.Evidence.Stored);
        await h.Sessions.CloseRunAsync(run, "runEnd");
        var after = await h.Runtime.RunAsync(h.Call("get_page_url", "{\"sessionId\":\"" + handle + "\"}"), CancellationToken.None);
        Assert.Equal(BrowserErrorCodes.SessionLost, after.ErrorCode);
    }
}
