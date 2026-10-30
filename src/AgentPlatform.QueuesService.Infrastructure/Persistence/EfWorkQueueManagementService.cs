// File: EfWorkQueueManagementService.cs
// The concrete IWorkQueueManagementService (added 2026-10-29, Tier 5). CreateQueueAsync follows
// EfQueueWriter.cs's exact permission-before-write pattern. ListQueuesAsync/ListItemsAsync are
// read-only and rely on _db.WorkQueues/_db.QueueItems' ambient Multi-Tenancy filtering the same
// way every other reader in this chunk does - resolving QueueItems through its tenant-filtered
// WorkQueues parent, per QueuesDbContext.cs's own header.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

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

    private readonly QueuesDbContext _db;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly ICallerContextAccessor _callerContext;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the service.</summary>
    public EfWorkQueueManagementService(
        QueuesDbContext db,
        IPermissionChecker permissionChecker,
        ITenantContextAccessor tenantContext,
        ICallerContextAccessor callerContext,
        TimeProvider timeProvider)
    {
        _db = db;
        _permissionChecker = permissionChecker;
        _tenantContext = tenantContext;
        _callerContext = callerContext;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    public async Task<Guid> CreateQueueAsync(string name, int maxRetries, Guid? projectId)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);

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

        await _db.SaveChangesAsync().ConfigureAwait(false);
        return newQueueId;
    }

    /// <inheritdoc />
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
                CountFor(QueueItemStatus.Failed)));
        }

        return summaries;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<QueueItemSummary>> ListItemsAsync(Guid queueId, int page, int pageSize)
    {
        var queueExists = await _db.WorkQueues.AnyAsync(q => q.QueueId == queueId).ConfigureAwait(false);
        if (!queueExists)
        {
            throw new QueueNotFoundException(queueId);
        }

        var records = await _db.QueueItems.AsNoTracking()
            .Where(i => i.QueueId == queueId)
            .OrderByDescending(i => i.CreatedAt)
            .Skip(Math.Max(page, 0) * pageSize)
            .Take(pageSize)
            .ToListAsync()
            .ConfigureAwait(false);

        return records.Select(i => new QueueItemSummary(
            i.ItemId,
            i.QueueId,
            QueueItemStatusExtensions.ParseStatusId(i.StatusId).ToString(),
            i.Priority,
            i.Reference,
            i.RetryCount,
            new DateTimeOffset(DateTime.SpecifyKind(i.CreatedAt, DateTimeKind.Utc)),
            i.StartedAt.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(i.StartedAt.Value, DateTimeKind.Utc)) : null,
            i.EndedAt.HasValue ? new DateTimeOffset(DateTime.SpecifyKind(i.EndedAt.Value, DateTimeKind.Utc)) : null,
            i.ExceptionMessage)).ToList();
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
