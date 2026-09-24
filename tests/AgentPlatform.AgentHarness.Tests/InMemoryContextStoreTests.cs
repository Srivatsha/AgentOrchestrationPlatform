// File: basic contract tests for InMemoryContextStore - get-or-create and save round-trip
// correctly, and distinct run/node pairs never collide.

using AgentPlatform.AgentHarness.Domain.Entities;
using AgentPlatform.AgentHarness.Domain.Enums;
using AgentPlatform.AgentHarness.Infrastructure.ContextManagement;
using Xunit;

namespace AgentPlatform.AgentHarness.Tests;

/// <summary>Tests for <see cref="InMemoryContextStore"/>.</summary>
public class InMemoryContextStoreTests
{
    /// <summary>Proves a run/node pair with no prior save produces a fresh, empty context carrying the requested identifiers.</summary>
    [Fact]
    public async Task GetOrCreateAsync_WithNoExistingContext_ReturnsEmptyNewContext()
    {
        var store = new InMemoryContextStore();
        var runId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();

        var context = await store.GetOrCreateAsync(runId, "node-1", tenantId, CancellationToken.None);

        Assert.Empty(context.Turns);
        Assert.Equal(runId, context.RunId);
        Assert.Equal(tenantId, context.TenantId);
    }

    /// <summary>Proves a saved context's turns are exactly what a subsequent get-or-create for the same run/node pair returns.</summary>
    [Fact]
    public async Task SaveAsync_ThenGetOrCreateAsync_RoundTripsTheSameTurns()
    {
        var store = new InMemoryContextStore();
        var runId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var context = new AgentContext(runId, "node-1", tenantId);
        context = context.WithAppendedTurn(AgentTurn.Create(AgentTurnRole.User, "hello", isPinned: true));

        await store.SaveAsync(context, CancellationToken.None);
        var reloaded = await store.GetOrCreateAsync(runId, "node-1", tenantId, CancellationToken.None);

        var turn = Assert.Single(reloaded.Turns);
        Assert.Equal("hello", turn.TextContent);
    }

    /// <summary>Proves two different node ids under the same run never share stored state, even though the run id is identical.</summary>
    [Fact]
    public async Task GetOrCreateAsync_WithDifferentNodeIds_NeverCollide()
    {
        var store = new InMemoryContextStore();
        var runId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var contextA = new AgentContext(runId, "node-A", tenantId)
            .WithAppendedTurn(AgentTurn.Create(AgentTurnRole.User, "for A"));
        await store.SaveAsync(contextA, CancellationToken.None);

        var contextB = await store.GetOrCreateAsync(runId, "node-B", tenantId, CancellationToken.None);

        Assert.Empty(contextB.Turns);
    }
}
