// File: DelegateReadOnlyRunTimeTests.cs
// build-agents-as-tools (queue step 17.1b-1, revision 1, Security review R1). Unit tests of the run-time read-only check of the Local transport adapter (defence in depth: the publish-time check can be out of date or
// bypassed by data). No database and no model: a pre-loaded callee, an in-memory call scope, and a Harness double that fails the test if it is ever reached.
//   * IsReadOnlyAtRunTime: no write tool and no write capability action is read-only; either one is not;
//   * CallAsync refuses a callee with a pinned Write tool with DELEGATE_NOT_READ_ONLY (state refused) and never reaches the Harness (no model call for the callee);
//   * the fail-closed audit default: a Granted record throws, a refusal is dropped.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentContracts;
using AgentPlatform.AgentHarness.Application.Dtos;
using AgentPlatform.AgentHarness.Application.Interfaces;
using AgentPlatform.AgentHarness.Application.Models;
using AgentPlatform.AgentRunner.Infrastructure.AgentCalls;
using AgentPlatform.AgentRunner.Infrastructure.AgentInvoke;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;
using static AgentPlatform.AgentRunner.Tests.TestSupport.AgentInvokeTestSupport;

/// <summary>The run-time read-only check; see the file header.</summary>
public sealed class DelegateReadOnlyRunTimeTests
{
    /// <summary>A Harness that must never be reached.</summary>
    private sealed class UnreachableHarness : IAgentHarness
    {
        public int Calls { get; private set; }

        public Task<HarnessResult> RunTurnAsync(HarnessRequest request, CancellationToken ct)
        {
            Calls++;
            throw new InvalidOperationException("The callee must not run.");
        }
    }

