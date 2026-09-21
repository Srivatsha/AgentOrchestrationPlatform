// File: TriggerSchedulerServiceTests.cs
// Unit tests for TriggerSchedulerService's orchestration - all fakes, no database. The key test,
// RunPollingCycleAsync_CalledTwiceForSameOccurrence_StartsOnlyOneRun, is this chunk's Definition
// of Done requirement made explicit: "Trigger evaluation is idempotent - a scheduler restart
// re-firing a cron trigger must not double-start a run (test this explicitly)." A fresh
// TriggerSchedulerService instance is constructed for the second call, sharing only the
// FakeTriggerFireLedger instance - modeling exactly "the scheduler process restarted, but the
// durable ledger survived," which is the real restart scenario this requirement is about.

using Microsoft.Extensions.Logging.Abstractions;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Services;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Tests.Services.TestDoubles;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Services;

/// <summary>Unit tests for <see cref="TriggerSchedulerService"/>'s orchestration, all against fakes.</summary>
public class TriggerSchedulerServiceTests
{
    /// <summary>Builds a <see cref="TriggerSchedulerService"/> wired against the given fakes and
    /// registered <see cref="ITrigger"/> implementations.</summary>
    private static TriggerSchedulerService BuildScheduler(
        FakeTriggerDefinitionRepository repository,
        FakeTriggerFireLedger ledger,
        FakeWorkflowRunTrigger runTrigger,
        params ITrigger[] triggers) =>
        new(triggers, repository, ledger, runTrigger, TimeProvider.System, NullLogger<TriggerSchedulerService>.Instance, TimeSpan.FromSeconds(30));

    /// <summary>A due trigger starts exactly one run.</summary>
    [Fact]
    public async Task RunPollingCycleAsync_WhenTriggerFires_StartsExactlyOneRun()
    {
        var repository = new FakeTriggerDefinitionRepository();
        var workflowId = WorkflowId.New();
        var triggerId = TriggerId.New();
        repository.Add(new TriggerDefinition(triggerId, workflowId, "Fake", "{}", isEnabled: true));

        var ledger = new FakeTriggerFireLedger();
        var runTrigger = new FakeWorkflowRunTrigger();
        var fakeTrigger = new FakePollableTrigger("Fake", _ => TriggerResult.Fire("occurrence-1"));

        var scheduler = BuildScheduler(repository, ledger, runTrigger, fakeTrigger);

        await scheduler.RunPollingCycleAsync();

        Assert.Single(runTrigger.Calls);
        Assert.Equal(workflowId, runTrigger.Calls[0].WorkflowId);
    }

    /// <summary>Two independent scheduler instances (modeling a real process restart) evaluating
    /// the same due occurrence, sharing only the durable ledger, start only one run between them.</summary>
    [Fact]
    public async Task RunPollingCycleAsync_CalledTwiceForSameOccurrence_StartsOnlyOneRun()
    {
        // This is the explicit restart-safety proof: two independent scheduler instances (as a
        // real process restart would produce), sharing only the durable ledger, both evaluate the
        // exact same due occurrence. Only the first call may start a run.
        var repository = new FakeTriggerDefinitionRepository();
        var workflowId = WorkflowId.New();
        var triggerId = TriggerId.New();
        repository.Add(new TriggerDefinition(triggerId, workflowId, "Fake", "{}", isEnabled: true));

        var sharedLedger = new FakeTriggerFireLedger();
        var runTrigger = new FakeWorkflowRunTrigger();

        var firstProcessTrigger = new FakePollableTrigger("Fake", _ => TriggerResult.Fire("same-occurrence"));
        var firstScheduler = BuildScheduler(repository, sharedLedger, runTrigger, firstProcessTrigger);
        await firstScheduler.RunPollingCycleAsync();

        // Simulate a process restart: a brand-new TriggerSchedulerService and a brand-new
        // ITrigger instance, re-evaluating the same due occurrence from scratch.
        var secondProcessTrigger = new FakePollableTrigger("Fake", _ => TriggerResult.Fire("same-occurrence"));
        var secondScheduler = BuildScheduler(repository, sharedLedger, runTrigger, secondProcessTrigger);
        await secondScheduler.RunPollingCycleAsync();

        Assert.Single(runTrigger.Calls);
    }

