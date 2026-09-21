// File: FakePollableTrigger.cs
// A controllable IPollableTrigger double: fires exactly once per configured fire key, whenever
// asked, regardless of "evaluation time" - the test itself controls when it's due, rather than
// wiring up a real cron expression, to keep TriggerSchedulerServiceTests focused purely on the
// scheduler's own dispatch/idempotency logic.

using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;

namespace AgentPlatform.WorkflowRegistry.Tests.Services.TestDoubles;

/// <summary>Controllable in-memory <see cref="IPollableTrigger"/> test double.</summary>
public sealed class FakePollableTrigger : IPollableTrigger
{
    /// <summary>Computes the result for each <see cref="EvaluateAsync"/> call.</summary>
    private readonly Func<TriggerContext, TriggerResult> _evaluate;

    /// <summary>Creates a fake trigger of the given type, evaluating via the supplied callback.</summary>
    /// <param name="triggerType">The <see cref="TriggerType"/> this fake reports.</param>
    /// <param name="evaluate">Computes the <see cref="TriggerResult"/> for each call to <see cref="EvaluateAsync"/>.</param>
    public FakePollableTrigger(string triggerType, Func<TriggerContext, TriggerResult> evaluate)
    {
        TriggerType = triggerType;
        _evaluate = evaluate;
    }

    /// <summary>How many times <see cref="EvaluateAsync"/> has been called.</summary>
    public int EvaluationCount { get; private set; }

    /// <inheritdoc />
    public string TriggerType { get; }

    /// <inheritdoc />
    public Task<TriggerResult> EvaluateAsync(TriggerContext context)
    {
        EvaluationCount++;
        return Task.FromResult(_evaluate(context));
    }
}
