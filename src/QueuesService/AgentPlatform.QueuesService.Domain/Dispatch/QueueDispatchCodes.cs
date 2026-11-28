// File: QueueDispatchCodes.cs
// The stable codes of queue dispatch (build-queue-dispatch, threat note queue-dispatch.md QD-C21): the failure codes of the "Add to queue" and "Read queue items" steps and of their
// two Platform API routes, and the audit reason codes of the refusals (QD-C17). Every code has FIXED text (FixedText): no input value, queue name, reference, batch id, content or
// exception message is ever part of a failure text, so a code can be shown to a user, written to a run's output and recorded in the audit chain without carrying data.
// The 404 reason codes are for the AUDIT row only; the caller always gets the same empty 404 (QD-C03), never the reason.

namespace AgentPlatform.QueuesService.Domain.Dispatch;

/// <summary>The stable codes of queue dispatch, with their fixed texts.</summary>
public static class QueueDispatchCodes
{
    /// <summary>The queue is not one this run may use (missing, another project or tenant, not named by the run's own step, run ended): one answer for all of them.</summary>
    public const string QueueNotFound = "QUEUE_NOT_FOUND";

    /// <summary>The request body is not the documented shape (unknown member, bad node key, bad reference or batch id, bad filter).</summary>
    public const string RequestInvalid = "QUEUE_REQUEST_INVALID";

    /// <summary>The content is not a JSON object within the depth limit, or repeats a property name.</summary>
    public const string ContentInvalid = "QUEUE_CONTENT_INVALID";

    /// <summary>The content is larger than the item content limit.</summary>
    public const string ContentTooLarge = "QUEUE_CONTENT_TOO_LARGE";

    /// <summary>The run has already added the most items one run may add.</summary>
    public const string RunLimit = "QUEUE_RUN_LIMIT";

    /// <summary>The queue already holds the most waiting items it may hold.</summary>
    public const string BacklogFull = "QUEUE_BACKLOG_FULL";

    /// <summary>The item would be added too many dispatch hops from the first dispatcher.</summary>
    public const string DispatchDepth = "QUEUE_DISPATCH_DEPTH";

    /// <summary>The run was started for an item of this queue and may not add to the same queue.</summary>
    public const string SelfFeed = "QUEUE_SELF_FEED";

    /// <summary>The same step and iteration was already used to add a different item (a defect or tampering; nothing changed).</summary>
    public const string KeyReused = "QUEUE_KEY_REUSED";

    /// <summary>Another item of the queue already uses this reference.</summary>
    public const string ReferenceExists = "QUEUE_REFERENCE_EXISTS";

    /// <summary>The queue could not be reached or the audit record could not be written; nothing was added. The only transient code.</summary>
    public const string Unavailable = "QUEUE_UNAVAILABLE";

    /// <summary>The Read queue items answer would be larger than the limit; nothing is cut short.</summary>
    public const string ReadTooLarge = "QUEUE_READ_TOO_LARGE";

    /// <summary>More items match than MaxItems and the step is set to fail rather than take the first ones.</summary>
    public const string ReadTooMany = "QUEUE_READ_TOO_MANY";

    /// <summary>A reporting field is not valid (a name that is not letters, digits and underscore, a repeated name, a wrong type, too many fields, or metadata over its size). The answer names the field, never the value.</summary>
    public const string FieldInvalid = "QUEUE_FIELD_INVALID";

    /// <summary>One row of a bulk add is not valid. The answer names the row number and the rule, never the value.</summary>
    public const string RowInvalid = "QUEUE_ROW_INVALID";

    // Audit reason codes (QD-C17). RunNotFound covers a missing run and another tenant's run alike; QueueNotFound covers a missing queue and another tenant's queue alike.

    /// <summary>Audit reason: the run is missing or belongs to another tenant.</summary>
    public const string ReasonRunNotFound = "RUN_NOT_FOUND";

    /// <summary>Audit reason: the run has ended.</summary>
    public const string ReasonRunNotActive = "RUN_NOT_ACTIVE";

    /// <summary>Audit reason: the run's workflow has no project (or the project is not visible to the tenant).</summary>
    public const string ReasonRunNoProject = "RUN_NO_PROJECT";

    /// <summary>Audit reason: the queue belongs to another project of the same tenant.</summary>
    public const string ReasonQueueOtherProject = "QUEUE_OTHER_PROJECT";

    /// <summary>Audit reason: the run's pinned graph has no step of the right type that names this queue.</summary>
    public const string ReasonNodeNotInGraph = "NODE_NOT_IN_GRAPH";

    /// <summary>Gets the fixed text of a code; an unknown code gets the generic text. Never contains a value.</summary>
    /// <param name="code">One of the codes above.</param>
    /// <returns>The fixed, value-free text.</returns>
    public static string FixedText(string code) => code switch
    {
        QueueNotFound => "The work queue was not found for this run.",
        RequestInvalid => "The request is not in the documented shape.",
        ContentInvalid => "The item content must be one JSON object, nested no deeper than the limit, with no repeated property name.",
        ContentTooLarge => "The item content is larger than the limit for one work queue item.",
        RunLimit => "This run has already added the most work queue items one run may add.",
        BacklogFull => "The work queue already holds the most waiting items it may hold. Try again later.",
        DispatchDepth => "This item would be added too many dispatch steps away from the first dispatcher.",
        SelfFeed => "A run started for an item of this work queue cannot add items to the same work queue.",
        KeyReused => "This step and iteration already added a different item.",
        ReferenceExists => "Another item of this work queue already uses this reference.",
        Unavailable => "The work queue service is not available right now. Nothing was added; the step can be retried.",
        ReadTooLarge => "The matching items are larger than the limit for one step output. Narrow the filter or lower MaxItems.",
        FieldInvalid => "A reporting field is not valid (name, type or size). Nothing was added.",
        RowInvalid => "A row of the list is not valid. Nothing was added.",
        ReadTooMany => "More items match than MaxItems. Narrow the filter, raise MaxItems, or set IfMoreItems to takeFirst.",
        _ => "The work queue request could not be completed.",
    };

    /// <summary>Gets every failure code the steps and routes can answer (used by the every-code-has-fixed-text test).</summary>
    public static IReadOnlyList<string> All { get; } = new[]
    {
        QueueNotFound, RequestInvalid, ContentInvalid, ContentTooLarge, RunLimit, BacklogFull, DispatchDepth, SelfFeed, KeyReused, ReferenceExists, Unavailable, ReadTooLarge, ReadTooMany, FieldInvalid, RowInvalid,
    };
}