    /// <summary>A trigger reporting "not due" never causes a run to start.</summary>
    [Fact]
    public async Task RunPollingCycleAsync_WhenTriggerNotDue_NeverCallsRunTrigger()
    {
        var repository = new FakeTriggerDefinitionRepository();
        repository.Add(new TriggerDefinition(TriggerId.New(), WorkflowId.New(), "Fake", "{}", isEnabled: true));

        var ledger = new FakeTriggerFireLedger();
        var runTrigger = new FakeWorkflowRunTrigger();
        var fakeTrigger = new FakePollableTrigger("Fake", _ => TriggerResult.NotDue());

        var scheduler = BuildScheduler(repository, ledger, runTrigger, fakeTrigger);
        await scheduler.RunPollingCycleAsync();

        Assert.Empty(runTrigger.Calls);
    }

    /// <summary>A trigger that throws (violating its own never-throw contract) neither propagates
    /// nor prevents other registered triggers from still being evaluated in the same cycle.</summary>
    [Fact]
    public async Task RunPollingCycleAsync_WhenTriggerThrows_DoesNotPropagateAndOtherTriggersStillEvaluate()
    {
        // LSP: "every ITrigger must be safely callable by the scheduler even if misconfigured."
        // A misbehaving trigger that violates the never-throw contract must not take down the
        // whole polling cycle for every other registered trigger.
        var repository = new FakeTriggerDefinitionRepository();
        var badWorkflowId = WorkflowId.New();
        var goodWorkflowId = WorkflowId.New();
        repository.Add(new TriggerDefinition(TriggerId.New(), badWorkflowId, "Bad", "{}", isEnabled: true));
        repository.Add(new TriggerDefinition(TriggerId.New(), goodWorkflowId, "Good", "{}", isEnabled: true));

        var ledger = new FakeTriggerFireLedger();
        var runTrigger = new FakeWorkflowRunTrigger();
        var badTrigger = new FakePollableTrigger("Bad", _ => throw new InvalidOperationException("misconfigured"));
        var goodTrigger = new FakePollableTrigger("Good", _ => TriggerResult.Fire("occurrence"));

        var scheduler = BuildScheduler(repository, ledger, runTrigger, badTrigger, goodTrigger);

        var exception = await Record.ExceptionAsync(() => scheduler.RunPollingCycleAsync());

        Assert.Null(exception);
        Assert.Single(runTrigger.Calls);
        Assert.Equal(goodWorkflowId, runTrigger.Calls[0].WorkflowId);
    }

    /// <summary>A disabled trigger definition is never evaluated or fired.</summary>
    [Fact]
    public async Task RunPollingCycleAsync_IgnoresDisabledTriggers()
    {
        var repository = new FakeTriggerDefinitionRepository();
        repository.Add(new TriggerDefinition(TriggerId.New(), WorkflowId.New(), "Fake", "{}", isEnabled: false));

        var ledger = new FakeTriggerFireLedger();
        var runTrigger = new FakeWorkflowRunTrigger();
        var fakeTrigger = new FakePollableTrigger("Fake", _ => TriggerResult.Fire("occurrence"));

        var scheduler = BuildScheduler(repository, ledger, runTrigger, fakeTrigger);
        await scheduler.RunPollingCycleAsync();

        Assert.Empty(runTrigger.Calls);
    }

    /// <summary>Firing a webhook trigger id that doesn't resolve to any known, enabled trigger
    /// returns a faulted result rather than throwing.</summary>
    [Fact]
    public async Task FireWebhookTriggerAsync_UnknownTrigger_ReturnsFaultedWithoutThrowing()
    {
        var repository = new FakeTriggerDefinitionRepository();
        var ledger = new FakeTriggerFireLedger();
        var runTrigger = new FakeWorkflowRunTrigger();
        var scheduler = BuildScheduler(repository, ledger, runTrigger);

        var result = await scheduler.FireWebhookTriggerAsync(TriggerId.New(), "any-secret", null, null);

        Assert.True(result.Faulted);
        Assert.Empty(runTrigger.Calls);
    }
}
