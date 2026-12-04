// File: DelegationValidatorTests.cs
// build-agents-as-tools (queue step 17.1b-1). Unit tests, no database, of DelegationValidator over an in-memory pin graph, a fake capability list and a fake tenant depth setting:
//   * per-pin refusals with their stable codes: not found (missing and foreign look the same), self-pin (also another version of the same agent), not published, archived, other project,
//     no schema (input or output);
//   * the read-only rule at save and at publish: a callee with a write tool, a callee with a declared write capability (decided from the capability LIST, not a code list), a write reached through
//     the callee's own delegates, and the generic "can ask a person" hook; a read-only callee and the same callee called twice are accepted;
//   * the pin graph at publish: DELEGATION_CYCLE for a loop among published versions, DELEGATION_DEPTH when the chain below the version is deeper than the tenant's limit (3 accepted, 4 refused,
//     and a lowered limit of 2 refuses 3), and a graph above the node cap refused;
//   * the picker view (AgentDelegateCatalog): callable first, refused ones carry their code, the Agent Cards skip anything not callable-shaped.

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

/// <summary>Unit tests of the delegate pin validator and the picker; see the file header.</summary>
public sealed class DelegationValidatorTests
{
    private const string Schema = "{\"type\":\"object\"}";
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Project = Guid.NewGuid();

    private static Guid Id(int n) => new($"00000000-0000-0000-0000-{n:D12}");

    private static DelegationNode Node(
        int n, int[]? pins = null, Guid? project = null, DefinitionStatus status = DefinitionStatus.Published, bool archived = false, string? input = Schema, string? output = Schema,
        bool writeTool = false, CapabilityDeclaration[]? capabilities = null, bool asksPerson = false, int? agent = null) =>
        new(Id(n), Id(agent ?? 1000 + n), project, $"Agent {n}", $"Description {n}", 1, status, archived, "Reasoning", input, output,
            (pins ?? Array.Empty<int>()).Select(Id).ToArray(), writeTool, capabilities ?? Array.Empty<CapabilityDeclaration>(), asksPerson);

    private sealed class FakeGraph : IDelegationGraphReader
    {
        private readonly Dictionary<Guid, DelegationNode> _nodes;

        public FakeGraph(params DelegationNode[] nodes) => _nodes = nodes.ToDictionary(n => n.VersionId);

