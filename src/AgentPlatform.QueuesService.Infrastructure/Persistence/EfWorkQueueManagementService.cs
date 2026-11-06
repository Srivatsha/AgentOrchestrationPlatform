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
