// File: CronTrigger.cs
// One of the two required ITrigger implementations (component-technical-specification.md §4's
// Deliverables: "At least the cron and webhook ITrigger implementations"). Implements
// IPollableTrigger so TriggerSchedulerService's RunPollingCycleAsync picks it up automatically.
//
// Idempotency without any "last checked" state: rather than remembering when this trigger was
// last evaluated, EvaluateAsync asks Cronos for every scheduled occurrence within
// [EvaluationTimeUtc - PollWindow, EvaluationTimeUtc] and, if any exist, fires using the LATEST
// one's exact UTC instant as the deterministic FireKey. Two evaluations of the same due
// occurrence - whether from a scheduler restart or an overlapping poll - always compute the same
// FireKey for that occurrence, which is exactly what lets ITriggerFireLedger's unique-constraint
// insert do the deduplication instead of this class tracking any of its own state. This does
// assume PollWindow is at least as large as the gap between two calls to EvaluateAsync for the
// same trigger - true by construction, since TriggerSchedulerService passes its own poll interval
// as PollWindow.

using Cronos;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Triggers;

/// <summary>Time-based <see cref="ITrigger"/> evaluated against a standard 5-field cron expression.</summary>
public sealed class CronTrigger : IPollableTrigger
{
    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <inheritdoc />
    public string TriggerType => "Cron";

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Deserialize context.ConfigJson into CronConfig; a missing/unparsable cron expression
    ///    faults rather than throwing, per this component's never-throw contract for ITrigger.
    /// 2. Parse the cron expression with Cronos (5-field, standard format).
    /// 3. Ask for every occurrence in [EvaluationTimeUtc - PollWindow, EvaluationTimeUtc].
    /// 4. If none, return NotDue. If at least one, fire using the latest occurrence's exact UTC
    ///    instant (ISO-8601 round-trip format) as the deterministic fire key.
    /// </remarks>
    public Task<TriggerResult> EvaluateAsync(TriggerContext context)
    {
        CronConfig? config;
        try
        {
            config = System.Text.Json.JsonSerializer.Deserialize<CronConfig>(context.ConfigJson, JsonOptions);
        }
        catch (System.Text.Json.JsonException ex)
        {
            return Task.FromResult(TriggerResult.Fault($"Cron trigger configuration is not valid JSON: {ex.Message}"));
        }

        if (config is null || string.IsNullOrWhiteSpace(config.CronExpression))
        {
            return Task.FromResult(TriggerResult.Fault("Cron trigger configuration is missing 'cronExpression'."));
        }

        CronExpression cron;
        try
        {
            cron = CronExpression.Parse(config.CronExpression);
        }
        catch (CronFormatException ex)
        {
            return Task.FromResult(TriggerResult.Fault($"'{config.CronExpression}' is not a valid cron expression: {ex.Message}"));
        }

        var windowStart = context.EvaluationTimeUtc.UtcDateTime - context.PollWindow;
        var windowEnd = context.EvaluationTimeUtc.UtcDateTime;

        var occurrences = cron.GetOccurrences(windowStart, windowEnd, fromInclusive: false, toInclusive: true).ToList();
        if (occurrences.Count == 0)
        {
            return Task.FromResult(TriggerResult.NotDue());
        }

        var latest = occurrences[^1];
        return Task.FromResult(TriggerResult.Fire(latest.ToString("O")));
    }
}
