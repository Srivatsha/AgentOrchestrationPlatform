// File: QueueStepNodeOptions.cs
// Strongly-typed views over the Properties bags of the two queue steps (build-queue-dispatch, brief D4 and D5). Property names are exactly the ones the Runner reads:
//   queue.add_item   QueueId (required, pinned, NOT bindable), Content (required JSON mapping, bindable; the orchestrator adds ContentResolved when it held bindings), Reference, BatchId (bindable text),
//                    Mode (single, the default, or bulk), Rows (bulk only: a binding to a list), OnDuplicate (skip, the default, or fail; bulk only), MaxRows (1 to 500, default 500; bulk only),
//                    ReportingFields (optional JSON list of { name, value, type }, at most 30; the orchestrator adds ReportingFieldsResolved)
//   queue.read_items QueueId (required, pinned, NOT bindable), Status, BatchId, CreatedFrom, CreatedTo (bindable), SinceHours, MaxItems, IfMoreItems, IncludeContent
// A value that cannot be used is reported as a stable code (QueueDispatchCodes), never as the offending value. The tenant, project and run are never read from the properties.
// The cheap shape rules (reference and batch id text, content object and size) are repeated here before the call; the server checks every one again.

using System.Globalization;

using AgentPlatform.QueuesService.Domain.Dispatch;

namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>The configuration of one queue.add_item node.</summary>
public sealed class AddToQueueNodeOptions
{
    /// <summary>The pinned queue.</summary>
    public Guid QueueId { get; init; }

    /// <summary>The canonical item content JSON.</summary>
    public string ContentJson { get; init; } = "{}";

    /// <summary>The optional reference (null when blank).</summary>
    public string? Reference { get; init; }

    /// <summary>The optional batch id (null when blank).</summary>
    public string? BatchId { get; init; }

    /// <summary>True when Mode is bulk (one item per row of Rows).</summary>
    public bool IsBulk { get; init; }

    /// <summary>What a bulk row with an already used reference does: skip or fail.</summary>
    public string OnDuplicate { get; init; } = "skip";

    /// <summary>The most rows a bulk step may add (1 to 500).</summary>
    public int MaxRows { get; init; } = 500;

    /// <summary>Reads the options from a node's already binding-resolved properties.</summary>
    /// <param name="properties">The properties.</param>
    /// <param name="options">The options when valid.</param>
    /// <returns>Null when valid; otherwise the stable code of the first problem.</returns>
    /// <remarks>
    /// Steps:
    /// 1. QueueId must be one GUID (pinned text, never a binding). Mode is single (default) or bulk.
    /// 1a. Bulk: OnDuplicate is skip or fail, MaxRows is 1 to 500, Rows and Content must be set (they are evaluated per row by the resolver, not here); BatchId follows the label rule.
    /// 2. Content (single mode): use the resolved copy when the orchestrator made one, else the authored text (which must then hold no binding); it must be a JSON object within the depth and size rules.
    /// 3. Reference and batch id: blank means none; otherwise they must pass the label rules.
    /// </remarks>
    public static string? TryRead(IReadOnlyDictionary<string, string> properties, out AddToQueueNodeOptions options)
    {
        options = new AddToQueueNodeOptions();
        if (!properties.TryGetValue("QueueId", out var queueText) || !Guid.TryParseExact(queueText?.Trim(), "D", out var queueId) || queueId == Guid.Empty)
        {
            return QueueDispatchCodes.RequestInvalid;
        }

        var modeText = Blank(properties, QueueBulkMode)?.Trim();
        if (modeText is not null && !string.Equals(modeText, "single", StringComparison.OrdinalIgnoreCase) && !string.Equals(modeText, "bulk", StringComparison.OrdinalIgnoreCase))
        {
            return QueueDispatchCodes.RequestInvalid;
        }

        if (string.Equals(modeText, "bulk", StringComparison.OrdinalIgnoreCase))
        {
            var onDuplicate = Blank(properties, "OnDuplicate")?.Trim() ?? "skip";
            var maxRows = 500;
            var maxRowsText = Blank(properties, "MaxRows")?.Trim();
            if ((onDuplicate is not ("skip" or "fail"))
                || (maxRowsText is not null && (!int.TryParse(maxRowsText, NumberStyles.None, CultureInfo.InvariantCulture, out maxRows) || maxRows < 1 || maxRows > 500)))
            {
                return QueueDispatchCodes.RequestInvalid;
            }

            if (Blank(properties, "Content") is null)
            {
                return QueueDispatchCodes.ContentInvalid;
            }

            if (Blank(properties, "Rows") is null)
            {
                return QueueBulkRowsMissing;
            }

            var bulkBatch = Blank(properties, "BatchId");
            if (bulkBatch is not null && !QueueDispatchRules.IsSafeLabel(bulkBatch, QueueDispatchRules.MaxBatchIdLength))
            {
                return QueueDispatchCodes.RequestInvalid;
            }

            options = new AddToQueueNodeOptions { QueueId = queueId, IsBulk = true, OnDuplicate = onDuplicate, MaxRows = maxRows, BatchId = bulkBatch };
            return null;
        }

        var content = properties.TryGetValue("ContentResolved", out var resolved) && !string.IsNullOrWhiteSpace(resolved)
            ? resolved
            : properties.TryGetValue("Content", out var authored) ? authored : null;
        if (string.IsNullOrWhiteSpace(content) || content.Contains("{{", StringComparison.Ordinal) && !properties.ContainsKey("ContentResolved"))
        {
            return QueueDispatchCodes.ContentInvalid;
        }

        var contentCode = QueueDispatchRules.ValidateContent(content, QueueDispatchRules.DefaultMaxContentBytes, out var canonical);
        if (contentCode is not null)
        {
            return contentCode;
        }

        var reference = Blank(properties, "Reference");
        var batch = Blank(properties, "BatchId");
        if ((reference is not null && !QueueDispatchRules.IsSafeLabel(reference, QueueDispatchRules.MaxReferenceLength))
            || (batch is not null && !QueueDispatchRules.IsSafeLabel(batch, QueueDispatchRules.MaxBatchIdLength)))
        {
            return QueueDispatchCodes.RequestInvalid;
        }

        options = new AddToQueueNodeOptions { QueueId = queueId, ContentJson = canonical, Reference = reference, BatchId = batch };
        return null;
    }

