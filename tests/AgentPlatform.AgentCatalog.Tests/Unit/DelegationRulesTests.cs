// File: DelegationRulesTests.cs
// build-agents-as-tools (queue step 17.1b-1). Pure unit tests, no database, of the delegation rules that live in Domain and Application:
//   * DelegationGraph: the read-only walk (direct write tool, direct write capability, a write reached through a delegate, anything that can ask a person, a version missing from the snapshot,
//     a loop in the data), the cycle check and the depth count;
//   * AgentKinds: the HasRuntime pattern (every available kind has a runtime) and which kinds may be saved;
//   * AgentCard: built from a published, schema-complete version, equal to the tool schema offered to the model, refused for a draft or a missing schema, with a provider-safe generated tool name;
//   * the tenant depth setting (1 to 3 accepted; 0, negatives and 4 refused with a stable code, and nothing is stored when refused).

using AgentPlatform.AgentCatalog.Application.Delegation;
using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Unit;

/// <summary>Unit tests of the delegation graph rules, kinds, Agent Card and depth setting; see the file header.</summary>
public sealed class DelegationRulesTests
{
    private static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static DelegationGraphNode Node(int n, int[]? delegates = null, bool writeTool = false, bool writeCapability = false, bool asksPerson = false) =>
        new(Id(n), Id(1000 + n), (delegates ?? Array.Empty<int>()).Select(Id).ToArray(), writeTool, writeCapability, asksPerson);

    private static IReadOnlyDictionary<Guid, DelegationGraphNode> Graph(params DelegationGraphNode[] nodes) => nodes.ToDictionary(n => n.VersionId);

    // ------------------------------------------------------------------ read-only walk

    /// <summary>A callee with a write tool is refused as a write tool.</summary>
    [Fact]
    public void ReadOnly_CalleeWithWriteTool_IsRefused()
    {
        var finding = DelegationGraph.FindNotReadOnly(Graph(Node(1, writeTool: true)), Id(1));

        Assert.Equal(new NotReadOnlyFinding(Id(1), NotReadOnlyReason.WriteTool), finding);
    }

    /// <summary>A callee with a write capability is refused as a write capability.</summary>
    [Fact]
    public void ReadOnly_CalleeWithWriteCapability_IsRefused()
    {
        var finding = DelegationGraph.FindNotReadOnly(Graph(Node(1, writeCapability: true)), Id(1));

        Assert.Equal(NotReadOnlyReason.WriteCapability, finding!.Reason);
    }

    /// <summary>A write reached two levels down through the callee's own delegates is found, and names the version at fault.</summary>
    [Fact]
    public void ReadOnly_WriteReachedThroughDelegates_IsFound()
    {
        var graph = Graph(Node(1, new[] { 2 }), Node(2, new[] { 3 }), Node(3, writeTool: true));

        var finding = DelegationGraph.FindNotReadOnly(graph, Id(1));

        Assert.Equal(new NotReadOnlyFinding(Id(3), NotReadOnlyReason.WriteTool), finding);
    }

    /// <summary>The generic "can ask a person" hook refuses a callee that sets it, so a future step type is covered without a new rule.</summary>
    [Fact]
    public void ReadOnly_AnythingThatCanAskAPerson_IsRefused()
    {
        var finding = DelegationGraph.FindNotReadOnly(Graph(Node(1, new[] { 2 }), Node(2, asksPerson: true)), Id(1));

        Assert.Equal(new NotReadOnlyFinding(Id(2), NotReadOnlyReason.AsksPerson), finding);
    }

    /// <summary>A graph of read-only versions is accepted, including a loop (the walk ends: each version is visited once).</summary>
    [Fact]
    public void ReadOnly_ReadOnlyGraphWithALoop_IsAcceptedAndTerminates()
    {
        var graph = Graph(Node(1, new[] { 2 }), Node(2, new[] { 3 }), Node(3, new[] { 1, 2 }));

        Assert.Null(DelegationGraph.FindNotReadOnly(graph, Id(1)));
    }

