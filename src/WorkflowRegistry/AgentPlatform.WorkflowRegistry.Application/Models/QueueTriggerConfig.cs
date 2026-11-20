// File: QueueTriggerConfig.cs
// The JSON shape of a Queue trigger's registry.Triggers.ConfigJson - {"queueId":"<guid>","maxConcurrency":2} - and its one parser, shared by the trigger admin service (which
// writes it), the QueueTrigger (which validates it) and the queue worker (which reads it every cycle). Strict: a missing or empty queue id, or a limit below 1, is not a
// configuration, so a hand-edited row can never make the worker claim from "no queue" or with a limit of zero.

namespace AgentPlatform.WorkflowRegistry.Application.Models;

using System.Text.Json;

/// <summary>A parsed Queue trigger configuration.</summary>
/// <param name="QueueId">The queue the trigger consumes.</param>
/// <param name="MaxConcurrency">The most runs of the trigger active at once (at least 1).</param>
public sealed record QueueTriggerConfig(Guid QueueId, int MaxConcurrency)
{
    /// <summary>The trigger type name stored in registry.Triggers.TriggerType.</summary>
    public const string TriggerType = "Queue";

    /// <summary>Serializes the configuration to the stored JSON.</summary>
    /// <returns>The ConfigJson text.</returns>
    public string ToJson() => JsonSerializer.Serialize(new Wire { QueueId = QueueId, MaxConcurrency = MaxConcurrency });

    /// <summary>Parses a stored configuration.</summary>
    /// <param name="configJson">The ConfigJson text.</param>
    /// <param name="config">The parsed configuration when valid.</param>
    /// <returns>True when the text is valid JSON with a non-empty queue id and a limit of at least 1.</returns>
    public static bool TryParse(string? configJson, out QueueTriggerConfig config)
    {
        config = new QueueTriggerConfig(Guid.Empty, 0);
        if (string.IsNullOrWhiteSpace(configJson))
        {
            return false;
        }

        try
        {
            var wire = JsonSerializer.Deserialize<Wire>(configJson, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (wire is null || wire.QueueId == Guid.Empty || wire.MaxConcurrency < 1)
            {
                return false;
            }

            config = new QueueTriggerConfig(wire.QueueId, wire.MaxConcurrency);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The stored wire shape (camelCase on write, case-insensitive on read).</summary>
    private sealed class Wire
    {
        [System.Text.Json.Serialization.JsonPropertyName("queueId")]
        public Guid QueueId { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("maxConcurrency")]
        public int MaxConcurrency { get; set; }
    }
}
