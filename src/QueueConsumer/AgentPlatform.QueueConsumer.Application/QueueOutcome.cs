// File: QueueOutcome.cs
// Decides what a finished run means for its queue item (build-queue-consumer, pre-start condition C3). The Runner records the status the engine reached, and that is NOT the
// same as "the work succeeded": WorkflowOrchestration.FinalStatusOf records any normal end as Completed and carries success or failure in the output's Succeeded flag, so a run
// that ends on a failing terminal node is Completed with Succeeded=false. The item must fail then, so this reads the recorded output:
//   Completed, output Succeeded not false  -> the item is Successful.
//   Completed, output Succeeded = false     -> the item fails (the workflow ended on a failure path).
//   Failed                                  -> the item fails. A run the Runner stopped on a failed step (build-run-failure-status) names the step and its reason in
//                                              its output ("The run failed at step 'Read table': ..."); any other Failed run carries the recorded error category and detail.
//   Cancelled (including a rejected approval, spec section 23) -> the item fails, with the recorded cancel reason if any.
// build-queue-dispatch (owner decisions 2026-11-28): every outcome also says WHAT KIND it is and carries the OutputData to store (new shape, QueueTerminalReader):
//   Completed + Succeeded=false AND a declared failure (the End step ended Failed: queueDeclared plus queueFailure)   Business: reasonCode and message from the terminal output's queueFailure (else BUSINESS_FAILED), NOT retried.
//   Cancelled with CancelReason "ApprovalRejected" (a rejected approval, the Runner's RunEndClassifier)   Business APPROVAL_REJECTED, NOT retried.
//   Cancelled for any other reason (a person cancelled)       outcome Cancelled, no category, not a failure of the work; not retried (a cancel is final).
//   Failed run, Completed + Succeeded=false without a declared failure, or anything else                               System: a platform reason code (RUN_ABANDONED for a run that never reached the engine, else the recorded error category
//                                                             in capitals, else RUN_FAILED) and a plain message; retried as before, up to the queue's MaxRetries.
// A failing outcome carries a sanitized, capped message (QueueErrorText) ending with the run id. Pure: no I/O.

namespace AgentPlatform.QueueConsumer.Application;

using System.Text;
using System.Text.Json;

using AgentPlatform.QueuesService.Application.Models;

/// <summary>What kind of ending a run was.</summary>
public enum QueueOutcomeKind
{
    /// <summary>The work succeeded.</summary>
    Successful,

    /// <summary>The work failed (Business or System).</summary>
    Failed,

    /// <summary>A person cancelled the run.</summary>
    Cancelled,
}

/// <summary>What a finished run means for its item.</summary>
/// <param name="Succeeded">True when the item is to be completed; false when it is to be failed (a cancelled run is not a success).</param>
/// <param name="FailureMessage">For a non-success, the sanitized message to store on the item (ends with the run id); null on success.</param>
/// <param name="OutputJson">The OutputData to store on the item at the end of this attempt, success or not (see QueueTerminalReader).</param>
/// <param name="Kind">Successful, Failed or Cancelled.</param>
/// <param name="Category">Business or System for a failure; null for a success and for a cancel.</param>
/// <param name="ReasonCode">The failure's reason code (capitals, digits, underscore, at most 50); null for a success and for a cancel.</param>
/// <param name="ErrorMessage">The failure's plain message (redacted, at most 500 characters); null for a success.</param>
/// <param name="AllowRetry">False when the item must go straight to its final state even if retries remain (Business failure, cancel).</param>
/// <param name="LastStep">The node id of the last step the run executed, when the run recorded it.</param>
public sealed record QueueOutcome(
    bool Succeeded,
    string? FailureMessage,
    string? OutputJson,
    QueueOutcomeKind Kind = QueueOutcomeKind.Successful,
    string? Category = null,
    string? ReasonCode = null,
    string? ErrorMessage = null,
    bool AllowRetry = true,
    string? LastStep = null);

/// <summary>Maps a finished run to a queue item outcome.</summary>
public static class QueueOutcomeMapper
{
    /// <summary>The category of a failure the workflow chose (End step Failed, rejected approval).</summary>
    public const string BusinessCategory = "Business";

    /// <summary>The category of every other failure.</summary>
    public const string SystemCategory = "System";

    /// <summary>The reason code of a rejected approval.</summary>
    public const string ApprovalRejectedCode = "APPROVAL_REJECTED";

    /// <summary>The reason code of a run that never reached the engine or was abandoned.</summary>
    public const string RunAbandonedCode = "RUN_ABANDONED";

    /// <summary>The reason code of a failed run that recorded no error category.</summary>
    public const string RunFailedCode = "RUN_FAILED";