    /// <summary>A version that is missing from the snapshot cannot be shown to be read-only, so it fails closed.</summary>
    [Fact]
    public void ReadOnly_MissingVersion_FailsClosed()
    {
        var finding = DelegationGraph.FindNotReadOnly(Graph(Node(1, new[] { 9 })), Id(1));

        Assert.Equal(new NotReadOnlyFinding(Id(9), NotReadOnlyReason.Unchecked), finding);
    }

    // ------------------------------------------------------------------ cycle and depth

    /// <summary>A to B to C to A is a cycle; a diamond (A to B and C, both to D) is not.</summary>
    [Fact]
    public void Cycle_IsDetected_AndADiamondIsNot()
    {
        Assert.True(DelegationGraph.HasCycle(Graph(Node(1, new[] { 2 }), Node(2, new[] { 3 }), Node(3, new[] { 1 })), Id(1)));
        Assert.False(DelegationGraph.HasCycle(Graph(Node(1, new[] { 2, 3 }), Node(2, new[] { 4 }), Node(3, new[] { 4 }), Node(4)), Id(1)));
    }

    /// <summary>Depth counts levels below the lead: none is 0, one callee is 1, a chain of three below is 3, four below is 4, and a cycle has no depth (-1).</summary>
    [Fact]
    public void Depth_CountsLevelsBelowTheLead()
    {
        Assert.Equal(0, DelegationGraph.MaxDepth(Graph(Node(1)), Id(1)));
        Assert.Equal(1, DelegationGraph.MaxDepth(Graph(Node(1, new[] { 2 }), Node(2)), Id(1)));
        Assert.Equal(3, DelegationGraph.MaxDepth(Graph(Node(1, new[] { 2 }), Node(2, new[] { 3 }), Node(3, new[] { 4 }), Node(4)), Id(1)));
        Assert.Equal(4, DelegationGraph.MaxDepth(Graph(Node(1, new[] { 2 }), Node(2, new[] { 3 }), Node(3, new[] { 4 }), Node(4, new[] { 5 }), Node(5)), Id(1)));
        Assert.Equal(-1, DelegationGraph.MaxDepth(Graph(Node(1, new[] { 2 }), Node(2, new[] { 1 })), Id(1)));
    }

    /// <summary>The longest branch decides the depth, and a shared callee is counted once (a diamond is depth 2).</summary>
    [Fact]
    public void Depth_LongestBranchWins()
    {
        var graph = Graph(Node(1, new[] { 2, 3 }), Node(2, new[] { 4 }), Node(3, new[] { 4 }), Node(4), Node(5));

        Assert.Equal(2, DelegationGraph.MaxDepth(graph, Id(1)));
    }

    // ------------------------------------------------------------------ kinds

    private static readonly AgentKindInfo[] SeededKinds =
    {
        new("Reasoning", "Reasoning agent", "d", true, 10),
        new("Deterministic", "Rule agent", "d", false, 20),
        new("External", "External agent", "d", false, 30),
    };

    /// <summary>Every available kind has a runtime (the seeded rows pass); a row marked available without a runtime is reported.</summary>
    [Fact]
    public void Kinds_EveryAvailableKindHasARuntime()
    {
        Assert.Empty(AgentKinds.AvailableWithoutRuntime(SeededKinds));
        Assert.Equal(new[] { "Deterministic" }, AgentKinds.AvailableWithoutRuntime(SeededKinds.Select(k => k.KindCode == "Deterministic" ? k with { IsAvailable = true } : k)));
        Assert.True(AgentKinds.HasRuntime(AgentKinds.Reasoning));
        Assert.False(AgentKinds.HasRuntime("Deterministic"));
    }

    /// <summary>Only an available kind with a runtime may be saved; listed-but-unavailable and unknown kinds get distinct stable codes; matching is exact.</summary>
    [Fact]
    public void Kinds_OnlyAnAvailableKindWithARuntimeIsAccepted()
    {
        Assert.Null(AgentKinds.RefusalFor(SeededKinds, "Reasoning"));
        Assert.Equal("AGENT_KIND_NOT_AVAILABLE", AgentKinds.RefusalFor(SeededKinds, "Deterministic"));
        Assert.Equal("AGENT_KIND_NOT_AVAILABLE", AgentKinds.RefusalFor(SeededKinds, "External"));
        Assert.Equal("AGENT_KIND_UNKNOWN", AgentKinds.RefusalFor(SeededKinds, "reasoning"));
        Assert.Equal("AGENT_KIND_UNKNOWN", AgentKinds.RefusalFor(SeededKinds, "Nope"));
        // Available in the data but without a runtime in this build: still refused.
        Assert.Equal("AGENT_KIND_NOT_AVAILABLE", AgentKinds.RefusalFor(SeededKinds.Select(k => k with { IsAvailable = true }), "External"));
    }

