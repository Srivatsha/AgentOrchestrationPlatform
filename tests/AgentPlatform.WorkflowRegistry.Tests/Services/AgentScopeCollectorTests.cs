// File: AgentScopeCollectorTests.cs
// Unit tests of AgentScopeCollector and of CredentialScopeDeriver over a delegate graph: the pinned agent itself, the callees up to 3 levels below it (depth 4 is not followed), a callee reached twice
// counted once, a callee with nothing to declare, a cycle that ends, a callee that is absent or not published adding nothing, and a capability's connection pair declared like a tool's scope.

using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Services;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Services;

/// <summary>Scope collection over pinned agent graphs.</summary>
public sealed class AgentScopeCollectorTests
{
    private static readonly (string, string) DbRead = ("Relational", "db-read");

    /// <summary>Builds a pin with an optional tool scope, capability connections and delegates.</summary>
    private static ResolvedAgentPin Pin(Guid id, string? toolScope = null, Guid[]? delegates = null, Guid[]? connections = null, bool published = true) =>
        new(id, Guid.NewGuid(), published, false,
            toolScope is null ? Array.Empty<ResolvedToolPin>() : new[] { new ResolvedToolPin(Guid.NewGuid(), "t", true, "HttpApi", toolScope) },
            DelegateVersionIds: delegates, CapabilityConnectionIds: connections);

    private static IReadOnlyDictionary<Guid, ResolvedAgentPin> Pins(params ResolvedAgentPin[] pins) => pins.ToDictionary(p => p.AgentVersionId);

    /// <summary>A pins dictionary that counts how often each version id is looked up, so a test can prove the collector's visited set stops repeats.</summary>
    private sealed class CountingPins : IReadOnlyDictionary<Guid, ResolvedAgentPin>
    {
        private readonly IReadOnlyDictionary<Guid, ResolvedAgentPin> _inner;

        /// <summary>Wraps a dictionary.</summary>
        public CountingPins(IReadOnlyDictionary<Guid, ResolvedAgentPin> inner) => _inner = inner;

        /// <summary>Lookups per version id.</summary>
        public Dictionary<Guid, int> Lookups { get; } = new();

        public ResolvedAgentPin this[Guid key] => _inner[key];

        public IEnumerable<Guid> Keys => _inner.Keys;

        public IEnumerable<ResolvedAgentPin> Values => _inner.Values;

        public int Count => _inner.Count;

        public bool ContainsKey(Guid key) => _inner.ContainsKey(key);

        public bool TryGetValue(Guid key, out ResolvedAgentPin value)
        {
            Lookups[key] = Lookups.GetValueOrDefault(key) + 1;
            return _inner.TryGetValue(key, out value!);
        }

        public IEnumerator<KeyValuePair<Guid, ResolvedAgentPin>> GetEnumerator() => _inner.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>Builds a chain a0 -> a1 -> ... where only the last agent holds the SQL capability; returns the ids and the pins.</summary>
    private static (Guid[] Ids, IReadOnlyDictionary<Guid, ResolvedAgentPin> Pins, Guid Connection) Chain(int length)
    {
        var ids = Enumerable.Range(0, length).Select(_ => Guid.NewGuid()).ToArray();
        var connection = Guid.NewGuid();
        var pins = ids.Select((id, i) => Pin(id, delegates: i + 1 < length ? new[] { ids[i + 1] } : null, connections: i + 1 == length ? new[] { connection } : null)).ToArray();
        return (ids, Pins(pins), connection);
    }

    /// <summary>The pinned agent's own capability pair is declared (a gap before this change).</summary>
    [Fact]
    public void DirectAgent_DeclaresItsToolsAndCapabilityPair()
    {
        var id = Guid.NewGuid();
        var connection = Guid.NewGuid();
        var pins = Pins(Pin(id, "invoke", connections: new[] { connection }));

        var scopes = AgentScopeCollector.Collect(id, pins, new Dictionary<Guid, (string, string)> { [connection] = DbRead });

        Assert.Equal(new[] { ("HttpApi", "invoke"), DbRead }.OrderBy(s => s), scopes.OrderBy(s => s));
    }

    /// <summary>A callee one level down is declared.</summary>
    [Fact]
    public void Depth2_CalleeIsDeclared()
    {
        var (ids, pins, connection) = Chain(2);

        Assert.Equal(new[] { DbRead }, AgentScopeCollector.Collect(ids[0], pins, new Dictionary<Guid, (string, string)> { [connection] = DbRead }));
    }

