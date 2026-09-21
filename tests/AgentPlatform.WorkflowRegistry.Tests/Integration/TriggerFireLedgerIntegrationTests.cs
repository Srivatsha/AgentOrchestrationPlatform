// File: TriggerFireLedgerIntegrationTests.cs
// Real-database proof of IdempotentTriggerFireLedger against the actual registry.TriggerFireLog
// table this chunk added (0012_Registry_WorkflowRegistryExtensions.sql). This is the durable half
// of the restart-safety proof: TriggerSchedulerServiceTests already proves the orchestration
// logic is correct with a fake ledger; this proves the real table's own PRIMARY KEY constraint is
// what actually rejects a duplicate fire, surviving a brand-new DbContext instance (modeling a
// real process restart, where nothing but the database itself carries state forward).

using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;
using TriggerId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.TriggerId;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Real-database tests for <see cref="IdempotentTriggerFireLedger"/> against the real
/// <c>registry.TriggerFireLog</c> table.</summary>
public class TriggerFireLedgerIntegrationTests : IAsyncLifetime
{
    /// <summary>The trigger this test run's fire-log rows belong to.</summary>
    private Guid _triggerId;

    /// <summary>The workflow this test run's rows belong to.</summary>
    private Guid _workflowId;

    /// <summary>Inserts a fresh, real <c>registry.WorkflowDefinitions</c> row and a matching
    /// <c>registry.Triggers</c> row for this test run.</summary>
    public async Task InitializeAsync()
    {
        _workflowId = Guid.NewGuid();
        _triggerId = Guid.NewGuid();

        await using var context = TestSupport.BuildContext();
        context.WorkflowDefinitions.Add(new Infrastructure.Persistence.Records.WorkflowDefinitionRecord
        {
            WorkflowId = _workflowId,
            TenantId = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(TestSupport.DevTenantId),
            Name = $"IT-Trigger-{_workflowId:N}",
            CreatedBy = TestSupport.DevUserId,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        context.Triggers.Add(new Infrastructure.Persistence.Records.TriggerRecord
        {
            TriggerId = _triggerId,
            WorkflowId = _workflowId,
            TriggerType = "Cron",
            ConfigJson = "{\"cronExpression\":\"* * * * *\"}",
            IsEnabled = true
        });
        await context.SaveChangesAsync();
    }

    /// <summary>Deletes every row this test run created, in FK-safe order.</summary>
    public async Task DisposeAsync()
    {
        await using var context = TestSupport.BuildContext();
        context.TriggerFireLog.RemoveRange(context.TriggerFireLog.Where(f => f.TriggerId == _triggerId));
        context.Triggers.RemoveRange(context.Triggers.Where(t => t.TriggerId == _triggerId));
        await context.SaveChangesAsync();

        context.WorkflowDefinitions.RemoveRange(context.WorkflowDefinitions.Where(d => d.WorkflowId == _workflowId));
        await context.SaveChangesAsync();
    }

    /// <summary>The first call to record a given (trigger, fire key) occurrence succeeds.</summary>
    [Fact]
    public async Task TryRecordFireAsync_FirstCallForAnOccurrence_ReturnsTrue()
    {
        await using var context = TestSupport.BuildContext();
        var ledger = new IdempotentTriggerFireLedger(context, TimeProvider.System);

        var recorded = await ledger.TryRecordFireAsync(new TriggerId(_triggerId), "occurrence-1");

        Assert.True(recorded);
    }

    /// <summary>A second attempt to record the same occurrence from a brand-new DbContext
    /// (modeling a real process restart) returns false and leaves exactly one row behind.</summary>
    [Fact]
    public async Task TryRecordFireAsync_SecondCallForSameOccurrence_ReturnsFalse_EvenAcrossANewDbContext()
    {
        // A brand-new WorkflowRegistryDbContext instance for the second call models a real
        // process restart - the fake-ledger unit test already proves the orchestration logic;
        // this proves the actual PRIMARY KEY on registry.TriggerFireLog is what makes that
        // survive a restart, not any in-process state.
        await using (var firstProcessContext = TestSupport.BuildContext())
        {
            var firstLedger = new IdempotentTriggerFireLedger(firstProcessContext, TimeProvider.System);
            var firstResult = await firstLedger.TryRecordFireAsync(new TriggerId(_triggerId), "occurrence-restart-test");
            Assert.True(firstResult);
        }

        await using var secondProcessContext = TestSupport.BuildContext();
        var secondLedger = new IdempotentTriggerFireLedger(secondProcessContext, TimeProvider.System);
        var secondResult = await secondLedger.TryRecordFireAsync(new TriggerId(_triggerId), "occurrence-restart-test");

        Assert.False(secondResult);

        var rowCount = await secondProcessContext.TriggerFireLog.CountAsync(f => f.TriggerId == _triggerId && f.FireKey == "occurrence-restart-test");
        Assert.Equal(1, rowCount);
    }

    /// <summary>Two distinct occurrence keys for the same trigger both record independently.</summary>
    [Fact]
    public async Task TryRecordFireAsync_DifferentOccurrenceKeysForSameTrigger_BothRecord()
    {
        await using var context = TestSupport.BuildContext();
        var ledger = new IdempotentTriggerFireLedger(context, TimeProvider.System);

        var first = await ledger.TryRecordFireAsync(new TriggerId(_triggerId), "occurrence-a");
        var second = await ledger.TryRecordFireAsync(new TriggerId(_triggerId), "occurrence-b");

        Assert.True(first);
        Assert.True(second);
    }

    /// <summary>After a duplicate-fire attempt fails, the same shared DbContext remains usable
    /// for further, unrelated recordings - a failed attempt must not poison the change tracker.</summary>
    [Fact]
    public async Task TryRecordFireAsync_AfterAFailedDuplicateAttempt_TheContextCanStillBeUsedForFurtherWork()
    {
        // A failed insert must leave the shared DbContext's change tracker clean, not poisoned -
        // otherwise the very next real caller (the scheduler, using one scoped context per
        // polling cycle) would fail on unrelated work after a single duplicate fire.
        await using var context = TestSupport.BuildContext();
        var ledger = new IdempotentTriggerFireLedger(context, TimeProvider.System);

        await ledger.TryRecordFireAsync(new TriggerId(_triggerId), "occurrence-x");
        var duplicate = await ledger.TryRecordFireAsync(new TriggerId(_triggerId), "occurrence-x");
        Assert.False(duplicate);

        // Unrelated further work on the same context must still succeed.
        var stillWorks = await ledger.TryRecordFireAsync(new TriggerId(_triggerId), "occurrence-y");
        Assert.True(stillWorks);
    }
}