    private sealed class NoRecorder : IRunAgentCallRecorder
    {
        public Task ClearAsync(Guid runId, string nodeId, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StartAsync(AgentCallStart start, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task FinishAsync(AgentCallFinish finish, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RecordRefusedAsync(AgentCallStart start, string refusalCode, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private static PinnedTool Tool(ToolSideEffect sideEffect) => new(new ToolVersionDefinition(
        Guid.NewGuid(), Guid.NewGuid(), null, "lookup", "d", 1, DefinitionStatus.Published,
        "HttpApi", "{\"method\":\"GET\",\"url\":\"https://api.github.com/x\"}", QuerySchema, sideEffect,
        "HttpApi", "search", Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, "rv",
        OperationStatus: "Available", ConnectorHasAvailableOperation: true));

    private static PinnedAgent Callee(Guid agentId, Guid versionId, params PinnedTool[] tools) => new(
        new AgentVersionDefinition(versionId, agentId, null, "callee", 1, DefinitionStatus.Published, "instructions", null, 6, 8000, Guid.NewGuid(), null, DateTime.UtcNow, null, Array.Empty<Guid>(), "0000000000000000"),
        tools, new AgentToolCallLimits(8, 32));

    private static CapabilityAction Action(bool write) => new("act", "d", "{\"type\":\"object\"}", "browser", write ? "click" : "get_text", write, null, null, null, null, null, null);

    /// <summary>No write tool and no write action is read-only; a write tool or a write action is not.</summary>
    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    public void IsReadOnlyAtRunTime_ChecksToolsAndPlannedActions(bool writeTool, bool writeAction, bool expected)
    {
        var agent = Callee(Guid.NewGuid(), Guid.NewGuid(), Tool(writeTool ? ToolSideEffect.Write : ToolSideEffect.ReadOnly));
        var plan = new CapabilityPlan(new[] { Action(writeAction), });

        Assert.Equal(expected, LocalAgentCallTransport.IsReadOnlyAtRunTime(agent, plan));
    }

    /// <summary>A planned plan with only read actions (or none) is read-only.</summary>
    [Fact]
    public void IsReadOnlyAtRunTime_AReadActionOrNone_IsReadOnly()
    {
        var agent = Callee(Guid.NewGuid(), Guid.NewGuid());

        Assert.True(LocalAgentCallTransport.IsReadOnlyAtRunTime(agent, CapabilityPlan.Empty));
        Assert.True(LocalAgentCallTransport.IsReadOnlyAtRunTime(agent, new CapabilityPlan(new[] { Action(false) })));
    }

    /// <summary>A callee with a pinned Write tool is refused DELEGATE_NOT_READ_ONLY (state refused) and the Harness (the callee's model) is never reached.</summary>
    [Fact]
    public async Task ACalleeWithAWriteTool_IsRefused_AndTheHarnessIsNeverReached()
    {
        var harness = new UnreachableHarness();
        var services = new ServiceCollection().BuildServiceProvider();
        var transport = new LocalAgentCallTransport(services, new PinnedAgentLoader(services.GetRequiredService<IServiceScopeFactory>()), harness, Options.Create(new AgentDelegationOptions()), NullLogger<LocalAgentCallTransport>.Instance);
        var card = AgentCard.Create(Guid.NewGuid(), Guid.NewGuid(), "Writer", 1, AgentKinds.Reasoning, "Writes.", QuerySchema, "{\"type\":\"object\"}");
        var scope = new DelegationStepScope(Guid.NewGuid(), null, Guid.NewGuid(), "agent1", 3, new StepAllowance(20, 50), new NoRecorder(), new UnavailableAgentDelegationAudit());
        scope.LoadedAgents[card.AgentVersionId] = Callee(card.AgentId, card.AgentVersionId, Tool(ToolSideEffect.Write));
        var caller = new DelegationPosition(new[] { new DelegationLink(Guid.NewGuid(), Guid.NewGuid()) }, 0, Guid.NewGuid(), "lead", 1);

        var result = await transport.CallAsync(new AgentCallRequest(scope, caller, Guid.NewGuid(), "tc1", card, "{\"q\":\"x\"}", new HarnessUsageTally()), default);

        Assert.Equal((AgentCallStates.Refused, DelegationCodes.NotReadOnly), (result.State, result.RefusalCode));
        Assert.Equal(0, harness.Calls);
    }

    /// <summary>A callee that declares capabilities which cannot be planned (here the runner has no capability planner) cannot be shown read-only: it is refused with the distinct DELEGATE_UNVERIFIED (not the not-read-only code) and the Harness is never reached (fail closed).</summary>
    [Fact]
    public async Task ACalleeWhoseCapabilitiesCannotBePlanned_IsRefusedUnverified_AndTheHarnessIsNeverReached()
    {
        var harness = new UnreachableHarness();
        var builder = new AgentRunBuilder(new RecordingConnectorRegistry(), new RecordingSessionProvider(), NullLogger.Instance);
        var services = new ServiceCollection().AddSingleton(builder).BuildServiceProvider();
        var transport = new LocalAgentCallTransport(services, new PinnedAgentLoader(services.GetRequiredService<IServiceScopeFactory>()), harness, Options.Create(new AgentDelegationOptions()), NullLogger<LocalAgentCallTransport>.Instance);
        var card = AgentCard.Create(Guid.NewGuid(), Guid.NewGuid(), "Browser", 1, AgentKinds.Reasoning, "Browses.", QuerySchema, "{\"type\":\"object\"}");
        var scope = new DelegationStepScope(Guid.NewGuid(), null, Guid.NewGuid(), "agent1", 3, new StepAllowance(20, 50), new NoRecorder(), new UnavailableAgentDelegationAudit());
        var version = Callee(card.AgentId, card.AgentVersionId).Version with { Capabilities = new[] { new CapabilityDeclaration("browser", Guid.NewGuid(), new[] { "get_text" }) } };
        scope.LoadedAgents[card.AgentVersionId] = new PinnedAgent(version, Array.Empty<PinnedTool>(), new AgentToolCallLimits(8, 32));
        var caller = new DelegationPosition(new[] { new DelegationLink(Guid.NewGuid(), Guid.NewGuid()) }, 0, Guid.NewGuid(), "lead", 1);

        var result = await transport.CallAsync(new AgentCallRequest(scope, caller, Guid.NewGuid(), "tc1", card, "{\"q\":\"x\"}", new HarnessUsageTally()), default);

        Assert.Equal((AgentCallStates.Refused, DelegationCodes.Unverified), (result.State, result.RefusalCode));
        Assert.Equal("DELEGATE_UNVERIFIED", DelegationCodes.Unverified);
        Assert.Equal(0, harness.Calls);
    }

    /// <summary>The default audit of a host with no platform audit fails closed: a grant throws (so nothing is called unaudited); a refusal is dropped.</summary>
    [Fact]
    public async Task TheDefaultAudit_FailsClosedOnAGrant_AndDropsARefusal()
    {
        var audit = new UnavailableAgentDelegationAudit();
        AgentDelegationAuditRecord Record(string? refusal) => new(Guid.NewGuid(), null, Guid.NewGuid(), "agent1", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), AgentKinds.Reasoning, 1, refusal);

        await Assert.ThrowsAsync<InvalidOperationException>(() => audit.RecordAsync(Record(null), default));
        await audit.RecordAsync(Record("DELEGATION_CYCLE"), default);
    }
}