    /// <summary>The CancelReason the Runner records for a rejected approval (RunEndClassifier.ApprovalRejected).</summary>
    public const string ApprovalRejectedCancelReason = "ApprovalRejected";

    /// <summary>The fixed detail the consumer records for a run that never reached the engine (see QueueConsumerCycle); it maps to RUN_ABANDONED.</summary>
    public const string UndispatchedDetail = "The run was never picked up by the orchestration engine; it is retried.";

    /// <summary>Maps one finished run.</summary>
    /// <param name="run">The finished run with what the Runner recorded.</param>
    /// <param name="sharedFilter">The shared run-text redaction filter (applied before the local error-text rules); optional.</param>
    /// <param name="dataFilter">The secrets-only filter for the item data (result and reporting fields; emails kept); optional, falls back to <paramref name="sharedFilter"/>.</param>
    /// <returns>The outcome.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the recorded output (when there is one) for Succeeded, OutputSummary, FinalNodeId, CancelReason and the failed step (FailedNodeId, FailedNodeName, FailureReason), case-insensitively; an unreadable output counts as absent. Read the
    ///    terminal output's declared result, fields and Business failure (QueueTerminalReader).
    /// 2. Completed with Succeeded not false is a success; its OutputData is {v, outcome Successful, result?, fields?}.
    /// 3. Completed with Succeeded=false is a Business failure ONLY when the End step declared it (sentinel queueDeclared plus a queueFailure object): reason and message from queueFailure, else BUSINESS_FAILED and a plain message; not retried.
    ///    Completed with Succeeded=false and no declared failure (a broken step the run did not stop on) is a System failure, retried (owner fix B, 2026-11-28).
    /// 4. Cancelled with CancelReason ApprovalRejected is a Business failure APPROVAL_REJECTED; not retried. Any other Cancelled is outcome Cancelled (no category); not retried.
    /// 5. Everything else is a System failure with a platform reason code and the sanitized recorded text; retried as before.
    /// </remarks>
    public static QueueOutcome Map(FinishedItemRun run, Func<string, string>? sharedFilter = null, Func<string, string>? dataFilter = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        var output = ReadOutput(run.OutputPayloadJson);
        var terminal = QueueTerminalReader.Read(run.OutputPayloadJson, sharedFilter, dataFilter);
        var lastStep = SafeStep(output.FinalNodeId);

        if (string.Equals(run.RunStatus, "Completed", StringComparison.Ordinal) && output.Succeeded != false)
        {
            return new QueueOutcome(true, null, QueueTerminalReader.BuildOutputData("Successful", terminal.Result, terminal.FieldsJson, terminal.FieldsError), QueueOutcomeKind.Successful, LastStep: lastStep);
        }

        if (string.Equals(run.RunStatus, "Completed", StringComparison.Ordinal) && terminal.FailureDeclared)
        {
            var reason = terminal.FailureReasonCode ?? QueueTerminalReader.DefaultBusinessReason;
            var message = terminal.FailureMessage ?? QueueTerminalReader.DefaultBusinessMessage;
            return Business(run, reason, message, QueueTerminalReader.BuildOutputData("Failed", terminal.Result, terminal.FieldsJson, terminal.FieldsError), lastStep, sharedFilter);
        }

        if (string.Equals(run.RunStatus, "Cancelled", StringComparison.Ordinal))
        {
            if (string.Equals(output.CancelReason, ApprovalRejectedCancelReason, StringComparison.OrdinalIgnoreCase))
            {
                return Business(run, ApprovalRejectedCode, "The approval was rejected.", QueueTerminalReader.BuildOutputData("Failed", new QueueItemResultReading(null, null), null, null), lastStep, sharedFilter);
            }

            var rawCancel = "The run was cancelled" + (string.IsNullOrWhiteSpace(output.CancelReason) ? "." : $": {output.CancelReason}");
            var cancelText = QueueErrorText.Build(rawCancel, run.RunId, sharedFilter);
            return new QueueOutcome(
                false, cancelText, QueueTerminalReader.BuildOutputData("Cancelled", new QueueItemResultReading(null, null), null, null),
                QueueOutcomeKind.Cancelled, null, null, BodyOf(cancelText), false, lastStep);
        }

        string raw;
        if (string.Equals(run.RunStatus, "Completed", StringComparison.Ordinal))
        {
            // Ended unsuccessfully without the End step declaring a failure: a broken step, never a decision of the workflow.
            raw = "The run ended unsuccessfully without a declared business failure"
                + (string.IsNullOrWhiteSpace(output.FinalNodeId) ? string.Empty : $" (node {output.FinalNodeId})")
                + (string.IsNullOrWhiteSpace(output.Summary) ? "." : $": {output.Summary}");
        }
        else if (!string.IsNullOrWhiteSpace(output.FailureReason))
        {
            var stepName = string.IsNullOrWhiteSpace(output.FailedNodeName) ? output.FailedNodeId : output.FailedNodeName;
            raw = string.IsNullOrWhiteSpace(stepName)
                ? $"The run failed: {output.FailureReason}"
                : $"The run failed at step '{stepName}': {output.FailureReason}";
        }
        else
        {
            var parts = new[] { run.ErrorCategory, run.ErrorDetail }.Where(p => !string.IsNullOrWhiteSpace(p));
            var recorded = string.Join(": ", parts);
            raw = string.IsNullOrWhiteSpace(recorded) ? "The run failed before it recorded a result." : $"The run failed. {recorded}";
        }


        var failureText = QueueErrorText.Build(raw, run.RunId, sharedFilter);
        return new QueueOutcome(
            false, failureText, QueueTerminalReader.BuildOutputData("Failed", new QueueItemResultReading(null, null), null, null),
            QueueOutcomeKind.Failed, SystemCategory, SystemReasonCode(run), BodyOf(failureText), true, lastStep);
    }

