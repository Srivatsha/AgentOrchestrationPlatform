// File: QueueAttemptsDocument.cs
// The pure builder of a work queue item's AttemptsData JSON (build-queue-dispatch, owner decision of 2026-11-28, item 4). One document per item, written only by the queue consumer:
//   { "v":1,
//     "attempts":[ { "n":1, "runId":"..", "workflowVersionId":"..", "claimedAt":"<UTC ISO>", "endedAt":"..", "outcome":"Successful|Failed|Cancelled", "category":"Business|System",
//                    "reasonCode":"..", "errorMessage":"..", "lastStep":"..", "approvals":{"count":n,"waitSeconds":n}, "truncated":true? } ],
//     "summary":{ "attempts":n, "waitSeconds":n, "handlingSeconds":n, "neededPerson":bool, "category"?:"Business|System", "reasonCode"?:".." },
//     "dropped"?:n }
// An entry is added when a run is claimed for the item (n, runId, workflowVersionId, claimedAt) and COMPLETED when the run ends (endedAt, outcome, category, reasonCode, errorMessage,
// lastStep, approvals). The summary is kept incrementally, so it stays true even when old entries are trimmed: attempts counts every attempt ever recorded; waitSeconds is the time from
// the item's creation to its FIRST claim; handlingSeconds is the sum of (ended minus claimed) over completed attempts; neededPerson is true once any attempt had an approval; category and reasonCode are those of the latest ended attempt (absent after a success or a cancel), which is what the item list filters on.
// Completing the same run twice changes nothing (the retry of an interrupted write is safe). The text is kept at or under 16384 characters (the column's CHECK) and the item is NEVER failed for
// size: the oldest entries lose their error message first, then are dropped (counted in "dropped", the entry kept last is marked "truncated" when its own message had to go).
// Error messages are cut at 500 characters here as a last guard; the caller has already redacted them. Nothing here reads a payload.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentPlatform.QueueConsumer.Application;

/// <summary>What the consumer knows when a run's attempt ends.</summary>
/// <param name="RunId">The run.</param>
/// <param name="WorkflowVersionId">The run's pinned version, if known.</param>
/// <param name="ClaimedAtUtc">When the claim of this attempt was taken.</param>
/// <param name="EndedAtUtc">When the run ended.</param>
/// <param name="Outcome">Successful, Failed or Cancelled.</param>
/// <param name="Category">Business or System, or null.</param>
/// <param name="ReasonCode">The reason code, or null.</param>
/// <param name="ErrorMessage">The plain message (already redacted), or null.</param>
/// <param name="LastStep">The last step's node id, or null.</param>
/// <param name="ApprovalCount">How many approvals the run raised.</param>
/// <param name="ApprovalWaitSeconds">Seconds spent waiting for them.</param>
public sealed record QueueAttemptEnd(
    Guid RunId,
    Guid? WorkflowVersionId,
    DateTime ClaimedAtUtc,
    DateTime EndedAtUtc,
    string Outcome,
    string? Category,
    string? ReasonCode,
    string? ErrorMessage,
    string? LastStep,
    int ApprovalCount,
    long ApprovalWaitSeconds);

/// <summary>Builds and updates the AttemptsData document.</summary>
public static class QueueAttemptsDocument
{
    /// <summary>Largest stored document, in characters (the column's CHECK).</summary>
    public const int MaxLength = 16384;

    /// <summary>Longest stored error message.</summary>
    public const int MaxErrorMessageLength = 500;

