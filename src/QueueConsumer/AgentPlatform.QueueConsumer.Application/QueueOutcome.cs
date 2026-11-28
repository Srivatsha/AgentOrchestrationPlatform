// File: QueueOutcome.cs
// Decides what a finished run means for its queue item (build-queue-consumer, pre-start condition C3). The Runner records the status the engine reached, and that is NOT the
// same as "the work succeeded": WorkflowOrchestration.FinalStatusOf records any normal end as Completed and carries success or failure in the output's Succeeded flag, so a run
// that ends on a failing terminal node is Completed with Succeeded=false. The item must fail then, so this reads the recorded output:
//   Completed, output Succeeded not false  -> the item is Successful.
//   Completed, output Succeeded = false     -> the item fails (the workflow ended on a failure path).
//   Failed                                  -> the item fails, with the recorded error category and detail.
//   Cancelled (including a rejected approval, spec section 23) -> the item fails, with the recorded cancel reason if any.
// A failing outcome carries a sanitized, capped message (QueueErrorText) ending with the run id. Pure: no I/O.

namespace AgentPlatform.QueueConsumer.Application;

using System.Text.Json;

using AgentPlatform.QueuesService.Application.Models;

/// <summary>What a finished run means for its item.</summary>
/// <param name="Succeeded">True when the item is to be completed; false when it is to be failed.</param>
/// <param name="FailureMessage">For a failure, the sanitized message to store on the item; null on success.</param>
/// <param name="OutputJson">For a success, the small JSON stored as the item's output (run id and attempt); null on failure.</param>
public sealed record QueueOutcome(bool Succeeded, string? FailureMessage, string? OutputJson);

/// <summary>Maps a finished run to a queue item outcome.</summary>
public static class QueueOutcomeMapper
{
    /// <summary>Maps one finished run.</summary>
    /// <param name="run">The finished run with what the Runner recorded.</param>
    /// <param name="sharedFilter">The shared run-text redaction filter (applied before the local error-text rules); optional.</param>
    /// <returns>The outcome.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the recorded output (when there is one) for Succeeded, OutputSummary, FinalNodeId and CancelReason, case-insensitively; an unreadable output counts as absent.
    /// 2. Completed with Succeeded not false is a success; its item output is {"runId","attempt"} (the run's own output stays with the run), plus the result the End step DECLARED
    ///    (queueItemResult only, capped and redacted: see QueueResultReader) as "result", or "resultError" when a declared result could not be stored.
    /// 3. Everything else is a failure whose raw text is the failure-path summary, the recorded error category and detail, or the cancel reason, sanitized by QueueErrorText.
    /// </remarks>
    public static QueueOutcome Map(FinishedItemRun run, Func<string, string>? sharedFilter = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        var output = ReadOutput(run.OutputPayloadJson);

        if (string.Equals(run.RunStatus, "Completed", StringComparison.Ordinal) && output.Succeeded != false)
        {
            return new QueueOutcome(true, null, SuccessOutput(run, sharedFilter));
        }

        string raw;
        if (string.Equals(run.RunStatus, "Completed", StringComparison.Ordinal))
        {
            raw = "The workflow ended on a failure path"
                + (string.IsNullOrWhiteSpace(output.FinalNodeId) ? string.Empty : $" (node {output.FinalNodeId})")
                + (string.IsNullOrWhiteSpace(output.Summary) ? "." : $": {output.Summary}");
        }
        else if (string.Equals(run.RunStatus, "Cancelled", StringComparison.Ordinal))
        {
            raw = "The run was cancelled" + (string.IsNullOrWhiteSpace(output.CancelReason) ? "." : $": {output.CancelReason}");
        }
        else
        {
            var parts = new[] { run.ErrorCategory, run.ErrorDetail }.Where(p => !string.IsNullOrWhiteSpace(p));
            var recorded = string.Join(": ", parts);
            raw = string.IsNullOrWhiteSpace(recorded) ? "The run failed before it recorded a result." : $"The run failed. {recorded}";
        }

        return new QueueOutcome(false, QueueErrorText.Build(raw, run.RunId, sharedFilter), null);
    }

    /// <summary>Builds a successful item's output: run id and attempt, plus the declared result or the reason it could not be stored (build-queue-dispatch, QD-A07).</summary>
    private static string SuccessOutput(FinishedItemRun run, Func<string, string>? sharedFilter)
    {
        var reading = QueueResultReader.Read(run.OutputPayloadJson, sharedFilter);
        if (reading.ResultJson is { } resultJson)
        {
            // The result is already compact, redacted JSON; embed it as a JSON value rather than as text.
            return "{\"runId\":" + JsonSerializer.Serialize(run.RunId) + ",\"attempt\":" + run.Attempt.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"result\":" + resultJson + "}";
        }

        return reading.ResultError is { } error
            ? JsonSerializer.Serialize(new { runId = run.RunId, attempt = run.Attempt, resultError = error })
            : JsonSerializer.Serialize(new { runId = run.RunId, attempt = run.Attempt });
    }

    /// <summary>The parts of a recorded run output the mapper reads.</summary>
    private sealed record RecordedOutput(bool? Succeeded, string? Summary, string? FinalNodeId, string? CancelReason);

    /// <summary>Reads the recorded output; anything unreadable is "nothing recorded".</summary>
    private static RecordedOutput ReadOutput(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new RecordedOutput(null, null, null, null);
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return new RecordedOutput(null, null, null, null);
            }

            bool? succeeded = null;
            string? summary = null, finalNode = null, cancelReason = null;
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                switch (property.Name.ToLowerInvariant())
                {
                    case "succeeded" when property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                        succeeded = property.Value.GetBoolean();
                        break;
                    case "outputsummary" when property.Value.ValueKind == JsonValueKind.String:
                        summary = property.Value.GetString();
                        break;
                    case "finalnodeid" when property.Value.ValueKind == JsonValueKind.String:
                        finalNode = property.Value.GetString();
                        break;
                    case "cancelreason" when property.Value.ValueKind == JsonValueKind.String:
                        cancelReason = property.Value.GetString();
                        break;
                }
            }

            return new RecordedOutput(succeeded, summary, finalNode, cancelReason);
        }
        catch (JsonException)
        {
            return new RecordedOutput(null, null, null, null);
        }
    }
}
