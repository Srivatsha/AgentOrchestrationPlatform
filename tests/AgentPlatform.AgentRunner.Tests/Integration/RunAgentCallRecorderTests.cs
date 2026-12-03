// File: RunAgentCallRecorderTests.cs
// build-agents-as-tools (queue step 17.1b-1). The REAL SqlRunAgentCallRecorder against the real execution.RunAgentCalls table of OwnerTest (migration 0086), with real agents of the fixed Test Main tenant:
//   * the write pattern: INSERT as working, ONE conditional UPDATE to a terminal state, a refused call INSERTed directly as refused with its code; a second finish of a terminal row changes nothing;
//   * the retry pattern: ClearAsync removes the node's rows (parent and child in one statement) so a retried attempt writes its own again without a conflict;
//   * best effort: a write the table refuses (a depth above 3, a missing run, a bad code) is logged and never throws;
//   * the kind rows: every Available row of the real ref.AgentKinds table has an adapter in the real composition (the start-up check), and the check fails for a row that has none.
// Rows are removed with their run (ON DELETE CASCADE); the runs are removed by the ambient row set.

namespace AgentPlatform.AgentRunner.Tests.Integration;

using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;
using static AgentPlatform.AgentRunner.Tests.TestSupport.DelegationRig;

/// <summary>The call-row writer and the kind check against OwnerTest; see the file header.</summary>
public sealed class RunAgentCallRecorderTests
{
    private static SqlRunAgentCallRecorder Recorder() => new(SqlTestSupport.ConnectionString, NullLogger<SqlRunAgentCallRecorder>.Instance);

    private static AgentCallStart Start(Guid runId, Guid tenantId, Guid agentId, Guid versionId, Guid callId, Guid? parent, int depth) =>
        new(runId, "n1", callId, parent, tenantId, null, agentId, versionId, "Reasoning", depth, DateTime.UtcNow);

    /// <summary>Insert as working, one terminal update, the terminal row never changes again; a refused call is inserted as refused; a clear then rewrite works (the retry pattern); bad writes never throw.</summary>
    [Fact]
    public async Task TheWritePattern_AndTheRetryPattern_Work_OnTheRealTable()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var agent = await rig.CreateAgentAsync("solo");
        var runId = await rig.NewRunAsync();
        var recorder = Recorder();
        var root = Guid.NewGuid();
        var child = Guid.NewGuid();
        var refused = Guid.NewGuid();

        await recorder.StartAsync(Start(runId, rig.World.TenantId, agent.AgentId, agent.VersionId, root, null, 0), default);
        await recorder.StartAsync(Start(runId, rig.World.TenantId, agent.AgentId, agent.VersionId, child, root, 1), default);
        await recorder.RecordRefusedAsync(Start(runId, rig.World.TenantId, agent.AgentId, agent.VersionId, refused, root, 1), "DELEGATION_CYCLE", default);
        var working = await RowsAsync(runId, "n1");
        Assert.Equal(new[] { "refused", "working", "working" }, working.Select(r => r.State).OrderBy(s => s, StringComparer.Ordinal).ToArray());
        Assert.False(working.Single(r => r.CallId == child).HasEnded);
        Assert.True(working.Single(r => r.CallId == refused).HasEnded);
        Assert.Equal("DELEGATION_CYCLE", working.Single(r => r.CallId == refused).RefusalCode);

        await recorder.FinishAsync(new AgentCallFinish(runId, "n1", child, "completed", null, 100, 50, 0.0123m, DateTime.UtcNow), default);
        await recorder.FinishAsync(new AgentCallFinish(runId, "n1", child, "failed", "AGAIN", 1, 1, 9m, DateTime.UtcNow), default); // a terminal row is never changed again
        var done = (await RowsAsync(runId, "n1")).Single(r => r.CallId == child);
        Assert.Equal(("completed", null, 100, 50, 0.0123m), (done.State, done.RefusalCode, done.InputTokens, done.OutputTokens, done.Cost));
        Assert.True(done.HasEnded);

        // A write the table refuses (depth 4) or a code that is not an upper-case code is logged and swallowed; the code is dropped, not stored as free text.
        await recorder.StartAsync(Start(runId, rig.World.TenantId, agent.AgentId, agent.VersionId, Guid.NewGuid(), root, 4), default);
        await recorder.RecordRefusedAsync(Start(runId, rig.World.TenantId, agent.AgentId, agent.VersionId, Guid.NewGuid(), root, 1), "free text, not a code", default);
        Assert.Equal(4, (await RowsAsync(runId, "n1")).Count);
        Assert.Contains(await RowsAsync(runId, "n1"), r => r.State == "refused" && r.RefusalCode is null);

        // The retry pattern: clear the node's rows (parent and children together), then write again without conflict.
        await recorder.ClearAsync(runId, "n1", default);
        Assert.Empty(await RowsAsync(runId, "n1"));
        await recorder.StartAsync(Start(runId, rig.World.TenantId, agent.AgentId, agent.VersionId, root, null, 0), default);
        Assert.Single(await RowsAsync(runId, "n1"));
    }

    /// <summary>The kind table is data and the code keeps only what executes: every Available row of the real ref.AgentKinds has an adapter in the real composition, and a row without one is reported.</summary>
    [Fact]
    public async Task EveryAvailableRow_OfTheRealKindTable_HasAnAdapter()
    {
        await using var rig = await DelegationRig.CreateAsync();
        var kinds = await rig.Provider.GetRequiredService<IAgentKindReader>().ListAsync(default);
        var registry = rig.Provider.GetRequiredService<AgentCallTransportRegistry>();

        Assert.Contains(kinds, k => k.KindCode == "Reasoning" && k.IsAvailable);
        Assert.Empty(AgentKindAdapterStartupCheck.Missing(kinds, registry));
        Assert.Equal(new[] { "Reasoning" }, registry.Kinds);
        Assert.Equal(new[] { "Deterministic", "External" }, AgentKindAdapterStartupCheck.Missing(
            kinds.Select(k => k with { IsAvailable = true }), registry).OrderBy(k => k, StringComparer.Ordinal).ToArray());
    }
}