    /// <summary>Adds the claim entry of an attempt (nothing changes when that run already has an entry).</summary>
    /// <param name="current">The stored document, or null.</param>
    /// <param name="itemCreatedAtUtc">When the item was created.</param>
    /// <param name="attempt">The attempt number (from the item-to-run link).</param>
    /// <param name="runId">The run.</param>
    /// <param name="workflowVersionId">The run's pinned version, or null when not yet known.</param>
    /// <param name="claimedAtUtc">When the claim was taken.</param>
    /// <returns>The new document text.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Parse the current document (an unreadable or absent one starts a fresh one).
    /// 2. When no entry has this run id, append {n, runId, workflowVersionId, claimedAt}, count the attempt in the summary and, for the very first attempt, set waitSeconds.
    /// 3. Serialise within the size cap.
    /// </remarks>
    public static string AddClaim(string? current, DateTime itemCreatedAtUtc, int attempt, Guid runId, Guid? workflowVersionId, DateTime claimedAtUtc)
    {
        var root = Parse(current);
        var attempts = (JsonArray)root["attempts"]!;
        var summary = (JsonObject)root["summary"]!;
        if (FindEntry(attempts, runId) is null)
        {
            attempts.Add(NewEntry(attempt, runId, workflowVersionId, claimedAtUtc));
            CountAttempt(summary, itemCreatedAtUtc, claimedAtUtc);
        }

        return Serialise(root);
    }

    /// <summary>Completes the entry of a run (creating it when the claim entry was never written).</summary>
    /// <param name="current">The stored document, or null.</param>
    /// <param name="itemCreatedAtUtc">When the item was created.</param>
    /// <param name="attempt">The attempt number.</param>
    /// <param name="end">What the run's end means.</param>
    /// <returns>The new document text.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Find the entry of the run; when absent, create it from the claim time (the claim write was lost) and count the attempt.
    /// 2. When the entry is not yet ended, set endedAt, outcome, category, reasonCode, errorMessage (cut at 500), lastStep and approvals, add the handling time to the summary and note
    ///    whether a person was needed. An entry already ended is left as it is.
    /// 3. Serialise within the size cap.
    /// </remarks>
    public static string CompleteAttempt(string? current, DateTime itemCreatedAtUtc, int attempt, QueueAttemptEnd end)
    {
        var root = Parse(current);
        var attempts = (JsonArray)root["attempts"]!;
        var summary = (JsonObject)root["summary"]!;
        var entry = FindEntry(attempts, end.RunId);
        if (entry is null)
        {
            entry = NewEntry(attempt, end.RunId, end.WorkflowVersionId, end.ClaimedAtUtc);
            attempts.Add(entry);
            CountAttempt(summary, itemCreatedAtUtc, end.ClaimedAtUtc);
        }

        if (entry["endedAt"] is null)
        {
            if (entry["workflowVersionId"] is null && end.WorkflowVersionId is { } version)
            {
                entry["workflowVersionId"] = version.ToString();
            }

            entry["endedAt"] = Iso(end.EndedAtUtc);
            entry["outcome"] = end.Outcome;
            if (end.Category is not null)
            {
                entry["category"] = end.Category;
            }

            if (end.ReasonCode is not null)
            {
                entry["reasonCode"] = end.ReasonCode;
            }

            if (!string.IsNullOrWhiteSpace(end.ErrorMessage))
            {
                entry["errorMessage"] = end.ErrorMessage.Length > MaxErrorMessageLength ? end.ErrorMessage[..MaxErrorMessageLength] : end.ErrorMessage;
            }

            if (end.LastStep is not null)
            {
                entry["lastStep"] = end.LastStep;
            }

            entry["approvals"] = new JsonObject { ["count"] = end.ApprovalCount, ["waitSeconds"] = end.ApprovalWaitSeconds };
            var handling = Math.Max(0, (long)(end.EndedAtUtc - end.ClaimedAtUtc).TotalSeconds);
            summary["handlingSeconds"] = ReadLong(summary, "handlingSeconds") + handling;
            if (end.ApprovalCount > 0)
            {
                summary["neededPerson"] = true;
            }

            // The item's current category and reason are those of its latest ended attempt (the item list filters on summary.category).
            summary.Remove("category");
            summary.Remove("reasonCode");
            if (end.Category is not null)
            {
                summary["category"] = end.Category;
            }

            if (end.ReasonCode is not null)
            {
                summary["reasonCode"] = end.ReasonCode;
            }
        }

        return Serialise(root);
    }

