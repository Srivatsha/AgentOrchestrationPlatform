// File: IQueueItemExporter.cs
// The port behind the work queue CSV export (build-queue-dispatch, owner decision of 2026-11-28, item 7). The export is PLANNED first and WRITTEN second so the route can write its required
// audit record (counts and filters only) BEFORE any byte of data leaves: planning selects the item ids (at most the row cap, newest first), notes whether more matched, and freezes the
// column set; writing then streams the rows in bounded batches into the response, never holding every row at once. The queue is resolved through the tenant-filtered WorkQueues set, so a
// missing or foreign queue throws QueueNotFoundException (the same answer either way).

using AgentPlatform.QueuesService.Domain.Enums;

namespace AgentPlatform.QueuesService.Application.Interfaces;

/// <summary>A planned export: its size and a writer for its rows.</summary>
public sealed class QueueItemExportPlan
{
    private readonly Func<TextWriter, CancellationToken, Task> _write;

    /// <summary>Creates a plan.</summary>
    /// <param name="rowCount">How many items will be written.</param>
    /// <param name="truncated">True when more items matched than the cap allows.</param>
    /// <param name="columnCount">How many columns the header has.</param>
    /// <param name="write">Writes the header and the rows.</param>
    public QueueItemExportPlan(int rowCount, bool truncated, int columnCount, Func<TextWriter, CancellationToken, Task> write)
    {
        RowCount = rowCount;
        Truncated = truncated;
        ColumnCount = columnCount;
        _write = write;
    }

    /// <summary>Gets how many items will be written.</summary>
    public int RowCount { get; }

    /// <summary>Gets a value indicating whether more items matched than the cap allows.</summary>
    public bool Truncated { get; }

    /// <summary>Gets the number of columns in the header.</summary>
    public int ColumnCount { get; }

    /// <summary>Writes the CSV (header and rows) to a writer.</summary>
    /// <param name="writer">The destination.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>A task that completes when everything is written.</returns>
    public Task WriteAsync(TextWriter writer, CancellationToken cancellationToken) => _write(writer, cancellationToken);
}

/// <summary>Plans the CSV export of one queue's items.</summary>
public interface IQueueItemExporter
{
    /// <summary>Plans an export.</summary>
    /// <param name="queueId">The queue.</param>
    /// <param name="status">Optional status filter.</param>
    /// <param name="batchId">Optional batch id filter.</param>
    /// <param name="category">Optional category filter (Business or System).</param>
    /// <param name="maxRows">The most items to export.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The plan.</returns>
    /// <exception cref="AgentPlatform.QueuesService.Domain.Exceptions.QueueNotFoundException">The queue is missing or belongs to another tenant.</exception>
    Task<QueueItemExportPlan> PlanAsync(Guid queueId, QueueItemStatus? status, string? batchId, string? category, int maxRows, CancellationToken cancellationToken);
}
