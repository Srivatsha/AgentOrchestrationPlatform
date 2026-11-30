// File: AgentToolCallCapsRunTests.cs
// Tool-call caps at run time (build-agent-tool-calling, C5 and the replay requirement), through the REAL composition
// root, executor, Harness, pinned tool binding, loader and Agent Catalog on SQL Server, with the scripted fake provider
// and a recording connector (so a refused call is proven never to reach it):
//   * a pinned version's per-node cap limits how many tool calls are dispatched in one node execution;
//   * a run keeps the caps of the version it pinned: re-running the node (what a DTF replay does) after a NEWER version with
//     different caps is published (higher or lower) gives the same outcome for the pinned version;
//   * the executor enforces the lower of the version's cap and the tenant's CURRENT maximum, without editing any version;
//   * another tenant's maximum has no effect.
// The per-response cap over real provider wire formats is in AgentToolCallingGoldenPathTests.
// Queue step 16: runs in the fixed Test Main tenant (AgentInvokeTestSupport.CreateWorldAsync) as its fixed Maker and Checker; every name it creates carries the tst- prefix.

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

using System.Text.Json;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Tests.TestSupport;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ISessionProvider = AgentPlatform.AgentRuntime.Application.Interfaces.ISessionProvider;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>Run-time enforcement of per-version caps under the tenant maximum; see the file header.</summary>
public sealed class AgentToolCallCapsRunTests
{
    private const string GetConfig = "{\"method\":\"GET\",\"url\":\"https://api.github.com/search/repositories\"}";

    /// <summary>The pieces of one test.</summary>
    private sealed class Rig : IAsyncDisposable
    {
        public required World World { get; init; }

        public required AgentInvokeNodeExecutor Executor { get; init; }

        public required RecordingConnectorRegistry Registry { get; init; }

        public required ServiceProvider Provider { get; init; }

        /// <summary>The Test Settings lock, held by a rig whose test changes the tenant maximum; null for a rig in Test Main.</summary>
        public SqlTestSupport.RowSet? Hold { get; init; }

        /// <summary>The unique name of the tool the rig's agent pins (set by AgentAsync); the scripted call names it.</summary>
        public string ToolName { get; set; } = string.Empty;

        /// <summary>Disposes the container, then releases the Test Settings lock when held (its reset removes the tenant agent settings row the test wrote).</summary>
        /// <returns>A task that completes when everything is released.</returns>
        /// <remarks>Steps: 1. Dispose the container. 2. Dispose the lock-holding row set, which purges the rows, resets the tenant and releases the lock.</remarks>
        public async ValueTask DisposeAsync()
        {
            await Provider.DisposeAsync();
            if (Hold is not null)
            {
                await Hold.DisposeAsync();
            }
        }
    }

