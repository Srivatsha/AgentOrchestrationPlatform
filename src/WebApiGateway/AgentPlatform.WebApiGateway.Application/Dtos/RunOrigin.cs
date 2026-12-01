// File: RunOrigin.cs
// The read-model shapes for "who or what started this run" and "where it ran" (build-run-origin), and the one place that
// turns the raw facts of a run row (user, trigger, queue, intake, rerun) into the label the Console prints. Names only: a person's
// display name, a queue, intake or workflow name, a machine name, a Runner ID and an OS account name. Never a credential.

namespace AgentPlatform.WebApiGateway.Application.Dtos;

/// <summary>Who or what started a run.</summary>
/// <param name="Kind">Person, Queue, Email, Schedule or Webhook.</param>
/// <param name="Label">The text to show, final as sent (for a re-run by a person it already ends with " · Run again").</param>
/// <param name="IsRerun">True when the run repeats an earlier run (RerunOfRunId is set).</param>
public sealed record RunStartedBy(string Kind, string Label, bool IsRerun);

/// <summary>The Runner a run started on (or resumed on).</summary>
/// <param name="MachineName">The machine name.</param>
/// <param name="RunnerId">The Runner's stable ID.</param>
/// <param name="RunAs">The OS account the Runner runs as.</param>
public sealed record RunHost(string MachineName, string RunnerId, string RunAs);

/// <summary>The Runner a run continued on after a wait, shown only when it differs from the Runner it started on.</summary>
/// <param name="MachineName">The machine name.</param>
/// <param name="RunnerId">The Runner's stable ID.</param>
/// <param name="RunAs">The OS account the Runner runs as.</param>
/// <param name="After">"approval" or "timer".</param>
public sealed record RunResumedHost(string MachineName, string RunnerId, string RunAs, string After);

/// <summary>The fixed vocabulary and label rules of run origin.</summary>
public static class RunOrigin
{
    /// <summary>A run started by a person (including "Run again").</summary>
    public const string Person = "Person";

    /// <summary>A run started by a Queue trigger.</summary>
    public const string Queue = "Queue";

    /// <summary>A run started by an email intake.</summary>
    public const string Email = "Email";

    /// <summary>A run started by a Cron (schedule) trigger.</summary>
    public const string Schedule = "Schedule";

    /// <summary>A run started by a Webhook trigger.</summary>
    public const string Webhook = "Webhook";

    /// <summary>The kinds the list filter accepts.</summary>
    public static readonly IReadOnlyList<string> Kinds = new[] { Person, Queue, Email, Schedule, Webhook };

    /// <summary>Parses a kind filter value, ignoring case.</summary>
    /// <param name="value">The raw query value.</param>
    /// <param name="kind">The canonical kind when valid.</param>
    /// <returns>True when the value names a kind.</returns>
    public static bool TryParseKind(string? value, out string kind)
    {
        kind = Kinds.FirstOrDefault(k => string.Equals(k, value?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? string.Empty;
        return kind.Length > 0;
    }

    /// <summary>Builds the "Started by" value of a run from the facts on its row.</summary>
    /// <param name="kind">The kind the query derived (Person, Queue, Email, Schedule or Webhook).</param>
    /// <param name="userDisplayName">The starting user's display name, or null.</param>
    /// <param name="queueName">The consumed queue's name for a Queue trigger, or null.</param>
    /// <param name="intakeName">The email intake's name for an email-born run, or null.</param>
    /// <param name="workflowName">The workflow's name; a Cron or Webhook trigger has no name of its own, so this stands in for it.</param>
    /// <param name="isRerun">True when RerunOfRunId is set.</param>
    /// <returns>The kind, final label and re-run flag.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Person: the display name (or "Unknown" when the user is gone), plus " · Run again" for a re-run.
    /// 2. Queue, Email: "Queue · name" and "Email · name"; the type alone when the name is unknown.
    /// 3. Schedule, Webhook: "Schedule · workflow" and "Webhook · workflow".
    /// </remarks>
    public static RunStartedBy Build(string kind, string? userDisplayName, string? queueName, string? intakeName, string? workflowName, bool isRerun)
    {
        string Typed(string type, string? name) => string.IsNullOrWhiteSpace(name) ? type : type + " · " + name;
        return kind switch
        {
            Queue => new RunStartedBy(Queue, Typed(Queue, queueName), isRerun),
            Email => new RunStartedBy(Email, Typed(Email, intakeName), isRerun),
            Schedule => new RunStartedBy(Schedule, Typed(Schedule, workflowName), isRerun),
            Webhook => new RunStartedBy(Webhook, Typed(Webhook, workflowName), isRerun),
            _ => new RunStartedBy(Person, (string.IsNullOrWhiteSpace(userDisplayName) ? "Unknown" : userDisplayName) + (isRerun ? " · Run again" : string.Empty), isRerun),
        };
    }
}
