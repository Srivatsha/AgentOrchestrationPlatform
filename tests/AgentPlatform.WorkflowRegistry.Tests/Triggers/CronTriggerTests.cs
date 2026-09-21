// File: CronTriggerTests.cs
// Unit tests for CronTrigger, with a fake TriggerContext per this chunk's own testing checklist
// ("Each ITrigger implementation tested in isolation with a fake TriggerContext"). No database.

using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Triggers;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Triggers;

/// <summary>Unit tests for <see cref="CronTrigger"/>.</summary>
public class CronTriggerTests
{
    /// <summary>Builds a fake <see cref="TriggerContext"/> wrapping the given cron expression,
    /// evaluation time, and poll window.</summary>
    private static TriggerContext BuildContext(string cronExpression, DateTimeOffset evaluationTimeUtc, TimeSpan pollWindow) => new()
    {
        TriggerId = TriggerId.New(),
        WorkflowId = WorkflowId.New(),
        ConfigJson = $"{{\"cronExpression\":\"{cronExpression}\"}}",
        EvaluationTimeUtc = evaluationTimeUtc,
        PollWindow = pollWindow
    };

    /// <summary>An occurrence that falls inside the poll window is reported as due.</summary>
    [Fact]
    public async Task EvaluateAsync_WhenOccurrenceFallsWithinPollWindow_Fires()
    {
        var trigger = new CronTrigger();
        // "every minute" - evaluating 10 seconds after a fresh minute boundary with a 30s poll
        // window should find the just-passed minute boundary as a due occurrence.
        var now = new DateTimeOffset(2026, 1, 1, 12, 5, 10, TimeSpan.Zero);
        var context = BuildContext("* * * * *", now, TimeSpan.FromSeconds(30));

        var result = await trigger.EvaluateAsync(context);

        Assert.True(result.ShouldFire);
        Assert.False(result.Faulted);
        Assert.NotNull(result.FireKey);
    }

    /// <summary>No occurrence inside the poll window is reported as not due.</summary>
    [Fact]
    public async Task EvaluateAsync_WhenNoOccurrenceInWindow_DoesNotFire()
    {
        var trigger = new CronTrigger();
        // Once a day at midnight - evaluating at noon with a 30s window should never be due.
        var now = new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
        var context = BuildContext("0 0 * * *", now, TimeSpan.FromSeconds(30));

        var result = await trigger.EvaluateAsync(context);

        Assert.False(result.ShouldFire);
        Assert.False(result.Faulted);
    }

    /// <summary>Two separate evaluations of the same due occurrence compute the identical fire
    /// key - the property TriggerSchedulerService's idempotency guarantee depends on.</summary>
    [Fact]
    public async Task EvaluateAsync_SameOccurrenceEvaluatedTwice_ProducesSameFireKey()
    {
        // This is the property TriggerSchedulerService's idempotency guarantee depends on: two
        // separate evaluations of the same due occurrence (e.g. across a scheduler restart) must
        // compute the identical FireKey, so ITriggerFireLedger's unique-constraint insert can
        // deduplicate them.
        var trigger = new CronTrigger();
        var now = new DateTimeOffset(2026, 1, 1, 12, 5, 10, TimeSpan.Zero);
        var contextA = BuildContext("* * * * *", now, TimeSpan.FromSeconds(30));
        var contextB = BuildContext("* * * * *", now.AddSeconds(2), TimeSpan.FromSeconds(30));

        var resultA = await trigger.EvaluateAsync(contextA);
        var resultB = await trigger.EvaluateAsync(contextB);

        Assert.True(resultA.ShouldFire);
        Assert.True(resultB.ShouldFire);
        Assert.Equal(resultA.FireKey, resultB.FireKey);
    }

    /// <summary>An unparseable cron expression faults rather than firing or throwing.</summary>
    [Fact]
    public async Task EvaluateAsync_WithInvalidCronExpression_Faults()
    {
        var trigger = new CronTrigger();
        var context = BuildContext("not a cron expression", DateTimeOffset.UtcNow, TimeSpan.FromSeconds(30));

        var result = await trigger.EvaluateAsync(context);

        Assert.True(result.Faulted);
        Assert.False(result.ShouldFire);
    }

    /// <summary>Malformed (non-JSON) configuration faults rather than throwing, honoring the
    /// never-throw contract on <see cref="AgentPlatform.WorkflowRegistry.Application.Interfaces.ITrigger"/>.</summary>
    [Fact]
    public async Task EvaluateAsync_NeverThrows_EvenWithMalformedConfig()
    {
        var trigger = new CronTrigger();
        var context = new TriggerContext
        {
            TriggerId = TriggerId.New(),
            WorkflowId = WorkflowId.New(),
            ConfigJson = "not json at all {{{",
            EvaluationTimeUtc = DateTimeOffset.UtcNow
        };

        var result = await trigger.EvaluateAsync(context);

        Assert.True(result.Faulted);
    }
}