    /// <summary>A callee three levels below the pinned agent is declared (the hard maximum).</summary>
    [Fact]
    public void Depth3_CalleeThreeLevelsBelowIsDeclared()
    {
        var (ids, pins, connection) = Chain(4);

        Assert.Equal(new[] { DbRead }, AgentScopeCollector.Collect(ids[0], pins, new Dictionary<Guid, (string, string)> { [connection] = DbRead }));
    }

    /// <summary>A callee four levels below is not followed.</summary>
    [Fact]
    public void Depth4_IsNotFollowed()
    {
        var (ids, pins, connection) = Chain(5);

        Assert.Empty(AgentScopeCollector.Collect(ids[0], pins, new Dictionary<Guid, (string, string)> { [connection] = DbRead }));
    }

    /// <summary>A callee reached by two paths adds its scope once.</summary>
    [Fact]
    public void SharedCallee_IsCountedOnce()
    {
        var (lead, a, b, shared) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var connection = Guid.NewGuid();
        var pins = new CountingPins(Pins(Pin(lead, delegates: new[] { a, b }), Pin(a, delegates: new[] { shared }), Pin(b, delegates: new[] { shared }), Pin(shared, connections: new[] { connection })));

        var scopes = AgentScopeCollector.Collect(lead, pins, new Dictionary<Guid, (string, string)> { [connection] = DbRead });

        Assert.Single(scopes);
        Assert.Equal(1, pins.Lookups[shared]); // reached by two paths, resolved once: without the visited set it would be looked up twice
        Assert.All(pins.Lookups.Values, n => Assert.Equal(1, n));
    }

    /// <summary>A callee with no tools and no capabilities adds nothing.</summary>
    [Fact]
    public void CalleeWithNothing_AddsNothing()
    {
        var (lead, callee) = (Guid.NewGuid(), Guid.NewGuid());
        var pins = Pins(Pin(lead, delegates: new[] { callee }), Pin(callee));

        Assert.Empty(AgentScopeCollector.Collect(lead, pins, new Dictionary<Guid, (string, string)>()));
    }

    /// <summary>A cycle terminates and still declares what it reaches.</summary>
    [Fact]
    public void Cycle_DoesNotLoop()
    {
        var (a, b) = (Guid.NewGuid(), Guid.NewGuid());
        var connection = Guid.NewGuid();
        var pins = new CountingPins(Pins(Pin(a, delegates: new[] { b }), Pin(b, delegates: new[] { a }, connections: new[] { connection })));

        var scopes = AgentScopeCollector.Collect(a, pins, new Dictionary<Guid, (string, string)> { [connection] = DbRead });

        Assert.Equal(new[] { DbRead }, scopes);
        Assert.Equal(1, pins.Lookups[a]); // the root is in the visited set from the start, so b's pin back to it is not followed
        Assert.Equal(1, pins.Lookups[b]);
    }

    /// <summary>A callee that did not resolve (missing or another tenant's), or is not published, adds nothing and is not followed; so does a connection with no pair.</summary>
    [Fact]
    public void AbsentUnpublishedOrPairlessCallee_AddsNothing()
    {
        var (lead, absent, draft, below) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var connection = Guid.NewGuid();
        var pins = Pins(Pin(lead, delegates: new[] { absent, draft }), Pin(draft, "invoke", delegates: new[] { below }, published: false), Pin(below, connections: new[] { connection }));

        Assert.Empty(AgentScopeCollector.Collect(lead, pins, new Dictionary<Guid, (string, string)> { [connection] = DbRead }));
        Assert.Empty(AgentScopeCollector.Collect(below, pins, new Dictionary<Guid, (string, string)>()));
        Assert.Empty(AgentScopeCollector.Collect(below, pins, null));
    }

    /// <summary>The deriver declares a delegate's capability pair for an agent.invoke node.</summary>
    [Fact]
    public void Deriver_DeclaresTheDelegatesCapabilityPair()
    {
        var (ids, pins, connection) = Chain(2);
        var graph = new WorkflowGraphDocument(
            "a",
            new[]
            {
                new GraphNode("a", "agent.invoke", "Agent", new Dictionary<string, string> { ["AgentVersionId"] = ids[0].ToString() }),
                new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
            },
            new[] { new GraphEdge("e", "a", "end", AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always) });

        var scopes = CredentialScopeDeriver.Derive(graph, pins, capabilityPairs: new Dictionary<Guid, (string, string)> { [connection] = DbRead });

        Assert.Equal(new[] { DbRead }, scopes);
    }
}
