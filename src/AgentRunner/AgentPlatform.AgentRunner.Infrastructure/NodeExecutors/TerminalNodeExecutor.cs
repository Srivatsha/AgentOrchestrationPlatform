// File: TerminalNodeExecutor.cs
// Executor for the sample workflow's two terminal nodes ("Rejected", "Completed" -
// platform-flow-atlas.html §02) and any future graph's terminal node: a node with zero outgoing
// edges the interpreter's own GraphInterpreterService.GetNextStep already recognizes as "walk
// complete" the moment it is reached. This executor's only job is to produce a well-formed,
// idempotent NodeResult so the orchestrator has something to record as the run's final output
// (WorkflowRunOutput) - it performs no side effect of its own, which is also why it is trivially,
// unconditionally idempotent (this chunk's own Definition of Done: "every INodeExecutor is
// idempotent, or explicitly documents why it's safe not to be").
//
// The sample workflow has TWO distinct terminals with opposite meanings ("Rejected" vs
// "Completed") sharing this one node type/executor - distinguished purely by each node's own
// Properties["Outcome"] configuration (default "Succeeded"), never by a second executor type, so
// WorkflowRunOutput.Succeeded (derived from RoutingOutcome) still tells a caller which terminal a
// run actually reached.
//
// build-queue-dispatch (brief D6, amendment QD-A07, and the owner decisions of 2026-11-28): an End step MAY declare what a work queue performer's run produced, with these optional properties:
//   Result           a JSON mapping, bindable ("Result for the work queue item"; the orchestrator adds ResultResolved when it held bindings)
//   ReportingFields  a typed list (<= 30) of { name, value (bindable), type text|number|date|boolean } (the orchestrator adds ReportingFieldsResolved)
//   ReasonCode       ^[A-Z0-9_]{1,50}$, only meaningful when Outcome is Failed (a Business failure: the workflow stopped the item on purpose)
//   ErrorMessage     bindable text, at most 500 characters, secrets redacted, only meaningful when Outcome is Failed
// When ANY of them yields something, the node's output is exactly (members only when present, in this order)
//   { "queueDeclared": true, "queueItemResult": {..}, "queueItemFields": { name: typed value }, "queueFailure": { "reasonCode", "errorMessage" } }
// "queueDeclared": true is a sentinel only this End step writes. The consumer reads the three members ONLY when the sentinel is present, so a carried-forward output of an earlier node (an agent or
// a tool that happens to produce those member names) can never forge a result, fields or a Business failure.
// instead of the carried-forward previous output. The result and the fields are produced for BOTH a Succeeded and a Failed end; queueFailure for EVERY Failed end (reasonCode defaults to
// BUSINESS_FAILED when none is set; it is the declaration that makes the failure a Business one). The queue consumer reads ONLY these three members (QueueTerminalReader) and stores them, capped and redacted again. The member names are deliberately
// NOT "result": agent outputs already carry a top-level "result", and a carried-forward output must never land on an item unless the author asked.
// A wrong field type, a bad reason code or an unresolved binding fails the step (Validation) naming the property or FIELD, never a value.
// RUN-FAILURE LOGIC IS UNTOUCHED: a Failed end still returns NodeExecutionStatus.Failed with no error category (a normal business outcome); how the run ends is the orchestrator's business.
// Still a pure function of the properties and the redaction filter: no I/O, no clock.
namespace AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using System.Text.Json;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.Observability.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Dispatch;

/// <summary>No-op executor for a graph's terminal ("Rejected"/"Completed"-style) nodes.</summary>
public sealed class TerminalNodeExecutor : INodeExecutor
{
    /// <summary>The node type this executor handles.</summary>
    public const string NodeType = "terminal";

    /// <summary>The reason code of a Business failure the End step did not name.</summary>
    public const string DefaultReasonCode = "BUSINESS_FAILED";

    /// <summary>Longest error message.</summary>
    public const int MaxErrorMessageLength = 500;

    private readonly Func<string, string>? _redact;
    private readonly Func<string, string>? _redactData;

