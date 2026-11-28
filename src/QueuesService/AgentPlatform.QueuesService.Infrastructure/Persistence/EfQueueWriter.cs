// File: EfQueueWriter.cs
// The concrete IQueueWriter. AddItemAsync resolves queueId through the ambient-tenant-filtered
// `_db.WorkQueues` DbSet FIRST - the identical "resolve through the real, filtered parent" pattern
// build-approvals-hitl proved for ApprovalTasks/RunHistory and build-projects-service proved for
// ProjectMembers/Projects, applied here even though queues.QueueItems doesn't need a parent lookup
// to find a ROW (it only needs the parent to validate the QueueId the caller supplied actually
// belongs to their own tenant before an item is attached to it).
//
// Queues.manage IS CHECKED AGAINST THE CALLER'S OWN AMBIENT TENANT, not a tenant derived from
// queueId - the same reasoning build-projects-service's ProjectMembershipService.cs already
// documents for its own membership writes: because a queue is already invisible outside its own
// tenant (the global EF Core query filter on WorkQueueRecord), checking "does the caller hold
// queues.manage in their OWN ambient tenant" is equivalent to checking it in "the target queue's
// tenant" for every queue that could ever resolve from step 2 below - there is no real queue this
// check evaluates against the wrong tenant. Permission is checked BEFORE the queue lookup, so an
// unauthorized caller learns nothing about whether a given QueueId exists, mirroring
// ProjectMembershipService's own check-before-existence ordering.
//
// INSERT-FIRST IDEMPOTENT ADD, NEVER A SELECT-THEN-DECIDE. When Reference is supplied, this method
// always attempts the INSERT first and only reacts to a real UNIQUE-index violation - never a
// pre-check SELECT, which would itself be a read-then-write race on the very index it's trying to
// respect (two concurrent AddItemAsync calls for the same (QueueId, Reference) could both pass a
// pre-check SELECT and then both attempt to insert). This is the same insert-first discipline
// build-web-api-gateway's EfIdempotencyStore.TryReserveAsync already proved for the identical class
// of problem, and the one this chunk's own SKILL.md names as precedent.

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Domain.Exceptions;
using AgentPlatform.QueuesService.Infrastructure.Persistence.Records;

/// <summary>EF Core-backed <see cref="IQueueWriter"/>.</summary>
public sealed class EfQueueWriter : IQueueWriter
{
    /// <summary>The permission code gating every queue mutation - see
    /// data-model-specification.md §4.1's seeded permission-code list.</summary>
    private const string QueuesManagePermissionCode = "queues.manage";

    /// <summary>SQL Server error numbers for a real unique-index violation - matching
    /// build-web-api-gateway's EfIdempotencyStore.cs precedent for the identical translation.</summary>
    private static readonly int[] UniqueConstraintViolationErrorNumbers = { 2627, 2601 };

    private readonly QueuesDbContext _db;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly ICallerContextAccessor _callerContext;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the writer.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    /// <param name="permissionChecker">The platform's authorization seam (see IPermissionChecker.cs's header).</param>
    /// <param name="tenantContext">Ambient tenant accessor - both the permission check's target tenant and the scope queueId is resolved within.</param>
    /// <param name="callerContext">Ambient caller accessor - the permission check's subject.</param>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    public EfQueueWriter(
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
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller server-side unless they hold queues.manage in their own ambient tenant
    ///    - see this file's header for why this runs before the queue lookup below.
    /// 2. Resolve queueId through the ambient-tenant-filtered `_db.WorkQueues` DbSet; a queue
    ///    belonging to a different tenant or that does not exist throws QueueNotFoundException -
    ///    both cases collapse to the same result, by design.
    /// 2b. The new item carries InputMetadata with source "console" (written once; a database trigger refuses later changes).
    /// 3. If Reference is null, this is the ordinary, unlimited case: insert a brand-new row and
    ///    return its new ItemId.
    /// 4. If Reference is supplied, attempt the same insert first. A UNIQUE-index violation on
    ///    UQ_QueueItems_Queue_Reference (the filtered index, not a plain constraint - see that
    ///    index's own migration-script header) means a concurrent or prior call already won this
    ///    Reference for this QueueId; read back and return ITS ItemId instead of raising - the
    ///    insert-first idempotent-add contract IQueueWriter.AddItemAsync's remarks require.
    /// </remarks>
    public async Task<Guid> AddItemAsync(Guid queueId, string specificContentJson, string? reference, int priority, DateTime? dueDate)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);

        var queueExists = await _db.WorkQueues.AnyAsync(q => q.QueueId == queueId).ConfigureAwait(false);
        if (!queueExists)
        {
            throw new QueueNotFoundException(queueId);
        }

        var newItemId = Guid.NewGuid();
        var record = new QueueItemRecord
        {
            ItemId = newItemId,
            QueueId = queueId,
            StatusId = QueueItemStatus.New.ToStatusId(),
            Priority = priority,
            SpecificContent = specificContentJson,
            Reference = reference,
            RetryCount = 0,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime,
            DueDate = dueDate,
        };
        record.InputMetadata = AgentPlatform.QueuesService.Application.Dispatch.QueueInputMetadata.Build(
            AgentPlatform.QueuesService.Application.Dispatch.QueueInputMetadata.SourceConsole, null, null, null, null, null, record.CreatedAt, null);

        _db.QueueItems.Add(record);

        try
        {
            await _db.SaveChangesAsync().ConfigureAwait(false);
            return newItemId;
        }
        catch (DbUpdateException ex) when (reference is not null && ex.InnerException is SqlException { Number: var number } && UniqueConstraintViolationErrorNumbers.Contains(number))
        {
            _db.Entry(record).State = EntityState.Detached;

            var existingItemId = await _db.QueueItems
                .AsNoTracking()
                .Where(i => i.QueueId == queueId && i.Reference == reference)
                .Select(i => i.ItemId)
                .SingleAsync()
                .ConfigureAwait(false);

            return existingItemId;
        }
    }

    /// <summary>
    /// Throws <see cref="QueueAuthorizationException"/> unless the ambient caller holds
    /// <c>queues.manage</c> in their own ambient tenant.
    /// </summary>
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
