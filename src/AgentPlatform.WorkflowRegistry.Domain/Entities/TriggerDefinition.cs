// File: TriggerDefinition.cs
// Domain shape for one registry.Triggers row - the persisted configuration an ITrigger
// implementation (Application/Interfaces/ITrigger.cs) evaluates against. Kept separate from the
// ITrigger interface itself: this is data ("a Cron trigger configured with this cron
// expression, for this workflow"), ITrigger is behavior ("how a Cron trigger decides whether
// it's due").

namespace AgentPlatform.WorkflowRegistry.Domain.Entities;

/// <summary>One configured trigger, persisted as a <c>registry.Triggers</c> row.</summary>
public sealed class TriggerDefinition
{
    /// <summary>The trigger's identity.</summary>
    public ValueObjects.TriggerId TriggerId { get; }

    /// <summary>The workflow this trigger starts runs of.</summary>
    public ValueObjects.WorkflowId WorkflowId { get; }

    /// <summary>The discriminator matching an <c>ITrigger.TriggerType</c> (<c>"Cron"</c>,
    /// <c>"Webhook"</c>, <c>"FileArrival"</c>, <c>"QueueMessage"</c>).</summary>
    public string TriggerType { get; }

    /// <summary>Trigger-type-specific configuration, opaque to this component (e.g. a cron
    /// expression, or a webhook's shared-secret hash), stored as JSON.</summary>
    public string ConfigJson { get; }

    /// <summary>Whether the scheduler/webhook endpoint should evaluate this trigger at all.</summary>
    public bool IsEnabled { get; }

    /// <summary>
    /// Creates a trigger definition from already-validated persisted state.
    /// </summary>
    /// <param name="triggerId">The trigger's identity.</param>
    /// <param name="workflowId">The workflow this trigger starts runs of.</param>
    /// <param name="triggerType">Non-empty type discriminator.</param>
    /// <param name="configJson">Non-null (possibly empty-object) JSON configuration.</param>
    /// <param name="isEnabled">Whether this trigger is currently active.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="triggerType"/> is
    /// null/whitespace or <paramref name="configJson"/> is null.</exception>
    public TriggerDefinition(
        ValueObjects.TriggerId triggerId,
        ValueObjects.WorkflowId workflowId,
        string triggerType,
        string configJson,
        bool isEnabled)
    {
        if (string.IsNullOrWhiteSpace(triggerType))
        {
            throw new ArgumentException("Trigger type must not be null or blank.", nameof(triggerType));
        }

        ArgumentNullException.ThrowIfNull(configJson);

        TriggerId = triggerId;
        WorkflowId = workflowId;
        TriggerType = triggerType;
        ConfigJson = configJson;
        IsEnabled = isEnabled;
    }
}