    // ------------------------------------------------------------------ Agent Card

    private static AgentVersionDefinition Version(DefinitionStatus status = DefinitionStatus.Published, string? input = "{\"type\":\"object\",\"properties\":{\"q\":{\"type\":\"string\"}}}", string? output = "{\"type\":\"object\"}") =>
        new(Guid.NewGuid(), Guid.NewGuid(), null, "Invoice Checker", 4, status, "SECRET SYSTEM PROMPT", null, 5, 1000, Guid.NewGuid(), null, DateTime.UtcNow, null,
            Array.Empty<Guid>(), "0000000000000001", InputSchemaJson: input, OutputSchemaJson: output);

    /// <summary>A card is built from a published, schema-complete version; its tool schema carries the callee's input schema unedited, the skills as description and a generated name; it never carries the prompt.</summary>
    [Fact]
    public void Card_BuiltFromAVersion_MatchesTheToolSchema()
    {
        var version = Version();

        var card = AgentCard.TryBuild(version, "Checks invoices against purchase orders.", out var refusal);

        Assert.Null(refusal);
        Assert.NotNull(card);
        Assert.Equal(("Invoice Checker", 4, "Reasoning"), (card!.Name, card.Version, card.Kind));
        Assert.Equal(version.AgentVersionId, card.AgentVersionId);
        Assert.Equal(version.OutputSchemaJson, card.OutputSchemaJson);
        var tool = card.ToToolSchema();
        Assert.Equal(version.InputSchemaJson, tool.InputSchemaJson);
        Assert.Equal("Checks invoices against purchase orders.", tool.Description);
        Assert.Equal(AgentCallToolNaming.For(card), tool.ToolName);
        Assert.DoesNotContain("SECRET", System.Text.Json.JsonSerializer.Serialize(card));
        Assert.DoesNotContain("SECRET", System.Text.Json.JsonSerializer.Serialize(tool));
    }

    /// <summary>A draft has no card (DELEGATE_NOT_PUBLISHED); a missing or blank schema has none either (DELEGATE_NO_SCHEMA).</summary>
    [Fact]
    public void Card_DraftOrSchemaLess_IsRefused()
    {
        Assert.Null(AgentCard.TryBuild(Version(DefinitionStatus.Draft), null, out var draftCode));
        Assert.Equal("DELEGATE_NOT_PUBLISHED", draftCode);
        Assert.Null(AgentCard.TryBuild(Version(input: null), null, out var noInput));
        Assert.Equal("DELEGATE_NO_SCHEMA", noInput);
        Assert.Null(AgentCard.TryBuild(Version(output: "  "), null, out var noOutput));
        Assert.Equal("DELEGATE_NO_SCHEMA", noOutput);
    }

    /// <summary>With no description the skills is a fixed sentence naming the agent; a long description is cut to the limit.</summary>
    [Fact]
    public void Card_SkillsFallbackAndLimit()
    {
        var plain = AgentCard.TryBuild(Version(), null, out _)!;
        var long1 = AgentCard.TryBuild(Version(), new string('x', 5000), out _)!;

        Assert.Equal("Calls the agent 'Invoice Checker' (version 4).", plain.Skills);
        Assert.Equal(AgentCard.MaxSkillsLength, long1.Skills.Length);
    }