    /// <summary>Builds the real composition with a recording connector registry and session provider.</summary>
    /// <param name="settingsLock">True for a test that changes the tenant maximum: the rig then lives in Test Settings under its lock, because the maximum is tenant-wide.</param>
    /// <returns>The rig.</returns>
    /// <remarks>Steps: 1. Optionally lock Test Settings and use its world, else use the Test Main world. 2. Compose the real services with the recording doubles.</remarks>
    private static async Task<Rig> BuildRigAsync(bool settingsLock = false)
    {
        var held = settingsLock ? await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestSettings) : null;
        var world = held is null ? await CreateWorldAsync() : await CreateLockedWorldAsync(held);
        var registry = new RecordingConnectorRegistry();
        var provider = BuildProvider(
            BuildConfiguration("http://localhost:1"),
            services =>
            {
                services.AddSingleton<IConnectorRegistry>(registry);
                services.AddSingleton<ISessionProvider>(new RecordingSessionProvider());
            });
        return new Rig
        {
            World = world,
            Executor = provider.GetServices<INodeExecutor>().OfType<AgentInvokeNodeExecutor>().Single(),
            Registry = registry,
            Provider = provider,
            Hold = held
        };
    }

    /// <summary>The scripted line that makes the fake model call a tool again after every result (until the iteration ceiling).</summary>
    private static string RepeatingDirective(string toolName) =>
        "FAKE_TOOL_CALL: " + JsonSerializer.Serialize(new { name = toolName, arguments = new { q = "x" }, repeat = true });

    /// <summary>Runs the node once and returns (result, succeeded calls, refused calls).</summary>
    private static async Task<(NodeResult Result, int Succeeded, int Refused)> RunAsync(Rig rig, Guid agentId, Guid versionId)
    {
        var runId = await SeedRunAsync(rig.World.TenantId);
        var result = await rig.Executor.ExecuteAsync(
            Context(runId, rig.World.TenantId, agentId, versionId, "Go.\n" + RepeatingDirective(rig.ToolName)), CancellationToken.None);
        var calls = JsonDocument.Parse(result.OutputPayloadJson!).RootElement.GetProperty("toolCalls").EnumerateArray().ToList();
        return (result, calls.Count(c => c.GetProperty("outcome").GetString() == "succeeded"), calls.Count(c => c.GetProperty("outcome").GetString() == "refused"));
    }

    /// <summary>Creates the lookup tool and a published agent version with the given caps and iteration ceiling.</summary>
    private static async Task<(Guid AgentId, Guid VersionId, Guid ToolVersion)> AgentAsync(Rig rig, AgentToolCallLimits caps, int maxIterations)
    {
        var (toolId, toolVersion) = await CreateToolAsync(rig.World, "lookup_items", GetConfig, QuerySchema);
        rig.ToolName = NameOf(toolId);
        var (agentId, versionId) = await CreateAgentAsync(rig.World, "You are a helper.", null, maxIterations, 8000, new[] { toolVersion }, caps: caps);
        return (agentId, versionId, toolVersion);
    }

    /// <summary>The per-node cap of the pinned version limits how many calls are dispatched; later calls are refused as tool_limit_exceeded and never reach the connector.</summary>
    [Fact]
    public async Task PerNodeCap_LimitsDispatchedCalls_AndRefusedCallsNeverReachTheConnector()
    {
        await using var rig = await BuildRigAsync();
        var (agentId, versionId, _) = await AgentAsync(rig, new AgentToolCallLimits(1, 3), maxIterations: 8);

        var (result, succeeded, refused) = await RunAsync(rig, agentId, versionId);

        Assert.Equal(3, succeeded);
        Assert.True(refused >= 1);
        Assert.Equal(3, rig.Registry.Connector.Invocations.Count);
        Assert.Contains("tool_limit_exceeded", result.OutputPayloadJson);
    }

    /// <summary>The caps are data on the version, not the old fixed 8 and 32: a cap of 12 allows 12 dispatched calls (the iteration ceiling is higher here).</summary>
    [Fact]
    public async Task CapsAreDataOnTheVersion_NotTheOldFixedConstants()
    {
        await using var rig = await BuildRigAsync(settingsLock: true);
        await SetTenantMaximumAsync(rig.World, 20, 100);
        var (agentId, versionId, _) = await AgentAsync(rig, new AgentToolCallLimits(12, 12), maxIterations: 14);

        var (_, succeeded, _) = await RunAsync(rig, agentId, versionId);

        Assert.Equal(12, succeeded);
        Assert.Equal(12, rig.Registry.Connector.Invocations.Count);
    }

    /// <summary>
    /// Replay: a run keeps the caps of the version it pinned. After a NEWER version with HIGHER caps is published, re-running the node
    /// pinned to the old version (what a resumed DTF run does) still stops at the old cap; the new version runs with its own.
    /// </summary>
    [Fact]
    public async Task ResumedRun_KeepsItsPinnedVersionCaps_AfterANewerVersionWithHigherCapsIsPublished()
    {
        await using var rig = await BuildRigAsync(settingsLock: true);
        await SetTenantMaximumAsync(rig.World, 20, 100);
        var (agentId, v1, toolVersion) = await AgentAsync(rig, new AgentToolCallLimits(2, 3), maxIterations: 8);
        var before = await RunAsync(rig, agentId, v1);
        var v2 = await PublishNextVersionAsync(rig.World, agentId, "Newer instructions.", new[] { toolVersion }, new AgentToolCallLimits(10, 50));

        var replayed = await RunAsync(rig, agentId, v1);
        var newer = await RunAsync(rig, agentId, v2);

        Assert.Equal(3, before.Succeeded);
        Assert.Equal(before.Succeeded, replayed.Succeeded);
        Assert.Equal(before.Refused, replayed.Refused);
        Assert.Equal(5, newer.Succeeded);
    }

    /// <summary>Replay with a newer version carrying LOWER caps: the pinned old version is not tightened by it.</summary>
    [Fact]
    public async Task ResumedRun_IsNotTightenedByANewerVersionWithLowerCaps()
    {
        await using var rig = await BuildRigAsync();
        var (agentId, v1, toolVersion) = await AgentAsync(rig, new AgentToolCallLimits(4, 4), maxIterations: 6);
        await PublishNextVersionAsync(rig.World, agentId, "Stricter.", new[] { toolVersion }, new AgentToolCallLimits(1, 1));

        var replayed = await RunAsync(rig, agentId, v1);

        Assert.Equal(4, replayed.Succeeded);
    }

    /// <summary>The executor enforces the lower of the version's cap and the tenant's CURRENT maximum, and the stored version is not edited.</summary>
    [Fact]
    public async Task TenantMaximumLoweredLater_TightensTheRun_WithoutEditingTheVersion()
    {
        await using var rig = await BuildRigAsync(settingsLock: true);
        var (agentId, versionId, _) = await AgentAsync(rig, new AgentToolCallLimits(4, 5), maxIterations: 8);
        Assert.Equal(5, (await RunAsync(rig, agentId, versionId)).Succeeded);

        await SetTenantMaximumAsync(rig.World, 2, 2);
        var tightened = await RunAsync(rig, agentId, versionId);

        Assert.Equal(2, tightened.Succeeded);
        var stored = await rig.World.Author.AgentReader.GetVersionAsync(rig.World.TenantId, versionId, default);
        Assert.Equal((4, 5), (stored!.MaxToolCallsPerResponse, stored.MaxToolCallsPerNode));
    }

    /// <summary>Another tenant's maximum has no effect on this tenant's run.</summary>
    [Fact]
    public async Task AnotherTenantsMaximum_DoesNotAffectTheRun()
    {
        await using var rig = await BuildRigAsync();
        await using var settings = await SqlTestSupport.RowSet.LockAsync(FixedTestData.TestSettings);
        var other = await CreateLockedWorldAsync(settings);
        await SetTenantMaximumAsync(other, 1, 1);
        var (agentId, versionId, _) = await AgentAsync(rig, new AgentToolCallLimits(4, 4), maxIterations: 6);

        var result = await RunAsync(rig, agentId, versionId);

        Assert.Equal(4, result.Succeeded);
    }
}