    private const string QueueBulkMode = "Mode";

    private const string QueueBulkRowsMissing = "QUEUE_BULK_ROWS_MISSING";

    /// <summary>Returns a property's text, or null when it is missing or only white space.</summary>
    internal static string? Blank(IReadOnlyDictionary<string, string> properties, string key) =>
        properties.TryGetValue(key, out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;
}

/// <summary>The configuration of one queue.read_items node.</summary>
public sealed class ReadQueueItemsNodeOptions
{
    /// <summary>The largest MaxItems.</summary>
    public const int MaxItemsCeiling = 500;

    /// <summary>The largest SinceHours (thirty days).</summary>
    public const int MaxSinceHours = 720;

    /// <summary>The pinned queue.</summary>
    public Guid QueueId { get; init; }

    /// <summary>The status name, or null for any.</summary>
    public string? Status { get; init; }

    /// <summary>The batch id filter, or null.</summary>
    public string? BatchId { get; init; }

    /// <summary>The inclusive lower bound (UTC) from CreatedFrom, or null.</summary>
    public DateTime? CreatedFrom { get; init; }

    /// <summary>The exclusive upper bound (UTC), or null.</summary>
    public DateTime? CreatedTo { get; init; }

    /// <summary>SinceHours, or null (the executor turns it into a lower bound at run time).</summary>
    public int? SinceHours { get; init; }

    /// <summary>The most items to return.</summary>
    public int MaxItems { get; init; } = 100;

    /// <summary>True when more matching items than MaxItems keep the first MaxItems; false fails the step.</summary>
    public bool TakeFirst { get; init; }

    /// <summary>Whether items carry their content.</summary>
    public bool IncludeContent { get; init; }