    /// <summary>Builds a Business failure (never retried).</summary>
    private static QueueOutcome Business(FinishedItemRun run, string reason, string message, string outputJson, string? lastStep, Func<string, string>? sharedFilter)
    {
        var itemText = QueueErrorText.Build(message, run.RunId, sharedFilter);
        return new QueueOutcome(false, itemText, outputJson, QueueOutcomeKind.Failed, BusinessCategory, reason, QueueTerminalReader.CleanMessage(message, sharedFilter), false, lastStep);
    }

    /// <summary>The platform reason code of a System failure.</summary>
    private static string SystemReasonCode(FinishedItemRun run)
    {
        if (!string.IsNullOrWhiteSpace(run.ErrorDetail) && run.ErrorDetail.Contains("never picked up by the orchestration engine", StringComparison.Ordinal))
        {
            return RunAbandonedCode;
        }

        var category = run.ErrorCategory;
        if (string.IsNullOrWhiteSpace(category) || category.Length > 40 || !category.All(char.IsLetter))
        {
            return RunFailedCode;
        }

        var builder = new StringBuilder();
        for (var i = 0; i < category.Length; i++)
        {
            if (i > 0 && char.IsUpper(category[i]) && char.IsLower(category[i - 1]))
            {
                builder.Append('_');
            }

            builder.Append(char.ToUpperInvariant(category[i]));
        }

        return builder.ToString();
    }

    /// <summary>The item message without its trailing run-id marker, cut at 500 characters (the plain message stored in the attempt).</summary>
    private static string BodyOf(string itemText)
    {
        var marker = itemText.LastIndexOf(" [run ", StringComparison.Ordinal);
        var body = marker > 0 ? itemText[..marker] : itemText;
        return body.Length > QueueTerminalReader.MaxFailureMessageLength ? body[..QueueTerminalReader.MaxFailureMessageLength] : body;
    }

    /// <summary>A node id safe to store (letters, digits and the usual id punctuation, at most 100 characters), else null.</summary>
    private static string? SafeStep(string? nodeId)
    {
        if (string.IsNullOrWhiteSpace(nodeId) || nodeId.Length > 100 || !nodeId.All(c => char.IsLetterOrDigit(c) || c is '_' or '-' or '.' or ':'))
        {
            return null;
        }

        return nodeId;
    }

    /// <summary>The parts of a recorded run output the mapper reads.</summary>
    private sealed record RecordedOutput(bool? Succeeded, string? Summary, string? FinalNodeId, string? CancelReason, string? FailedNodeId = null, string? FailedNodeName = null, string? FailureReason = null);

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
            string? summary = null, finalNode = null, cancelReason = null, failedNodeId = null, failedNodeName = null, failureReason = null;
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
                    case "failednodeid" when property.Value.ValueKind == JsonValueKind.String:
                        failedNodeId = property.Value.GetString();
                        break;
                    case "failednodename" when property.Value.ValueKind == JsonValueKind.String:
                        failedNodeName = property.Value.GetString();
                        break;
                    case "failurereason" when property.Value.ValueKind == JsonValueKind.String:
                        failureReason = property.Value.GetString();
                        break;
                }
            }

            return new RecordedOutput(succeeded, summary, finalNode, cancelReason, failedNodeId, failedNodeName, failureReason);
        }
        catch (JsonException)
        {
            return new RecordedOutput(null, null, null, null);
        }
    }
}
