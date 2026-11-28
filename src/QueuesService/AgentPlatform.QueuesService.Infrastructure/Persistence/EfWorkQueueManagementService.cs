// File: EfWorkQueueManagementService.cs
// The concrete IWorkQueueManagementService (added 2026-10-29, Tier 5). CreateQueueAsync follows
// EfQueueWriter.cs's exact permission-before-write pattern. ListQueuesAsync/ListItemsAsync are
// read-only and rely on _db.WorkQueues/_db.QueueItems' ambient Multi-Tenancy filtering the same
// way every other reader in this chunk does - resolving QueueItems through its tenant-filtered
// WorkQueues parent, per QueuesDbContext.cs's own header.
//
// Tenant guards (2026-11-06, build-tenant-guards): CreateQueueAsync validates a supplied ProjectId
// through IProjectValidator (the local port bridged to the real IProjectReader) AFTER the
// permission check, so a foreign and a missing project id are refused identically; and a duplicate
// queue name surfaces as QueueNameAlreadyExistsException from an insert-first catch of the SQL
// unique violation - never a check-then-insert - the same shape EfProjectStore uses.
//
// Queue operations (2026-11): RequeueItemAsync is one conditional ExecuteUpdateAsync (status in
// Failed/Abandoned, tenant resolved through the filtered WorkQueues parent), the same shape as
// EfQueueConsumer.FailAsync; ListItemsPageAsync adds the optional status filter and total count.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Domain.Exceptions;
using AgentPlatform.QueuesService.Infrastructure.Persistence.Records;

/// <summary>EF Core-backed <see cref="IWorkQueueManagementService"/>.</summary>
public sealed class EfWorkQueueManagementService : IWorkQueueManagementService
{
    private const string QueuesManagePermissionCode = "queues.manage";

    private static readonly byte NewStatusId = QueueItemStatus.New.ToStatusId();
    private static readonly byte FailedStatusId = QueueItemStatus.Failed.ToStatusId();
    private static readonly byte AbandonedStatusId = QueueItemStatus.Abandoned.ToStatusId();

    /// <summary>SQL Server error numbers for a UNIQUE index/constraint violation (same pair EfProjectStore uses).</summary>
    private static readonly int[] UniqueConstraintViolationErrorNumbers = { 2627, 2601 };

    private readonly QueuesDbContext _db;
    private readonly IPermissionChecker _permissionChecker;
    private readonly IProjectValidator _projectValidator;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly ICallerContextAccessor _callerContext;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the service.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    /// <param name="permissionChecker">The platform's authorization seam.</param>
    /// <param name="projectValidator">Local port that confirms a ProjectId belongs to the caller's tenant.</param>
    /// <param name="tenantContext">Ambient tenant accessor.</param>
    /// <param name="callerContext">Ambient caller accessor.</param>
    /// <param name="timeProvider">Source of the current time.</param>
    public EfWorkQueueManagementService(
        QueuesDbContext db,
        IPermissionChecker permissionChecker,
        IProjectValidator projectValidator,
        ITenantContextAccessor tenantContext,
        ICallerContextAccessor callerContext,
        TimeProvider timeProvider)
    {
        _db = db;
        _permissionChecker = permissionChecker;
        _projectValidator = projectValidator;
        _tenantContext = tenantContext;
        _callerContext = callerContext;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller unless they hold queues.manage (always first, so an unauthorized caller
    ///    learns nothing about project ids).
    /// 2. When a ProjectId is supplied, require it to resolve in the caller's own tenant through
    ///    IProjectValidator; a missing and a foreign id both throw QueueProjectNotFoundException.
    ///    A null ProjectId is a tenant-level queue and stays valid.
    /// 3. Insert and save. A UNIQUE (TenantId, Name) violation (SqlException 2627/2601) is
    ///    translated to QueueNameAlreadyExistsException; any other failure propagates unchanged.
    /// </remarks>
    public async Task<Guid> CreateQueueAsync(string name, int maxRetries, Guid? projectId)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);

        if (projectId.HasValue && !await _projectValidator.ProjectExistsAsync(projectId.Value).ConfigureAwait(false))
        {
            throw new QueueProjectNotFoundException();
        }

        var tenantId = _tenantContext.Current;
        var newQueueId = Guid.NewGuid();

        _db.WorkQueues.Add(new WorkQueueRecord
        {
            QueueId = newQueueId,
            TenantId = tenantId,
            ProjectId = projectId,
            Name = name,
            MaxRetries = maxRetries,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime,
        });

        try
        {
            await _db.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: var number } && UniqueConstraintViolationErrorNumbers.Contains(number))
        {
            throw new QueueNameAlreadyExistsException(name, ex);
        }