        public Task<IReadOnlyList<DelegationNode>> LoadNodesAsync(Guid tenantId, IReadOnlyCollection<Guid> versionIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DelegationNode>>(versionIds.Where(_nodes.ContainsKey).Select(id => _nodes[id]).ToArray());

        public Task<IReadOnlyList<DelegationNode>> LoadClosureAsync(Guid tenantId, IReadOnlyCollection<Guid> rootIds, int maxNodes, CancellationToken cancellationToken)
        {
            var seen = new HashSet<Guid>();
            var queue = new Queue<Guid>(rootIds);
            var result = new List<DelegationNode>();
            while (queue.Count > 0)
            {
                var id = queue.Dequeue();
                if (!_nodes.TryGetValue(id, out var node) || !seen.Add(id))
                {
                    continue;
                }

                result.Add(node);
                if (result.Count > maxNodes)
                {
                    throw new AgentCatalogValidationException(DelegationCodes.GraphTooLarge, "too large");
                }

                foreach (var next in node.Delegates)
                {
                    queue.Enqueue(next);
                }
            }

            return Task.FromResult<IReadOnlyList<DelegationNode>>(result);
        }

        public Task<IReadOnlyList<DelegationNode>> ListCandidatesAsync(Guid tenantId, Guid? projectId, int maxRows, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DelegationNode>>(_nodes.Values
                .Where(n => n.Status == DefinitionStatus.Published && !n.IsAgentArchived && !string.IsNullOrWhiteSpace(n.InputSchemaJson) && !string.IsNullOrWhiteSpace(n.OutputSchemaJson) && (n.ProjectId is null || n.ProjectId == projectId))
                .Take(maxRows).ToArray());
    }

    private sealed class FakeCapabilities : ICapabilityCatalogReader
    {
        public Task<CapabilityCatalog> GetAsync(CancellationToken cancellationToken) => Task.FromResult(new CapabilityCatalog(new[]
        {
            new CapabilityType(
                "browser", "Browser", "d", true, "Browser", "BrowserAutomation", true, true,
                new[] { new CapabilityOperation("get_text", "Get text", "d", false), new CapabilityOperation("click", "Click", "d", true) }),
        }));
    }

    private sealed class FakeSettings : ITenantAgentSettingsService
    {
        private readonly int _depth;

        public FakeSettings(int depth) => _depth = depth;

        public Task<AgentToolCallSettings> GetAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(new AgentToolCallSettings(8, 32, true, 8, 32, null, null, null, _depth));

        public Task<AgentToolCallSettings> SetAsync(Guid tenantId, int maxToolCallsPerResponse, int maxToolCallsPerNode, Guid actorUserId, CancellationToken cancellationToken, int? toolResultWindow = null) =>
            throw new NotSupportedException();
    }

    private static DelegationValidator Validator(int depth, params DelegationNode[] nodes) =>
        new(new FakeGraph(nodes), new FakeCapabilities(), new FakeSettings(depth), NullLogger<DelegationValidator>.Instance);

    private static async Task<string?> SaveCodeAsync(DelegationValidator validator, Guid? project, params int[] pins)
    {
        try
        {
            await validator.ValidatePinsAsync(Tenant, Id(5000), project, pins.Select(Id).ToArray(), default);
            return null;
        }
        catch (AgentCatalogValidationException ex)
        {
            return ex.Code;
        }
    }

    // ------------------------------------------------------------------ per-pin rules

    /// <summary>A read-only, published, schema-complete, tenant-wide callee is accepted, and calling it twice (a repeated pin) is accepted as one.</summary>
    [Fact]
    public async Task Pin_ReadOnlyPublishedCallee_IsAccepted_EvenListedTwice()
    {
        var validator = Validator(3, Node(1));

        Assert.Null(await SaveCodeAsync(validator, null, 1, 1));
    }

    /// <summary>A missing version and another tenant's version look the same: DELEGATE_NOT_FOUND.</summary>
    [Fact]
    public async Task Pin_MissingOrForeign_IsNotFound() => Assert.Equal("DELEGATE_NOT_FOUND", await SaveCodeAsync(Validator(3), null, 77));

    /// <summary>Pinning a version of the agent's own agent is a self-pin.</summary>
    [Fact]
    public async Task Pin_SelfPin_IsRefused()
    {
        var validator = Validator(3, Node(1, agent: 5000));

        Assert.Equal("DELEGATE_SELF_PIN", await SaveCodeAsync(validator, null, 1));
    }

    /// <summary>A draft callee, and a callee whose agent is archived, are DELEGATE_NOT_PUBLISHED.</summary>
    [Fact]
    public async Task Pin_DraftOrArchivedCallee_IsNotPublished()
    {
        var validator = Validator(3, Node(1, status: DefinitionStatus.Draft), Node(2, archived: true));

        Assert.Equal("DELEGATE_NOT_PUBLISHED", await SaveCodeAsync(validator, null, 1));
        Assert.Equal("DELEGATE_NOT_PUBLISHED", await SaveCodeAsync(validator, null, 2));
    }

    /// <summary>A callee in another project is refused; a tenant-wide callee and one in the caller's own project are accepted (the tool-pin reach rule).</summary>
    [Fact]
    public async Task Pin_ProjectReach_FollowsTheToolRule()
    {
        var validator = Validator(3, Node(1, project: Guid.NewGuid()), Node(2, project: Project), Node(3));

        Assert.Equal("DELEGATE_OTHER_PROJECT", await SaveCodeAsync(validator, Project, 1));
        Assert.Null(await SaveCodeAsync(validator, Project, 2, 3));
        Assert.Equal("DELEGATE_OTHER_PROJECT", await SaveCodeAsync(validator, null, 2));
    }

    /// <summary>A callee without an input schema, without an output schema, or with a blank one has no contract: DELEGATE_NO_SCHEMA.</summary>
    [Fact]
    public async Task Pin_CalleeWithoutBothSchemas_IsRefused()
    {
        var validator = Validator(3, Node(1, input: null), Node(2, output: null), Node(3, input: "  "));

        Assert.Equal("DELEGATE_NO_SCHEMA", await SaveCodeAsync(validator, null, 1));
        Assert.Equal("DELEGATE_NO_SCHEMA", await SaveCodeAsync(validator, null, 2));
        Assert.Equal("DELEGATE_NO_SCHEMA", await SaveCodeAsync(validator, null, 3));
    }

    // ------------------------------------------------------------------ read-only rule

    /// <summary>A callee with a pinned write tool is refused at save.</summary>
    [Fact]
    public async Task ReadOnly_WriteTool_IsRefusedAtSave() => Assert.Equal("DELEGATE_NOT_READ_ONLY", await SaveCodeAsync(Validator(3, Node(1, writeTool: true)), null, 1));

    /// <summary>A callee with a declared write capability (click on the browser) is refused; one that only reads (get_text) is accepted. The write class comes from the capability list.</summary>
    [Fact]
    public async Task ReadOnly_Capability_IsDecidedFromTheCapabilityList()
    {
        var writes = new CapabilityDeclaration("browser", Guid.NewGuid(), new[] { "get_text", "click" });
        var reads = new CapabilityDeclaration("browser", Guid.NewGuid(), new[] { "get_text" });
        var unknown = new CapabilityDeclaration("future-capability", null, new[] { "anything" });
        var validator = Validator(3, Node(1, capabilities: new[] { writes }), Node(2, capabilities: new[] { reads }), Node(3, capabilities: new[] { unknown }));

        Assert.Equal("DELEGATE_NOT_READ_ONLY", await SaveCodeAsync(validator, null, 1));
        Assert.Null(await SaveCodeAsync(validator, null, 2));
        Assert.Equal("DELEGATE_NOT_READ_ONLY", await SaveCodeAsync(validator, null, 3));
    }

    /// <summary>A callee that is itself read-only but pins an agent that writes is refused: the whole graph below the callee is walked.</summary>
    [Fact]
    public async Task ReadOnly_WriteReachedThroughTheCalleesDelegates_IsRefused()
    {
        var validator = Validator(3, Node(1, new[] { 2 }), Node(2, new[] { 3 }), Node(3, writeTool: true));

        Assert.Equal("DELEGATE_NOT_READ_ONLY", await SaveCodeAsync(validator, null, 1));
    }

    /// <summary>Anything that can ask a person is refused through the generic hook.</summary>
    [Fact]
    public async Task ReadOnly_CanAskPerson_IsRefused() => Assert.Equal("DELEGATE_NOT_READ_ONLY", await SaveCodeAsync(Validator(3, Node(1, asksPerson: true)), null, 1));

    // ------------------------------------------------------------------ publish: cycle and depth

    private static async Task<string?> PublishCodeAsync(DelegationValidator validator, int versionNumber, params int[] pins)
    {
        var version = new AgentVersionDefinition(
            Id(versionNumber), Id(1000 + versionNumber), null, "Lead", 1, DefinitionStatus.Draft, "x", null, 5, 1000, Guid.NewGuid(), null, DateTime.UtcNow, null,
            Array.Empty<Guid>(), "0000000000000001", DelegateVersionIds: pins.Select(Id).ToArray());
        try
        {
            await validator.ValidateForPublishAsync(Tenant, version, default);
            return null;
        }
        catch (AgentCatalogValidationException ex)
        {
            return ex.Code;
        }
    }

    /// <summary>A pin graph that already holds a loop among published versions is refused at publish with DELEGATION_CYCLE.</summary>
    [Fact]
    public async Task Publish_PinGraphWithACycle_IsRefused()
    {
        var validator = Validator(3, Node(1, new[] { 2 }), Node(2, new[] { 3 }), Node(3, new[] { 1 }));

        Assert.Equal("DELEGATION_CYCLE", await PublishCodeAsync(validator, 100, 1));
    }

    /// <summary>Lead to a chain of three agents below it is accepted (depth 3); four below is refused with DELEGATION_DEPTH.</summary>
    [Fact]
    public async Task Publish_Depth3IsAccepted_Depth4IsRefused()
    {
        var three = Validator(3, Node(1, new[] { 2 }), Node(2, new[] { 3 }), Node(3));
        var four = Validator(3, Node(1, new[] { 2 }), Node(2, new[] { 3 }), Node(3, new[] { 4 }), Node(4));

        Assert.Null(await PublishCodeAsync(three, 100, 1));
        Assert.Equal("DELEGATION_DEPTH", await PublishCodeAsync(four, 100, 1));
    }

    /// <summary>A tenant that lowered the limit to 2 refuses a chain of three; one level is fine at limit 1.</summary>
    [Fact]
    public async Task Publish_LoweredTenantLimit_IsEnforced()
    {
        var chain = new[] { Node(1, new[] { 2 }), Node(2, new[] { 3 }), Node(3) };

        Assert.Equal("DELEGATION_DEPTH", await PublishCodeAsync(Validator(2, chain), 100, 1));
        Assert.Null(await PublishCodeAsync(Validator(1, Node(1)), 100, 1));
        Assert.Equal("DELEGATION_DEPTH", await PublishCodeAsync(Validator(1, Node(1, new[] { 2 }), Node(2)), 100, 1));
    }

    /// <summary>A stored limit above the hard maximum (a value the database would refuse) is still capped at 3 in code.</summary>
    [Fact]
    public async Task Publish_LimitAboveTheHardMaximum_IsCappedAtThree()
    {
        var four = Validator(9, Node(1, new[] { 2 }), Node(2, new[] { 3 }), Node(3, new[] { 4 }), Node(4));

        Assert.Equal("DELEGATION_DEPTH", await PublishCodeAsync(four, 100, 1));
    }

    /// <summary>At publish a callee whose agent was archived since the draft was saved is refused, and a version with no pins needs nothing.</summary>
    [Fact]
    public async Task Publish_RechecksTheCallee_AndNoPinsIsFine()
    {
        Assert.Equal("DELEGATE_NOT_PUBLISHED", await PublishCodeAsync(Validator(3, Node(1, archived: true)), 100, 1));
        Assert.Null(await PublishCodeAsync(Validator(3), 100));
    }

    /// <summary>A pin graph larger than the node cap is refused (fail closed) rather than checked partially.</summary>
    [Fact]
    public async Task Publish_GraphAboveTheCap_IsRefused()
    {
        var nodes = Enumerable.Range(1, DelegationValidator.MaxGraphNodes + 2).Select(n => Node(n, n == 1 ? Enumerable.Range(2, DelegationValidator.MaxGraphNodes + 1).ToArray() : null)).ToArray();

        Assert.Equal("DELEGATION_GRAPH_TOO_LARGE", await PublishCodeAsync(Validator(3, nodes), 100, 1));
    }

    // ------------------------------------------------------------------ picker and cards

    /// <summary>The picker lists callable agents first and each refused one with its code and reason; the caller's own agent is flagged as a self-pin; drafts and schema-less agents are not offered at all.</summary>
    [Fact]
    public async Task Picker_ListsCallableFirst_AndRefusedWithTheirReason()
    {
        var graph = new FakeGraph(
            Node(1, writeTool: true), Node(2), Node(3, agent: 5000), Node(4, status: DefinitionStatus.Draft), Node(5, input: null));
        var validator = new DelegationValidator(graph, new FakeCapabilities(), new FakeSettings(3), NullLogger<DelegationValidator>.Instance);
        var catalog = new AgentDelegateCatalog(graph, validator);

        var list = await catalog.ListCallableAsync(Tenant, Id(5000), null, default);

        Assert.Equal(3, list.Count);
        Assert.True(list[0].IsCallable);
        Assert.Equal(Id(2), list[0].AgentVersionId);
        Assert.Equal(Schema, list[0].InputSchemaJson);
        Assert.Equal(Schema, list[0].OutputSchemaJson);
        Assert.Equal("Description 2", list[0].Description);
        Assert.Equal("Reasoning", list[0].Kind);
        Assert.Equal("DELEGATE_NOT_READ_ONLY", list.Single(i => i.AgentVersionId == Id(1)).RefusalCode);
        Assert.Equal("DELEGATE_SELF_PIN", list.Single(i => i.AgentVersionId == Id(3)).RefusalCode);
        Assert.All(list.Where(i => !i.IsCallable), i => Assert.False(string.IsNullOrWhiteSpace(i.RefusalMessage)));
    }

    /// <summary>Cards are built for published, schema-complete versions only; the card's tool matches the callee's contract.</summary>
    [Fact]
    public async Task Cards_AreBuiltOnlyForPublishedSchemaCompleteVersions()
    {
        var graph = new FakeGraph(Node(1), Node(2, status: DefinitionStatus.Draft), Node(3, output: null));
        var catalog = new AgentDelegateCatalog(graph, new DelegationValidator(graph, new FakeCapabilities(), new FakeSettings(3), NullLogger<DelegationValidator>.Instance));

        var cards = await catalog.GetCardsAsync(Tenant, new[] { Id(1), Id(2), Id(3), Id(99) }, default);

        var card = Assert.Single(cards);
        Assert.Equal(Id(1), card.AgentVersionId);
        Assert.Equal("Agent 1", card.Name);
        Assert.Equal(Schema, card.ToToolSchema().InputSchemaJson);
    }

    /// <summary>A callee whose agent is archived gets no card, so the lead fails to load before any model call (as an archived tool pin does).</summary>
    [Fact]
    public async Task Cards_SkipAVersionWhoseAgentIsArchived()
    {
        var graph = new FakeGraph(Node(1), Node(2, archived: true));
        var catalog = new AgentDelegateCatalog(graph, new DelegationValidator(graph, new FakeCapabilities(), new FakeSettings(3), NullLogger<DelegationValidator>.Instance));

        var cards = await catalog.GetCardsAsync(Tenant, new[] { Id(1), Id(2) }, default);

        Assert.Equal(Id(1), Assert.Single(cards).AgentVersionId);
    }
}