    /// <summary>The generated tool name is provider-safe, within 64 characters, never the reserved result name, stable, and differs between versions and agents of the same name.</summary>
    [Fact]
    public void ToolName_IsGenerated_ProviderSafeAndUnique()
    {
        var a = AgentCard.Create(Guid.NewGuid(), Guid.NewGuid(), "Invoice Checker!! <script>", 1, "Reasoning", null, "{}", "{}");
        var b = a with { AgentVersionId = Guid.NewGuid() };
        var weird = AgentCard.Create(Guid.NewGuid(), Guid.NewGuid(), new string('é', 200) + "submit_result", 1, "Reasoning", null, "{}", "{}");
        var empty = AgentCard.Create(Guid.NewGuid(), Guid.NewGuid(), "!!!", 1, "Reasoning", null, "{}", "{}");

        foreach (var card in new[] { a, b, weird, empty })
        {
            var name = AgentCallToolNaming.For(card);
            Assert.True(ToolNameRule.IsProviderSafe(name), name);
            Assert.False(ToolNameRule.IsResultToolName(name));
            Assert.StartsWith("agent_", name);
            Assert.Equal(name, AgentCallToolNaming.For(card));
        }

        Assert.NotEqual(AgentCallToolNaming.For(a), AgentCallToolNaming.For(b));
    }

    /// <summary>Result helpers carry the state, the refusal code and the parts.</summary>
    [Fact]
    public void Result_PartsAndStates()
    {
        var ok = AgentCallResult.Completed("{\"a\":1}", "short");
        Assert.Equal((AgentCallStates.Completed, null), (ok.State, ok.RefusalCode));
        Assert.Equal("{\"a\":1}", ok.Data!.Json);
        Assert.Equal("short", ok.Text!.Text);
        Assert.Null(AgentCallResult.Completed("{}").Text);
        Assert.Equal((AgentCallStates.Refused, "DELEGATION_CYCLE"), (AgentCallResult.Refused("DELEGATION_CYCLE").State, AgentCallResult.Refused("DELEGATION_CYCLE").RefusalCode));
        Assert.Equal(AgentCallStates.Failed, AgentCallResult.Failed("TIMED_OUT").State);
    }

    // ------------------------------------------------------------------ depth setting

    private sealed class FakeSettingsStore : ITenantAgentSettingsStore
    {
        public int? StoredDepth { get; private set; }

        public Task<TenantAgentSettingsRow?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<TenantAgentSettingsRow?>(StoredDepth is null ? null : new TenantAgentSettingsRow(new AgentToolCallLimits(8, 32), DateTime.UtcNow, null, null, StoredDepth.Value));

        public Task UpsertAsync(Guid tenantId, AgentToolCallLimits limits, Guid actorUserId, CancellationToken cancellationToken, int? toolResultWindow = null) => throw new NotSupportedException();

        public Task UpsertDelegationDepthAsync(Guid tenantId, int maxDelegationDepth, AgentToolCallLimits defaultsForNewRow, Guid actorUserId, CancellationToken cancellationToken)
        {
            StoredDepth = maxDelegationDepth;
            return Task.CompletedTask;
        }
    }

    /// <summary>No row means the default depth 3; 1, 2 and 3 are accepted and read back.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task DepthSetting_OneToThree_IsAccepted(int depth)
    {
        var store = new FakeSettingsStore();
        var service = new TenantAgentSettingsService(store, new AgentCatalogLimits(), NullLogger<TenantAgentSettingsService>.Instance);
        Assert.Equal(3, (await service.GetAsync(Guid.NewGuid(), default)).MaxDelegationDepth);

        var stored = await service.SetMaxDelegationDepthAsync(Guid.NewGuid(), depth, Guid.NewGuid(), default);

        Assert.Equal(depth, stored.MaxDelegationDepth);
        Assert.Equal(depth, store.StoredDepth);
    }

    /// <summary>0, negative and 4 or more are refused with the stable code and nothing is stored (a tenant may lower the limit, never raise it past 3).</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(4)]
    [InlineData(100)]
    public async Task DepthSetting_OutsideOneToThree_IsRefused(int depth)
    {
        var store = new FakeSettingsStore();
        var service = new TenantAgentSettingsService(store, new AgentCatalogLimits(), NullLogger<TenantAgentSettingsService>.Instance);

        var ex = await Assert.ThrowsAsync<AgentCatalogValidationException>(() => service.SetMaxDelegationDepthAsync(Guid.NewGuid(), depth, Guid.NewGuid(), default));

        Assert.Equal("DELEGATION_DEPTH_SETTING_INVALID", ex.Code);
        Assert.Null(store.StoredDepth);
    }
}
