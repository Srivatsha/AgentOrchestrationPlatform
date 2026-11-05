// File: WorkflowDeleteIntegrationTests.cs
// Real-SQL tests for deleting a workflow. They run against the real filtered unique index and
// foreign keys from 0027_Registry_WorkflowSoftDelete.sql, because name reuse and "history survives"
// are properties of the schema that a fake could not prove.

using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Tests for <see cref="EfWorkflowDefinitionStore.DeleteAsync"/>.</summary>
public sealed class WorkflowDeleteIntegrationTests : IAsyncLifetime
{
    private static readonly UserId Caller = new(TestSupport.DevUserId);

    private string _name = string.Empty;
    private Guid _workflowId;
    private readonly List<Guid> _created = new();

    /// <summary>Builds the store under test.</summary>
    private static EfWorkflowDefinitionStore Store(WorkflowRegistryDbContext db) =>
        new(db, new DefaultGraphStructuralValidator(), TimeProvider.System);

    /// <summary>A minimal valid graph.</summary>
    private static WorkflowGraphDocument Graph() => new(
        "start",
        new[] { new GraphNode("start", "terminal", "Start", new Dictionary<string, string>()) },
        Array.Empty<GraphEdge>());

    /// <summary>Creates a live workflow with one saved version, a current promotion and an enabled trigger.</summary>
    public async Task InitializeAsync()
    {
        _name = $"IT-Delete-{Guid.NewGuid():N}";
        await using var db = TestSupport.BuildContext();
        var store = Store(db);
        var workflowId = await store.CreateAsync(_name, null, null, Caller);
        _workflowId = workflowId.Value;
        _created.Add(_workflowId);

        var version = await store.SaveDraftAsync(workflowId, Graph(), Caller);
        db.WorkflowPromotions.Add(new WorkflowPromotionRecord
        {
            WorkflowId = _workflowId,
            Environment = "Dev",
            PromotedVersionId = version.Value,
            PromotedAt = DateTime.UtcNow,
        });
        db.Triggers.Add(new TriggerRecord
        {
            TriggerId = Guid.NewGuid(),
            WorkflowId = _workflowId,
            TriggerType = "Cron",
            ConfigJson = "{\"cronExpression\":\"*/5 * * * *\"}",
            IsEnabled = true,
        });
        await db.SaveChangesAsync();
    }

    /// <summary>
    /// Removes every row these tests created, children first. Saved step by step because the EF
    /// model maps no relationship between these records, so one SaveChanges would not order the
    /// deletes by foreign key.
    /// </summary>
    public async Task DisposeAsync()
    {
        await using var db = TestSupport.BuildContext();
        db.Triggers.RemoveRange(db.Triggers.Where(t => _created.Contains(t.WorkflowId)));
        db.WorkflowPromotions.RemoveRange(db.WorkflowPromotions.Where(p => _created.Contains(p.WorkflowId)));
        await db.SaveChangesAsync();
        db.WorkflowVersions.RemoveRange(db.WorkflowVersions.Where(v => _created.Contains(v.WorkflowId)));
        await db.SaveChangesAsync();
        db.WorkflowDefinitions.RemoveRange(db.WorkflowDefinitions.Where(d => _created.Contains(d.WorkflowId)));
        await db.SaveChangesAsync();
    }

    /// <summary>A deleted workflow is gone from every lookup and refuses further edits, as if it never existed.</summary>
    [Fact]
    public async Task Delete_HidesTheWorkflowFromEveryLookup()
    {
        await using var db = TestSupport.BuildContext();
        var store = Store(db);
        var id = new WorkflowId(_workflowId);

        await store.DeleteAsync(id, Caller);

        Assert.Null(await store.GetAsync(id));
        Assert.DoesNotContain(await store.ListAsync(null), w => w.WorkflowId == _workflowId);
        await Assert.ThrowsAsync<WorkflowNotFoundException>(() => store.UpdateAsync(id, "renamed", null));
        await Assert.ThrowsAsync<WorkflowNotFoundException>(() => store.SaveDraftAsync(id, Graph(), Caller));
        await Assert.ThrowsAsync<WorkflowNotFoundException>(() => store.DeleteAsync(id, Caller));
    }

    /// <summary>Every path that could start a run is closed, while versions stay as the record of what ran.</summary>
    [Fact]
    public async Task Delete_StopsTriggersAndPromotion_ButKeepsVersionsAndWhoDeletedIt()
    {
        await using (var db = TestSupport.BuildContext())
        {
            await Store(db).DeleteAsync(new WorkflowId(_workflowId), Caller);
        }

        await using var check = TestSupport.BuildContext();
        Assert.False(await check.Triggers.AnyAsync(t => t.WorkflowId == _workflowId && t.IsEnabled));
        Assert.False(await check.WorkflowPromotions.AnyAsync(p => p.WorkflowId == _workflowId));
        Assert.True(await check.WorkflowVersions.AnyAsync(v => v.WorkflowId == _workflowId));

        var row = await check.WorkflowDefinitions.SingleAsync(d => d.WorkflowId == _workflowId);
        Assert.NotNull(row.DeletedAt);
        Assert.Equal(TestSupport.DevUserId, row.DeletedBy);
    }

    /// <summary>A deleted name is free again, but two live workflows still cannot share one.</summary>
    [Fact]
    public async Task Delete_FreesTheName_WhileLiveNamesStayUnique()
    {
        await using var db = TestSupport.BuildContext();
        var store = Store(db);

        await Assert.ThrowsAsync<WorkflowNameAlreadyExistsException>(() => store.CreateAsync(_name, null, null, Caller));
        db.ChangeTracker.Clear();

        await store.DeleteAsync(new WorkflowId(_workflowId), Caller);
        var reused = await store.CreateAsync(_name, null, null, Caller);
        _created.Add(reused.Value);

        Assert.NotEqual(_workflowId, reused.Value);
    }
}