    /// <summary>Creates the executor.</summary>
    /// <param name="redaction">The full run-text redaction filter applied to the error message (and to text fields when no secrets-only filter is supplied), or null for none.</param>
    /// <param name="dataRedaction">The secrets-only filter for queue item data (emails kept, secrets masked); used for the reporting fields.</param>
    /// <remarks>Steps: the error message always uses the full filter; the reporting fields use the secrets-only filter when present, else the full one, else none.</remarks>
    public TerminalNodeExecutor(IRedactionFilter? redaction = null, ISecretsOnlyRedactionFilter? dataRedaction = null)
    {
        _redact = redaction is null ? null : redaction.Redact;
        _redactData = dataRedaction is not null ? dataRedaction.Redact : redaction is not null ? redaction.Redact : null;
    }

    /// <inheritdoc/>
    public bool CanHandle(string nodeType) => string.Equals(nodeType, NodeType, StringComparison.Ordinal);

    /// <summary>
    /// Idempotently marks a terminal node reached, carrying forward whatever the preceding node
    /// already produced (so a run's final <c>OutputPayloadJson</c> still reflects real work,
    /// rather than being overwritten with nothing), unless the End step declared queue item data.
    /// </summary>
    /// <param name="context">The terminal node's context.</param>
    /// <param name="cancellationToken">Unused - this executor performs no I/O.</param>
    /// <returns>
    /// A <see cref="NodeResult"/> reporting the node's configured outcome (default
    /// <see cref="NodeExecutionStatus.Succeeded"/>; "Failed" for a rejection-style terminal).
    /// </returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the Outcome (default Succeeded).
    /// 2. Build the declared queue item data (result, fields, and for a Failed end the Business failure); a problem fails the step with a plain message naming the property or field.
    /// 3. When something was declared, the output is exactly those members; otherwise the previous output is carried forward.
    /// 4. A Failed outcome is built without an error category (a normal business outcome), a Succeeded one as a success.
    /// </remarks>
    public Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken)
    {
        var configuredOutcome = context.Properties.TryGetValue("Outcome", out var outcomeText) ? outcomeText : nameof(NodeOutcome.Succeeded);

        // Constructed directly (not via NodeResult.Failed's factory, which requires a category) so
        // ErrorCategory stays null - reaching a "Rejected"-style terminal is a normal business
        // outcome, never a system error, per NodeOutcome.cs's own documented convention.
        var failedOutcome = string.Equals(configuredOutcome, nameof(NodeOutcome.Failed), StringComparison.OrdinalIgnoreCase);
        var output = context.PreviousOutputPayloadJson;
        var declared = Declare(context.Properties, failedOutcome);
        if (declared.Error is not null)
        {
            return Task.FromResult(NodeResult.Failed(context.NodeId, NodeErrorCategory.Validation, declared.Error));
        }

        if (declared.OutputJson is not null)
        {
            output = declared.OutputJson;
        }

        var result = failedOutcome
            ? new NodeResult(context.NodeId, NodeExecutionStatus.Failed, output, $"Run ended at terminal node '{context.NodeId}'.", ErrorCategory: null, ErrorMessage: null, ExternalEventName: null)
            : NodeResult.Succeeded(context.NodeId, output, outputSummary: $"Reached terminal node '{context.NodeId}'.");

        return Task.FromResult(result);
    }

    /// <summary>Builds the declared queue item data of an End step: its output JSON, or a plain error; both null when the step declares nothing.</summary>
    /// <param name="properties">The node's (already binding-resolved) properties.</param>
    /// <param name="failedOutcome">True when the End step's Outcome is Failed.</param>
    /// <returns>The output text (members queueItemResult, queueItemFields, queueFailure) or an error text (never a value).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Result: use the resolved copy when the orchestrator made one; an authored mapping that still holds a binding was not resolved and is an error; it must be a JSON object (size and depth are judged later by the consumer).
    /// 2. Reporting fields: resolve (or take the resolved copy), type-check with the queue service's rules and redact; a wrong field fails naming the FIELD.
    /// 3. Failed outcome only: ReasonCode must match ^[A-Z0-9_]{1,50}$ (else an error), the message is redacted, cleaned and cut at 500; queueFailure is always written and carries the reason (default BUSINESS_FAILED) and the message when given.
    /// 4. Write the members that are present, in order.
    /// </remarks>
    private (string? OutputJson, string? Error) Declare(IReadOnlyDictionary<string, string> properties, bool failedOutcome)
    {
        string? resultJson = null;
        if (properties.TryGetValue("Result", out var authored) && !string.IsNullOrWhiteSpace(authored))
        {
            var json = properties.TryGetValue("ResultResolved", out var resolved) && !string.IsNullOrWhiteSpace(resolved) ? resolved : authored;
            if (!properties.ContainsKey("ResultResolved") && json.Contains("{{", StringComparison.Ordinal))
            {
                return (null, "The End step's Result bindings were not resolved before the node ran.");
            }

            try
            {
                using var document = JsonDocument.Parse(json);
                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return (null, "The End step's Result must be one JSON object.");
                }

                resultJson = document.RootElement.GetRawText();
            }
            catch (JsonException)
            {
                return (null, "The End step's Result must be one JSON object.");
            }
        }

        if (!QueueFieldsPayload.TryGetResolved(properties, out var resolvedList, out var unresolvedField))
        {
            return (null, unresolvedField is null
                ? "The End step's Reporting fields were not resolved before the node ran."
                : $"The End step's reporting field \"{unresolvedField}\" has no value.");
        }

        if (!QueueFieldsPayload.TryBuild(resolvedList, _redactData, out _, out var valuesJson, out var badField))
        {
            return (null, badField is null
                ? "The End step's Reporting fields are not valid (at most 30; names use letters, digits and underscore)."
                : $"The End step's reporting field \"{badField}\" has the wrong type or is too long.");
        }

        string? failureJson = null;
        if (failedOutcome)
        {
            var reason = properties.TryGetValue("ReasonCode", out var reasonText) && !string.IsNullOrWhiteSpace(reasonText) ? reasonText.Trim() : null;
            if (reason is not null && !IsValidReasonCode(reason))
            {
                return (null, "The End step's Reason code must be 1 to 50 capital letters, digits or underscores.");
            }

            string? message = null;
            if (properties.TryGetValue("ErrorMessage", out var messageText) && !string.IsNullOrWhiteSpace(messageText))
            {
                var cleaned = QueueTextSanitizer.Clean(messageText, _redact).Trim();
                message = cleaned.Length > MaxErrorMessageLength ? cleaned[..MaxErrorMessageLength] : cleaned;
                if (message.Length == 0)
                {
                    message = null;
                }
            }

            // A Failed end ALWAYS declares its failure (owner fix B, 2026-11-28): the queue consumer treats Completed with Succeeded=false as a Business
            // outcome only when this declaration is present, so a run that ended unsuccessfully for any other reason is a System failure.
            {
                using var stream = new MemoryStream();
                using (var writer = new Utf8JsonWriter(stream))
                {
                    writer.WriteStartObject();
                    writer.WriteString("reasonCode", reason ?? DefaultReasonCode);
                    if (message is not null)
                    {
                        writer.WriteString("errorMessage", message);
                    }

                    writer.WriteEndObject();
                }

                failureJson = System.Text.Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        if (resultJson is null && valuesJson is null && failureJson is null)
        {
            return (null, null);
        }

        var parts = new List<string> { "\"queueDeclared\":true" };
        if (resultJson is not null)
        {
            parts.Add("\"queueItemResult\":" + resultJson);
        }

        if (valuesJson is not null)
        {
            parts.Add("\"queueItemFields\":" + valuesJson);
        }

        if (failureJson is not null)
        {
            parts.Add("\"queueFailure\":" + failureJson);
        }

        return ("{" + string.Join(",", parts) + "}", null);
    }

    /// <summary>True for 1 to 50 capital letters, digits and underscores.</summary>
    /// <param name="code">The reason code.</param>
    public static bool IsValidReasonCode(string? code) =>
        !string.IsNullOrEmpty(code) && code.Length <= 50 && code.All(c => (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_');
}