        return newQueueId;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the tenant-filtered queues, narrowed to one project when a project id is supplied.
    /// 2. For each queue run one grouped count of its items by status (one small query per queue,
    ///    served by IX_QueueItems_Claimable; the queue list per tenant is small).
    /// 3. Build the summary with the five per-status counts, 0 for a status with no items.
    /// </remarks>
    public async Task<IReadOnlyList<WorkQueueSummary>> ListQueuesAsync(Guid? projectId = null)
    {
        var query = _db.WorkQueues.AsNoTracking().AsQueryable();
        if (projectId.HasValue)
        {
            query = query.Where(q => q.ProjectId == projectId.Value);
        }

        var queues = await query.ToListAsync().ConfigureAwait(false);
        var summaries = new List<WorkQueueSummary>(queues.Count);

        foreach (var q in queues)
        {
            var counts = await _db.QueueItems.AsNoTracking()
                .Where(i => i.QueueId == q.QueueId)
                .GroupBy(i => i.StatusId)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToListAsync()
                .ConfigureAwait(false);

            int CountFor(QueueItemStatus status) => counts.FirstOrDefault(c => c.Key == status.ToStatusId())?.Count ?? 0;

            summaries.Add(new WorkQueueSummary(
                q.QueueId,
                q.Name,
                q.ProjectId,
                q.MaxRetries,
                new DateTimeOffset(DateTime.SpecifyKind(q.CreatedAt, DateTimeKind.Utc)),
                CountFor(QueueItemStatus.New),
                CountFor(QueueItemStatus.InProgress),
                CountFor(QueueItemStatus.Successful),
                CountFor(QueueItemStatus.Failed),
                CountFor(QueueItemStatus.Abandoned)));
        }

        return summaries;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Delegate to ListItemsPageAsync with the same queue, page, size and optional status filter.
    /// 2. Return only its Items, dropping the total count.
    /// </remarks>
    public async Task<IReadOnlyList<QueueItemSummary>> ListItemsAsync(Guid queueId, int page, int pageSize, QueueItemStatus? status = null, string? batchId = null, string? category = null) =>
        (await ListItemsPageAsync(queueId, page, pageSize, status, batchId, category).ConfigureAwait(false)).Items;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the queue through the tenant-filtered WorkQueues set; a missing and a foreign queue
    ///    both throw QueueNotFoundException.
    /// 2. Build one filtered query (queue, optional status). IX_QueueItems_Claimable
    ///    (QueueId, StatusId, ...) serves the equality seek and the count, so no new index.
    /// 3. Count the matches, then read the requested page newest first (ItemId breaks ties so
    ///    paging is stable).
    /// </remarks>
    public async Task<QueueItemPage> ListItemsPageAsync(Guid queueId, int page, int pageSize, QueueItemStatus? status = null, string? batchId = null, string? category = null)
    {
        var queueExists = await _db.WorkQueues.AnyAsync(q => q.QueueId == queueId).ConfigureAwait(false);
        if (!queueExists)
        {
            throw new QueueNotFoundException(queueId);
        }

        var safePage = Math.Max(page, 0);
        // The category filter reads the summary the queue consumer keeps in AttemptsData (category of the last ended attempt); only Business and System exist.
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

        var total = await query.CountAsync().ConfigureAwait(false);
        var records = await query
            .OrderByDescending(i => i.CreatedAt)
            .ThenBy(i => i.ItemId)
            .Skip(safePage * pageSize)
            .Take(pageSize)
            .ToListAsync()
            .ConfigureAwait(false);

        var items = await ToSummariesAsync(records).ConfigureAwait(false);

        return new QueueItemPage(items, total, safePage, pageSize);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the queue through the tenant-filtered WorkQueues set; a missing or foreign queue throws QueueNotFoundException.
    /// 2. Read the one item of that queue; no row throws QueueItemNotFoundException (the same answer for a missing, foreign or wrong-queue item).
    /// 3. Build its summary and add the full attempts history (AttemptsData as stored).
    /// 4. Add the item content: SpecificContent parsed as JSON; null when empty, invalid or over 64 KB. It is untrusted data and is never logged.
    /// </remarks>
    public async Task<QueueItemDetail> GetItemDetailAsync(Guid queueId, Guid itemId)
    {
        if (!await _db.WorkQueues.AnyAsync(q => q.QueueId == queueId).ConfigureAwait(false))
        {
            throw new QueueNotFoundException(queueId);
        }

        var record = await _db.QueueItems.AsNoTracking().FirstOrDefaultAsync(i => i.QueueId == queueId && i.ItemId == itemId).ConfigureAwait(false)
            ?? throw new QueueItemNotFoundException(itemId);
        var summary = (await ToSummariesAsync(new List<QueueItemRecord> { record }).ConfigureAwait(false))[0];
        return new QueueItemDetail(summary, QueueItemProjection.Read(record.InputMetadata, record.AttemptsData, record.OutputData, record.AddedByRunId).Attempts, ParseContent(record.SpecificContent));
    }

    /// <summary>Parses an item's stored content for the detail response.</summary>
    /// <param name="specificContent">The stored SpecificContent text.</param>
    /// <returns>The content as a cloned JSON element, or null when it is blank, longer than 64 KB (UTF-8) or not valid JSON.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Blank text or more than 64 KB of UTF-8 gives null (the stored cap, so a legitimate item always fits).
    /// 2. Parse; invalid JSON gives null. The text is never logged.
    /// 3. Clone the root element so it outlives the parsed document.
    /// </remarks>
    private static System.Text.Json.JsonElement? ParseContent(string? specificContent)
    {
        if (string.IsNullOrWhiteSpace(specificContent) || System.Text.Encoding.UTF8.GetByteCount(specificContent) > 64 * 1024)
        {
            return null;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(specificContent);
            return document.RootElement.Clone();
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>Maps item rows to summaries: the item-to-run link (latest run, runs started) plus the pieces of the three JSON columns.</summary>
    /// <param name="records">The item rows (one page, or one item).</param>
    /// <returns>The summaries, in the same order.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the links of these items only: the latest attempt's run id and the number of runs started (build-queue-consumer).
    /// 2. Read each item's InputMetadata, AttemptsData and OutputData through QueueItemProjection (an unreadable column gives empty pieces) and fill source, run, category, reason, message, output.
    /// </remarks>
    private async Task<List<QueueItemSummary>> ToSummariesAsync(List<QueueItemRecord> records)
    {
        var pageIds = records.Select(i => i.ItemId).ToList();
        var links = await _db.QueueItemRuns.AsNoTracking()
            .Where(l => pageIds.Contains(l.ItemId))
            .Select(l => new { l.ItemId, l.Attempt, l.RunId })
            .ToListAsync()
            .ConfigureAwait(false);
        var latestRun = links
            .GroupBy(l => l.ItemId)
            .ToDictionary(g => g.Key, g => (RunId: g.OrderByDescending(x => x.Attempt).First().RunId, Attempts: g.Count()));

        return records.Select(i =>
        {
            var pieces = QueueItemProjection.Read(i.InputMetadata, i.AttemptsData, i.OutputData, i.AddedByRunId);
            return new QueueItemSummary(
                i.ItemId,
                i.QueueId,
                QueueItemStatusExtensions.ParseStatusId(i.StatusId).ToString(),
                i.Priority,
                i.Reference,
                i.RetryCount,
                new DateTimeOffset(DateTime.SpecifyKind(i.CreatedAt, DateTimeKind.Utc)),
                i.StartedAt.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(i.StartedAt.Value, DateTimeKind.Utc)) : null,
                i.EndedAt.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(i.EndedAt.Value, DateTimeKind.Utc)) : null,
                i.ExceptionMessage,
                latestRun.TryGetValue(i.ItemId, out var link) ? link.RunId : null,
                latestRun.TryGetValue(i.ItemId, out var counted) ? counted.Attempts : 0,
                i.BatchId,
                i.AddedByRunId,
                pieces.Result,
                pieces.AddedBy,
                pieces.InputMetadata,
                pieces.AttemptsSummary,
                pieces.Category,
                pieces.ReasonCode,
                pieces.ErrorMessage,
                pieces.Output);
        }).ToList();
    }

    /// <summary>Reads the declared result out of an item's output: the "result" member when it is a JSON object, else null (build-queue-dispatch, QD-C15). Never anything else of the output. The same member is kept by the new OutputData shape (v 1).</summary>
    /// <param name="outputData">The item's stored output JSON.</param>
    /// <returns>The result object, or null.</returns>
    internal static System.Text.Json.JsonElement? ReadResult(string? outputData)
    {
        if (string.IsNullOrWhiteSpace(outputData))
        {
            return null;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(outputData);
            return document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                && document.RootElement.TryGetProperty("result", out var result)
                && result.ValueKind == System.Text.Json.JsonValueKind.Object
                    ? result.Clone()
                    : null;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller unless they hold queues.manage (before any lookup).
    /// 2. ONE ExecuteUpdateAsync conditioned on ItemId, StatusId in (Failed, Abandoned), the optional
    ///    queue id, and the queue resolving through the tenant-filtered WorkQueues: set New,
    ///    RetryCount 0, clear ProcessedByConsumerId/StartedAt/EndedAt; ExceptionMessage is left as is.
    ///    The status predicate is the concurrency guard: a claim only picks New rows, and of N
    ///    parallel re-queues exactly one matches Failed/Abandoned (the rest see New). No transaction
    ///    or lock is held beyond this single statement.
    /// 3. One row affected: done. Otherwise a read-only diagnostic decides 404 versus 409.
    /// </remarks>
    public async Task RequeueItemAsync(Guid itemId, Guid? queueId = null)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);

        var rowsAffected = await _db.QueueItems
            .Where(i => i.ItemId == itemId
                     && (i.StatusId == FailedStatusId || i.StatusId == AbandonedStatusId)
                     && (queueId == null || i.QueueId == queueId)
                     && _db.WorkQueues.Any(q => q.QueueId == i.QueueId))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(i => i.StatusId, NewStatusId)
                .SetProperty(i => i.RetryCount, 0)
                .SetProperty(i => i.ProcessedByConsumerId, (Guid?)null)
                .SetProperty(i => i.StartedAt, (DateTime?)null)
                .SetProperty(i => i.EndedAt, (DateTime?)null))
            .ConfigureAwait(false);

        if (rowsAffected == 1)
        {
            return;
        }

        var currentStatusId = await _db.QueueItems.AsNoTracking()
            .Where(i => i.ItemId == itemId
                     && (queueId == null || i.QueueId == queueId)
                     && _db.WorkQueues.Any(q => q.QueueId == i.QueueId))
            .Select(i => (byte?)i.StatusId)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        if (currentStatusId is null)
        {
            throw new QueueItemNotFoundException(itemId);
        }

        throw new QueueItemNotRequeueableException(itemId, QueueItemStatusExtensions.ParseStatusId(currentStatusId.Value));
    }

    /// <summary>Throws <see cref="QueueAuthorizationException"/> unless the ambient caller holds <c>queues.manage</c>.</summary>
    private async Task EnsureCallerCanManageAsync()
    {
        var tenantId = _tenantContext.Current.Value;
        var callerId = _callerContext.CurrentUserId;

        if (!await _permissionChecker.HasPermissionAsync(tenantId, callerId, QueuesManagePermissionCode).ConfigureAwait(false))
        {
            throw new QueueAuthorizationException(tenantId, callerId);
        }
    }
}
