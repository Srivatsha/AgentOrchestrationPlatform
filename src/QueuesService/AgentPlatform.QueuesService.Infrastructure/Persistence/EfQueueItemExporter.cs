// File: EfQueueItemExporter.cs
// The concrete IQueueItemExporter (build-queue-dispatch, owner decision of 2026-11-28, item 7). Memory is bounded: planning keeps only the item ids (at most the row cap) and the set of dynamic
// column names, found by streaming the three JSON columns in batches of 200 rows; writing streams the same ids again in batches of 200 and renders each row with QueueCsv, so no more than
// one batch of item rows is ever held. The queue is resolved through the tenant-filtered WorkQueues set (a missing and a foreign queue are the same QueueNotFoundException). The item rows are
// read through the same filtered DbSet the list uses; content (SpecificContent) is never selected, only the metadata, attempts and output columns and the plain item columns.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Domain.Exceptions;

/// <summary>EF Core-backed <see cref="IQueueItemExporter"/>.</summary>
public sealed class EfQueueItemExporter : IQueueItemExporter
{
    private const int BatchSize = 200;

    private readonly QueuesDbContext _db;

    /// <summary>Creates the exporter.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    public EfQueueItemExporter(QueuesDbContext db) => _db = db;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the queue through the tenant-filtered WorkQueues set; a missing or foreign queue throws QueueNotFoundException.
    /// 2. Select the ids of the matching items, newest first, one more than the cap, so truncation is known; keep at most the cap.
    /// 3. Pass 1: stream the items' JSON columns in batches and collect the dynamic column names (input, output and result groups, each sorted and bounded to 60).
    /// 4. Return a plan whose writer renders the header and then streams the same ids again in batches, one line per item.
    /// </remarks>
    public async Task<QueueItemExportPlan> PlanAsync(Guid queueId, QueueItemStatus? status, string? batchId, string? category, int maxRows, CancellationToken cancellationToken)
    {
        if (!await _db.WorkQueues.AnyAsync(q => q.QueueId == queueId, cancellationToken).ConfigureAwait(false))
        {
            throw new QueueNotFoundException(queueId);
        }

        var source = string.IsNullOrEmpty(category)
            ? _db.QueueItems
            : _db.QueueItems.FromSql($"SELECT * FROM queues.QueueItems WHERE QueueId = {queueId} AND JSON_VALUE(AttemptsData, '$.summary.category') = {category}");
        var query = source.AsNoTracking().Where(i => i.QueueId == queueId);
        if (status.HasValue)
        {
            var statusId = status.Value.ToStatusId();
            query = query.Where(i => i.StatusId == statusId);
        }

        if (batchId is not null)
        {
            query = query.Where(i => i.BatchId == batchId);
        }

        var ids = await query.OrderByDescending(i => i.CreatedAt).ThenBy(i => i.ItemId).Select(i => i.ItemId).Take(maxRows + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        var truncated = ids.Count > maxRows;
        if (truncated)
        {
            ids.RemoveRange(maxRows, ids.Count - maxRows);
        }

        var columns = new QueueCsvColumns();
        await foreach (var item in StreamAsync(queueId, ids, cancellationToken).ConfigureAwait(false))
        {
            columns.Observe(item);
        }

        var frozen = columns.Freeze();
        var columnCount = QueueCsv.FixedColumns.Length + frozen.In.Count + frozen.Out.Count + frozen.Result.Count;
        return new QueueItemExportPlan(ids.Count, truncated, columnCount, async (writer, token) =>
        {
            await writer.WriteAsync(QueueCsv.Header(frozen).AsMemory(), token).ConfigureAwait(false);
            await foreach (var item in StreamAsync(queueId, ids, token).ConfigureAwait(false))
            {
                await writer.WriteAsync(QueueCsv.Row(item, frozen).AsMemory(), token).ConfigureAwait(false);
            }

            await writer.FlushAsync(token).ConfigureAwait(false);
        });
    }

    /// <summary>Streams the items of the planned ids, in the planned order, one batch of rows in memory at a time.</summary>
    /// <param name="queueId">The queue (every row must belong to it).</param>
    /// <param name="ids">The planned item ids, newest first.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The export items.</returns>
    private async IAsyncEnumerable<QueueExportItem> StreamAsync(Guid queueId, IReadOnlyList<Guid> ids, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (var offset = 0; offset < ids.Count; offset += BatchSize)
        {
            var chunk = ids.Skip(offset).Take(BatchSize).ToList();
            var rows = await _db.QueueItems.AsNoTracking()
                .Where(i => i.QueueId == queueId && chunk.Contains(i.ItemId))
                .Select(i => new { i.ItemId, i.Reference, i.StatusId, i.BatchId, i.AddedByRunId, i.CreatedAt, i.StartedAt, i.EndedAt, i.InputMetadata, i.AttemptsData, i.OutputData })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            var byId = rows.ToDictionary(r => r.ItemId);
            foreach (var id in chunk)
            {
                if (!byId.TryGetValue(id, out var r))
                {
                    continue;
                }

                var pieces = QueueItemProjection.Read(r.InputMetadata, r.AttemptsData, r.OutputData, r.AddedByRunId);
                yield return new QueueExportItem(
                    r.Reference,
                    QueueItemStatusExtensions.ParseStatusId(r.StatusId).ToString(),
                    r.BatchId,
                    pieces.AddedBy.Source,
                    pieces.AddedBy.RunId,
                    r.CreatedAt,
                    r.StartedAt,
                    r.EndedAt,
                    pieces.AttemptsSummary,
                    pieces.Category,
                    pieces.ReasonCode,
                    pieces.ErrorMessage,
                    QueueItemProjection.InputFields(r.InputMetadata),
                    pieces.Fields is { } f ? f.EnumerateObject().Select(p => new KeyValuePair<string, System.Text.Json.JsonElement>(p.Name, p.Value.Clone())).ToList() : Array.Empty<KeyValuePair<string, System.Text.Json.JsonElement>>(),
                    pieces.Result is { } res ? res.EnumerateObject().Select(p => new KeyValuePair<string, System.Text.Json.JsonElement>(p.Name, p.Value.Clone())).ToList() : Array.Empty<KeyValuePair<string, System.Text.Json.JsonElement>>());
            }
        }
    }
}