    /// <summary>Parses a stored document into a mutable tree with its two required members present.</summary>
    private static JsonObject Parse(string? current)
    {
        JsonObject? root = null;
        if (!string.IsNullOrWhiteSpace(current))
        {
            try
            {
                root = JsonNode.Parse(current) as JsonObject;
            }
            catch (JsonException)
            {
                root = null;
            }
        }

        root ??= new JsonObject();
        root["v"] = 1;
        if (root["attempts"] is not JsonArray)
        {
            root["attempts"] = new JsonArray();
        }

        if (root["summary"] is not JsonObject)
        {
            root["summary"] = new JsonObject { ["attempts"] = 0, ["waitSeconds"] = 0, ["handlingSeconds"] = 0, ["neededPerson"] = false };
        }

        return root;
    }

    /// <summary>Finds the entry of a run.</summary>
    private static JsonObject? FindEntry(JsonArray attempts, Guid runId)
    {
        var text = runId.ToString();
        foreach (var node in attempts)
        {
            if (node is JsonObject entry && string.Equals((string?)entry["runId"], text, StringComparison.OrdinalIgnoreCase))
            {
                return entry;
            }
        }

        return null;
    }

    /// <summary>A new claim entry.</summary>
    private static JsonObject NewEntry(int attempt, Guid runId, Guid? workflowVersionId, DateTime claimedAtUtc)
    {
        var entry = new JsonObject { ["n"] = attempt, ["runId"] = runId.ToString() };
        if (workflowVersionId is { } version && version != Guid.Empty)
        {
            entry["workflowVersionId"] = version.ToString();
        }

        entry["claimedAt"] = Iso(claimedAtUtc);
        return entry;
    }

    /// <summary>Counts one attempt in the summary; the first one also sets waitSeconds (item creation to first claim).</summary>
    private static void CountAttempt(JsonObject summary, DateTime itemCreatedAtUtc, DateTime claimedAtUtc)
    {
        var count = ReadLong(summary, "attempts");
        if (count == 0)
        {
            summary["waitSeconds"] = Math.Max(0, (long)(claimedAtUtc - itemCreatedAtUtc).TotalSeconds);
        }

        summary["attempts"] = count + 1;
    }

    /// <summary>Reads a numeric summary member (0 when absent or not a number).</summary>
    private static long ReadLong(JsonObject summary, string name) =>
        summary[name] is JsonValue value && value.TryGetValue<long>(out var number) ? number : 0;

    /// <summary>Serialises the tree compactly, trimming old detail until it fits the cap.</summary>
    /// <remarks>
    /// Steps: write it; while too long, drop the error message of the oldest entry that still has one (mark it truncated), else drop the oldest entry (counted in "dropped"), and as a last
    /// resort drop the message of the only entry left.
    /// </remarks>
    private static string Serialise(JsonObject root)
    {
        var text = root.ToJsonString();
        var attempts = (JsonArray)root["attempts"]!;
        while (text.Length > MaxLength)
        {
            var withMessage = attempts.OfType<JsonObject>().FirstOrDefault(e => e["errorMessage"] is not null && attempts.IndexOf(e) < attempts.Count - 1);
            if (withMessage is not null)
            {
                withMessage.Remove("errorMessage");
                withMessage["truncated"] = true;
            }
            else if (attempts.Count > 1)
            {
                attempts.RemoveAt(0);
                root["dropped"] = ReadLong(root, "dropped") + 1;
            }
            else if (attempts.Count == 1 && attempts[0] is JsonObject only && only["errorMessage"] is not null)
            {
                only.Remove("errorMessage");
                only["truncated"] = true;
            }
            else
            {
                break;
            }

            text = root.ToJsonString();
        }

        return text;
    }

    /// <summary>UTC ISO text of a moment (milliseconds, Z).</summary>
    private static string Iso(DateTime moment) =>
        DateTime.SpecifyKind(moment, DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
}