    /// <summary>Reads the options from a node's already binding-resolved properties.</summary>
    /// <param name="properties">The properties.</param>
    /// <param name="options">The options when valid.</param>
    /// <returns>Null when valid; otherwise the stable code of the first problem.</returns>
    /// <remarks>
    /// Steps:
    /// 1. QueueId must be one GUID.
    /// 2. Status is one of the five status names or "any" (blank means any); IfMoreItems is fail or takeFirst; IncludeContent is true or false.
    /// 3. MaxItems is 1 to 500 (default 100); SinceHours is 1 to 720 and cannot be combined with CreatedFrom.
    /// 4. CreatedFrom and CreatedTo are ISO 8601 with a Z or an offset, and From is not after To; BatchId passes the label rules.
    /// </remarks>
    public static string? TryRead(IReadOnlyDictionary<string, string> properties, out ReadQueueItemsNodeOptions options)
    {
        options = new ReadQueueItemsNodeOptions();
        if (!properties.TryGetValue("QueueId", out var queueText) || !Guid.TryParseExact(queueText?.Trim(), "D", out var queueId) || queueId == Guid.Empty)
        {
            return QueueDispatchCodes.RequestInvalid;
        }

        string? status = null;
        var statusText = AddToQueueNodeOptions.Blank(properties, "Status")?.Trim();
        if (statusText is not null && !string.Equals(statusText, "any", StringComparison.OrdinalIgnoreCase))
        {
            if (!new[] { "New", "InProgress", "Successful", "Failed", "Abandoned" }.Contains(statusText, StringComparer.Ordinal))
            {
                return QueueDispatchCodes.RequestInvalid;
            }

            status = statusText;
        }

        var takeFirst = false;
        var ifMore = AddToQueueNodeOptions.Blank(properties, "IfMoreItems")?.Trim();
        if (ifMore is not null)
        {
            if (string.Equals(ifMore, "takeFirst", StringComparison.Ordinal))
            {
                takeFirst = true;
            }
            else if (!string.Equals(ifMore, "fail", StringComparison.Ordinal))
            {
                return QueueDispatchCodes.RequestInvalid;
            }
        }

        var includeContent = false;
        var includeText = AddToQueueNodeOptions.Blank(properties, "IncludeContent")?.Trim();
        if (includeText is not null)
        {
            if (string.Equals(includeText, "true", StringComparison.Ordinal))
            {
                includeContent = true;
            }
            else if (!string.Equals(includeText, "false", StringComparison.Ordinal))
            {
                return QueueDispatchCodes.RequestInvalid;
            }
        }

        var max = 100;
        var maxText = AddToQueueNodeOptions.Blank(properties, "MaxItems")?.Trim();
        if (maxText is not null && (!int.TryParse(maxText, NumberStyles.None, CultureInfo.InvariantCulture, out max) || max < 1 || max > MaxItemsCeiling))
        {
            return QueueDispatchCodes.RequestInvalid;
        }

        int? since = null;
        var sinceText = AddToQueueNodeOptions.Blank(properties, "SinceHours")?.Trim();
        if (sinceText is not null)
        {
            if (!int.TryParse(sinceText, NumberStyles.None, CultureInfo.InvariantCulture, out var hours) || hours < 1 || hours > MaxSinceHours)
            {
                return QueueDispatchCodes.RequestInvalid;
            }

            since = hours;
        }

        var fromText = AddToQueueNodeOptions.Blank(properties, "CreatedFrom")?.Trim();
        var toText = AddToQueueNodeOptions.Blank(properties, "CreatedTo")?.Trim();
        if (!TryParseUtc(fromText, out var from) || !TryParseUtc(toText, out var to) || (since is not null && from is not null) || (from is not null && to is not null && from > to))
        {
            return QueueDispatchCodes.RequestInvalid;
        }

        var batch = AddToQueueNodeOptions.Blank(properties, "BatchId");
        if (batch is not null && !QueueDispatchRules.IsSafeLabel(batch, QueueDispatchRules.MaxBatchIdLength))
        {
            return QueueDispatchCodes.RequestInvalid;
        }

        options = new ReadQueueItemsNodeOptions
        {
            QueueId = queueId,
            Status = status,
            BatchId = batch,
            CreatedFrom = from,
            CreatedTo = to,
            SinceHours = since,
            MaxItems = max,
            TakeFirst = takeFirst,
            IncludeContent = includeContent,
        };
        return null;
    }

    /// <summary>Parses an ISO 8601 date-time that carries Z or an offset (a bare local time is refused); null input is valid and yields null.</summary>
    private static bool TryParseUtc(string? text, out DateTime? value)
    {
        value = null;
        if (text is null)
        {
            return true;
        }

        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed) || !HasOffset(text))
        {
            return false;
        }

        value = parsed.UtcDateTime;
        return true;
    }

    /// <summary>True when the text ends with Z or a numeric offset.</summary>
    private static bool HasOffset(string text) =>
        text.EndsWith('Z') || text.EndsWith('z') || System.Text.RegularExpressions.Regex.IsMatch(text, @"[+-]\d{2}:?\d{2}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}
