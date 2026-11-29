// File: EfQueueConsumer.cs
// The concrete IQueueConsumer - the single most important file in this chunk.
//
// ClaimNextAsync IS RAW ADO.NET, NEVER EF LINQ - no ORM can express an
// UPDATE...TOP(1)...ORDER BY...OUTPUT in one statement, per this chunk's own SKILL.md. The SQL text
// below is a single statement (a CTE feeding one UPDATE), never a read followed by a separate
// write:
//   1. The `candidate` CTE computes AT MOST ONE ItemId via TOP(1)...ORDER BY (Priority DESC,
//      CreatedAt ASC - higher Priority values claim first, then oldest-first), restricted to
//      Status = New AND an EXISTS join against queues.WorkQueues requiring TenantId = @TenantId -
//      the identical through-the-tenant-filtered-parent pattern build-approvals-hitl proved for
//      hitl.ApprovalTasks (EfApprovalTaskStore), applied here in raw SQL because this statement
//      bypasses the Multi-Tenancy library's EF query filters entirely (see QueuesDbContext.cs's
//      header).
//   2. THE CANDIDATE CTE USES WITH (UPDLOCK, ROWLOCK, READPAST) - REQUIRED, NOT OPTIONAL. Corrected
//      2026-10 after a real, reproducible failure: without these hints, under genuine contention
//      (proven by QueueClaimConcurrencyIntegrationTests's 12-consumers-for-5-items test, which
//      failed intermittently - "Expected 5, Actual 4" - once in roughly every 5-8 runs of the full
//      suite) multiple concurrent callers' CTEs can all compute the SAME candidate ItemId from the
//      same pre-lock snapshot under READ COMMITTED. Only one of them wins the UPDATE; every other
//      caller's UPDATE then matches zero rows (the row's StatusId is already InProgress) and
//      returns null for THAT caller - but null here does not mean "queue is empty," it means "my
//      one candidate pick lost the race," and with UPDLOCK/READPAST absent that caller never gets a
//      second pick at a genuinely-still-available row. Under enough concurrent contention this
//      starves a real, unclaimed item of ever being tried by anyone before every consumer in a
//      batch has already returned (successfully or with a stale-pick null). READPAST is the fix:
//      it makes the candidate SELECT skip any row currently locked by another in-flight claim
//      attempt and fall through to the next-best unclaimed row instead of blocking on it (UPDLOCK
//      ensures the lock taken during selection is compatible with the immediately-following UPDATE,
//      so the same row can't be re-picked by a third caller in the gap between the CTE's read and
//      the outer UPDATE's write). The outer UPDATE's own repeated `StatusId = @NewStatusId` predicate
//      stays in place as a second, independent guard - belt-and-suspenders against a double-claim -
//      but READPAST is what prevents the starvation bug; the repeated predicate alone never did.
//   3. ProcessedByConsumerId/StartedAt are stamped in the SAME SET clause as the status
//      transition - atomic with the claim, never a follow-up statement.
//   4. queues.manage is still checked (via the ambient ICallerContextAccessor against the explicit
//      tenantId parameter, since this method has no ambient tenant context of its own to use)
//      BEFORE the raw SQL runs at all.
//
// CompleteAsync/FailAsync ARE ordinary EF Core ExecuteUpdateAsync calls - a single statement each,
// never read-then-write, conditioned on (ItemId, ProcessedByConsumerId, StatusId = InProgress)
// matching the actual claim holder. FailAsync additionally embeds a correlated scalar subquery
// against `_db.WorkQueues` (`.Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()`)
// inside the SAME ExecuteUpdateAsync call to compare RetryCount+1 against the owning queue's
// MaxRetries - EF Core 8.0.10 translates this correlated-subquery shape into real SQL (confirmed
// against the real database), so the MaxRetries ceiling is enforced inside this one atomic
// statement, never left to the caller to check and re-add manually. A navigation-property reference
// (`i.Queue.MaxRetries`) was tried first and empirically failed to translate inside
// ExecuteUpdateAsync's SetProperty in this EF version ("Translation of member 'Queue' on entity
// type 'QueueItemRecord' failed... commonly occurs when the specified member is unmapped") even
// though the IDENTICAL navigation shape works fine inside an ordinary (non-ExecuteUpdate) query -
// this is why QueueItemRecord carries no `Queue` navigation property at all: every reference to the
// owning queue in this file is a correlated subquery against `_db.WorkQueues`, the one shape proven
// to translate inside both ExecuteUpdateAsync's Where AND SetProperty.
//
// A DEFENSE-IN-DEPTH ADDITION BEYOND THE INTERFACE'S LITERAL REMARKS, DOCUMENTED HERE RATHER THAN
// SILENT: CompleteAsync/FailAsync's conditional update additionally requires
// `_db.WorkQueues.Any(q => q.QueueId == i.QueueId)` - the identical through-the-tenant-filtered-
// parent EXISTS pattern EfApprovalTaskStore.TryResolveAsync already proved for hitl.ApprovalTasks
// (`_db.RunHistory.Any(rh => rh.RunId == t.RunId)`), relying on `_db.WorkQueues` already being
// filtered to the ambient tenant by the Multi-Tenancy library's global query filter - so this reads
// as "QueueId resolves to a queue this ambient tenant can see" without needing to compare TenantId
// explicitly (and without the value-converted TenantId property access through a navigation that
// EF Core's ExecuteUpdateAsync translator could not compile into SQL - a real, empirically-found
// translation gap, not merely a style preference: the original `i.Queue.TenantId.Value ==
// ambientTenantId` shape failed at runtime with "The LINQ expression ... could not be translated").
// component-technical-specification.md §16's own remarks for CompleteAsync/FailAsync only name
// `(ItemId, ProcessedByConsumerId)` as the enforced predicate - this chunk's DoD does too - but
// neither method's parameters carry an explicit tenantId the way ClaimNextAsync's does, and a
// caller who somehow learned another tenant's real (ItemId, ProcessedByConsumerId) pair would
// otherwise face no tenant check at all on this path (GUIDs make guessing infeasible in practice,
// but "infeasible to guess" is not the same guarantee as "provably scoped," and every other
// tenant-scoped mutation in this codebase resolves through its filtered parent first). Adding the
// EXISTS predicate is strictly more restrictive than the spec's literal predicate (it can only
// cause an outcome the interface's remarks already treat as legitimate - "not found/not your
// claim" - never a new way to succeed), so it does not contradict the named contract. Flagged for
// Architect confirmation at post-completion, the same judgment-call discipline
// build-projects-service's own ICallerContextAccessor.cs documents for its analogous gap.
//

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

using System.Data;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Domain.Exceptions;

/// <summary>EF Core/raw-ADO.NET-backed <see cref="IQueueConsumer"/>. See this file's header for why
/// <see cref="ClaimNextAsync"/> is raw SQL while <see cref="CompleteAsync"/>/<see cref="FailAsync"/>
/// are ordinary EF Core <c>ExecuteUpdateAsync</c> calls.</summary>
public sealed class EfQueueConsumer : IQueueConsumer, IQueueConsumerOperations
{
    /// <summary>The permission code gating every queue mutation for a user.</summary>
    private const string QueuesManagePermissionCode = "queues.manage";

    /// <summary>The service permission that lets the queue consumer's service principal claim, complete, fail and release items (build-queue-consumer; migration 0060).</summary>
    public const string QueuesConsumePermissionCode = "svc.queues.consume";

    private static readonly byte NewStatusId = QueueItemStatus.New.ToStatusId();
    private static readonly byte InProgressStatusId = QueueItemStatus.InProgress.ToStatusId();
    private static readonly byte SuccessfulStatusId = QueueItemStatus.Successful.ToStatusId();
    private static readonly byte FailedStatusId = QueueItemStatus.Failed.ToStatusId();

    /// <summary>
    /// The single atomic claim statement - see this file's header, point 2, for why the outer
    /// UPDATE's WHERE repeats <c>StatusId = @NewStatusId</c> rather than trusting the CTE's own
    /// read. Internal rather than private, visible to AgentPlatform.QueuesService.Tests via
    /// InternalsVisibleTo, so this chunk's Definition of Done item - "IX_QueueItems_Claimable's real
    /// query plan checked against ClaimNextAsync's actual SQL... not assumed from the column list
    /// alone" - can validate the REAL production statement's execution plan directly, rather than a
    /// hand-copied duplicate that could silently drift out of sync with this file.
    /// </summary>
    internal const string ClaimNextSql = @"
DECLARE @claimed TABLE (ItemId UNIQUEIDENTIFIER, QueueId UNIQUEIDENTIFIER, Priority INT, SpecificContent NVARCHAR(MAX), Reference NVARCHAR(400), RetryCount INT, ProcessedByConsumerId UNIQUEIDENTIFIER, CreatedAt DATETIME2, StartedAt DATETIME2, DueDate DATETIME2, BatchId NVARCHAR(100), AddedByRunId UNIQUEIDENTIFIER);
WITH candidate AS (
    SELECT TOP (1) i.ItemId
    FROM queues.QueueItems i WITH (UPDLOCK, ROWLOCK, READPAST)
    WHERE i.QueueId = @QueueId
      AND i.StatusId = @NewStatusId
      AND EXISTS (SELECT 1 FROM queues.WorkQueues q WHERE q.QueueId = i.QueueId AND q.TenantId = @TenantId)
    ORDER BY i.Priority DESC, i.CreatedAt ASC
)
UPDATE i
SET i.StatusId = @InProgressStatusId,
    i.ProcessedByConsumerId = @ConsumerId,
    i.StartedAt = @Now
OUTPUT inserted.ItemId, inserted.QueueId, inserted.Priority, inserted.SpecificContent,
       inserted.Reference, inserted.RetryCount, inserted.ProcessedByConsumerId,
       inserted.CreatedAt, inserted.StartedAt, inserted.DueDate, inserted.BatchId, inserted.AddedByRunId
INTO @claimed (ItemId, QueueId, Priority, SpecificContent, Reference, RetryCount, ProcessedByConsumerId, CreatedAt, StartedAt, DueDate, BatchId, AddedByRunId)
FROM queues.QueueItems i
JOIN candidate c ON c.ItemId = i.ItemId
WHERE i.StatusId = @NewStatusId;
SELECT ItemId, QueueId, Priority, SpecificContent, Reference, RetryCount, ProcessedByConsumerId, CreatedAt, StartedAt, DueDate, BatchId, AddedByRunId FROM @claimed;";

    private readonly QueuesDbContext _db;
    private readonly IPermissionChecker _permissionChecker;
    private readonly ITenantContextAccessor _tenantContext;
    private readonly ICallerContextAccessor _callerContext;
    private readonly TimeProvider _timeProvider;
    private readonly IServicePrincipalPermissionChecker? _servicePermissions;

    /// <summary>Creates the consumer.</summary>
    /// <param name="db">The EF Core context - used directly by CompleteAsync/FailAsync, and as the
    /// connection source for ClaimNextAsync's raw SQL (see this file's header).</param>
    /// <param name="permissionChecker">The platform's authorization seam.</param>
    /// <param name="tenantContext">Ambient tenant accessor - used by CompleteAsync/FailAsync (both
    /// for the queues.manage check and the defense-in-depth tenant join this file's header
    /// documents). ClaimNextAsync does not use this - its tenant comes from its own explicit
    /// parameter.</param>
    /// <param name="callerContext">Ambient caller accessor - the permission check's subject for
    /// every method here, including ClaimNextAsync.</param>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    /// <param name="servicePermissions">Answers for a service principal (the queue consumer, svc.queues.consume). Optional: without it only users holding queues.manage are accepted,
    /// exactly as before build-queue-consumer.</param>
    public EfQueueConsumer(
        QueuesDbContext db,
        IPermissionChecker permissionChecker,
        ITenantContextAccessor tenantContext,
        ICallerContextAccessor callerContext,
        TimeProvider timeProvider,
        IServicePrincipalPermissionChecker? servicePermissions = null)
    {
        _db = db;
        _permissionChecker = permissionChecker;
        _tenantContext = tenantContext;
        _callerContext = callerContext;
        _timeProvider = timeProvider;
        _servicePermissions = servicePermissions;
    }

    /// <summary>
    /// Bounded retry ceiling for <see cref="ClaimNextAsync"/> - see that method's remarks for why
    /// a zero-row result from one attempt is ambiguous ("queue is empty" vs. "this attempt's one
    /// candidate pick lost a race to a faster concurrent caller") and must be distinguished by
    /// trying again, not by returning null on the first zero-row result.
    /// </summary>
    private const int ClaimRetryLimit = 8;

    /// <inheritdoc />
    /// <remarks>
    /// Corrected 2026-10 after a real, reproducible failure in
    /// QueueClaimConcurrencyIntegrationTests (12 consumers racing 5 items occasionally claimed only
    /// 4 - see ClaimNextSql's header for the full root-cause analysis). A single attempt's
    /// zero-row result is ambiguous between "nothing left to claim" and "my one candidate pick lost
    /// a race"; this method retries the whole atomic statement (never a read-then-write within an
    /// attempt - each attempt is still exactly one statement) up to <see cref="ClaimRetryLimit"/>
    /// times before concluding the queue is genuinely empty. Every retry re-evaluates the candidate
    /// CTE fresh against the row's current state, so a retry after losing a race simply picks
    /// whatever is now the next-best unclaimed row - this is what actually closes the starvation
    /// gap, independent of how the lock hints inside ClaimNextSql behave under any given isolation
    /// setting.
    /// </remarks>
    public async Task<QueueItem?> ClaimNextAsync(Guid queueId, Guid consumerId, Guid tenantId)
    {
        await EnsureCallerMayConsumeAsync(tenantId).ConfigureAwait(false);

        for (var attempt = 0; attempt < ClaimRetryLimit; attempt++)
        {
            var claimed = await TryClaimOnceAsync(queueId, consumerId, tenantId).ConfigureAwait(false);
            if (claimed is not null)
            {
                return claimed;
            }

            if (!await AnyClaimableAsync(queueId, tenantId).ConfigureAwait(false))
            {
                // Genuinely nothing left to claim - not merely "my last pick lost a race."
                return null;
            }
        }

        // Exhausted the retry ceiling while claimable items still exist: pathological contention,
        // not an empty queue. Returning null here (rather than throwing) keeps this caller's
        // behavior indistinguishable from the ordinary "nothing available right now" case from the
        // caller's point of view - it may simply retry again later, per IQueueClaimStrategy's own
        // null-meaning contract.
        return null;
    }

    /// <summary>One attempt at <see cref="ClaimNextSql"/> - exactly one atomic statement, never a
    /// read-then-write. Returns null if this attempt's candidate pick matched zero rows (either the
    /// queue is empty, or a faster concurrent caller claimed it first) - the caller decides what a
    /// null result means by additionally calling <see cref="AnyClaimableAsync"/>.</summary>
    private async Task<QueueItem?> TryClaimOnceAsync(Guid queueId, Guid consumerId, Guid tenantId)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var connection = _db.Database.GetDbConnection();
        await _db.Database.OpenConnectionAsync().ConfigureAwait(false);
        try
        {
            await using var command = (SqlCommand)connection.CreateCommand();
            command.CommandText = ClaimNextSql;
            command.CommandType = CommandType.Text;
            command.Parameters.AddWithValue("@QueueId", queueId);
            command.Parameters.AddWithValue("@TenantId", tenantId);
            command.Parameters.AddWithValue("@ConsumerId", consumerId);
            command.Parameters.AddWithValue("@Now", now);
            command.Parameters.AddWithValue("@NewStatusId", NewStatusId);
            command.Parameters.AddWithValue("@InProgressStatusId", InProgressStatusId);

            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            if (!await reader.ReadAsync().ConfigureAwait(false))
            {
                return null;
            }

            return new QueueItem(
                ItemId: reader.GetGuid(0),
                QueueId: reader.GetGuid(1),
                Priority: reader.GetInt32(2),
                SpecificContentJson: reader.GetString(3),
                Reference: reader.IsDBNull(4) ? null : reader.GetString(4),
                RetryCount: reader.GetInt32(5),
                ProcessedByConsumerId: reader.GetGuid(6),
                CreatedAt: new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(7), DateTimeKind.Utc)),
                StartedAt: new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(8), DateTimeKind.Utc)),
                DueDate: reader.IsDBNull(9) ? null : new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(9), DateTimeKind.Utc)),
                BatchId: reader.IsDBNull(10) ? null : reader.GetString(10),
                AddedByRunId: reader.IsDBNull(11) ? null : reader.GetGuid(11));
        }
        finally
        {
            await _db.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Read-only check: does this queue still have a New item that some attempt simply
    /// hasn't won the race for yet? Distinguishes a genuinely empty queue from a retry-worthy lost
    /// race in <see cref="ClaimNextAsync"/>. Cannot itself reintroduce the claim race - it never
    /// mutates a row. The <paramref name="tenantId"/> parameter is unused directly (matching
    /// CompleteAsync/FailAsync's existing pattern in this file): `_db.WorkQueues` is already scoped
    /// to the Multi-Tenancy library's own ambient global query filter, which every test/caller in
    /// this chunk constructs to match ClaimNextAsync's explicit tenantId parameter 1:1.</summary>
    private async Task<bool> AnyClaimableAsync(Guid queueId, Guid tenantId) =>
        await _db.QueueItems
            .AnyAsync(i => i.QueueId == queueId
                        && i.StatusId == NewStatusId
                        && _db.WorkQueues.Any(q => q.QueueId == i.QueueId))
            .ConfigureAwait(false);

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller server-side unless they hold queues.manage in their own ambient tenant.
    /// 2. Run ONE atomic UPDATE ... WHERE ItemId = @id AND ProcessedByConsumerId = @consumerId AND
    ///    StatusId = InProgress AND Queue.TenantId = ambient tenant (see this file's header for the
    ///    last predicate's rationale), via ExecuteUpdateAsync.
    /// 3. rowsAffected = 1 means this call performed the completion.
    /// 4. Otherwise, a diagnostic-only follow-up (no mutation, so it cannot reintroduce the race
    ///    step 2 already closed) distinguishes "no such item exists at all" (QueueItemNotFoundException)
    ///    from "it exists but this caller does not hold its current claim" (QueueItemClaimMismatchException).
    /// </remarks>
    public async Task CompleteAsync(Guid itemId, Guid consumerId, string? outputJson)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);

        if (await CompleteCoreAsync(itemId, consumerId, null, outputJson).ConfigureAwait(false) == 1)
        {
            return;
        }

        await ThrowAppropriateClaimExceptionAsync(itemId, consumerId).ConfigureAwait(false);
    }

    /// <summary>The conditional completion UPDATE shared by CompleteAsync (any claim of the consumer) and CompleteClaimAsync (one claim, by its time).</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="consumerId">The claim holder.</param>
    /// <param name="claimedAtUtc">When not null, the UPDATE also requires StartedAt to equal it (ties the write to one claim).</param>
    /// <param name="outputJson">The output to record.</param>
    /// <returns>The rows changed (0 or 1).</returns>
    /// <remarks>Steps: build the predicate (item, holder, InProgress, queue visible to the tenant, optionally the claim time); run ONE ExecuteUpdateAsync.</remarks>
    private async Task<int> CompleteCoreAsync(Guid itemId, Guid consumerId, DateTime? claimedAtUtc, string? outputJson)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var query = _db.QueueItems
            .Where(i => i.ItemId == itemId
                     && i.ProcessedByConsumerId == consumerId
                     && i.StatusId == InProgressStatusId
                     && _db.WorkQueues.Any(q => q.QueueId == i.QueueId));
        if (claimedAtUtc is { } claimed)
        {
            query = query.Where(i => i.StartedAt == claimed);
        }

        return await query
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(i => i.StatusId, SuccessfulStatusId)
                .SetProperty(i => i.OutputData, outputJson)
                .SetProperty(i => i.EndedAt, now))
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>Steps: check the permission; run the shared completion UPDATE with the claim time in the WHERE; true when one row changed, false (nothing changed, no exception) for a stale claim.</remarks>
    public async Task<bool> CompleteClaimAsync(Guid itemId, Guid consumerId, DateTime claimedAtUtc, string? outputJson)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        return await CompleteCoreAsync(itemId, consumerId, claimedAtUtc, outputJson).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Reject the caller server-side unless they hold queues.manage in their own ambient tenant.
    /// 2. Run ONE atomic UPDATE, conditioned identically to CompleteAsync, that simultaneously:
    ///    increments RetryCount, decides (via a correlated scalar subquery against
    ///    <c>_db.WorkQueues</c> resolving the owning queue's MaxRetries - see this file's header for
    ///    why this is a subquery and not a navigation-property reference) whether to requeue to New
    ///    or move to Failed, and clears/sets ProcessedByConsumerId/StartedAt/EndedAt accordingly -
    ///    MaxRetries is enforced here, never left to the caller to check and re-add manually.
    /// 3. Same NotFound/ClaimMismatch diagnostic split as CompleteAsync on zero rows affected.
    /// </remarks>
    public async Task FailAsync(Guid itemId, Guid consumerId, string exceptionMessage)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);

        if (await FailCoreAsync(itemId, consumerId, null, exceptionMessage).ConfigureAwait(false) == 1)
        {
            return;
        }

        await ThrowAppropriateClaimExceptionAsync(itemId, consumerId).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>Steps: check the permission; run the shared failure UPDATE with the claim time in the WHERE; true when one row changed, false (nothing changed, no exception) for a stale claim.</remarks>
    public async Task<bool> FailClaimAsync(Guid itemId, Guid consumerId, DateTime claimedAtUtc, string exceptionMessage)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        return await FailCoreAsync(itemId, consumerId, claimedAtUtc, exceptionMessage).ConfigureAwait(false) == 1;
    }

    /// <inheritdoc />
    /// <remarks>Steps: check the permission; run the shared failure UPDATE with the claim time in the WHERE, with the retry switched off when allowRetry is false and OutputData set when given; true when one row changed.</remarks>
    public async Task<bool> FailClaimAsync(Guid itemId, Guid consumerId, DateTime claimedAtUtc, string exceptionMessage, bool allowRetry, string? outputJson)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        return await FailCoreAsync(itemId, consumerId, claimedAtUtc, exceptionMessage, allowRetry, outputJson).ConfigureAwait(false) == 1;
    }

    /// <summary>The conditional failure UPDATE shared by FailAsync (any claim of the consumer) and FailClaimAsync (one claim, by its time).</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="consumerId">The claim holder.</param>
    /// <param name="claimedAtUtc">When not null, the UPDATE also requires StartedAt to equal it.</param>
    /// <param name="exceptionMessage">The error text to store.</param>
    /// <returns>The rows changed (0 or 1).</returns>
    /// <remarks>Steps: build the predicate (item, holder, InProgress, queue visible to the tenant, optionally the claim time); run ONE ExecuteUpdateAsync that increments RetryCount and requeues or fails (never requeues when allowRetry is false) and, when outputJson is given, stores it as OutputData.</remarks>
    private async Task<int> FailCoreAsync(Guid itemId, Guid consumerId, DateTime? claimedAtUtc, string exceptionMessage, bool allowRetry = true, string? outputJson = null)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var query = _db.QueueItems
            .Where(i => i.ItemId == itemId
                     && i.ProcessedByConsumerId == consumerId
                     && i.StatusId == InProgressStatusId
                     && _db.WorkQueues.Any(q => q.QueueId == i.QueueId));
        if (claimedAtUtc is { } claimed)
        {
            query = query.Where(i => i.StartedAt == claimed);
        }

        return await query
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(i => i.RetryCount, i => i.RetryCount + 1)
                .SetProperty(i => i.StatusId, i => (allowRetry && i.RetryCount + 1 < _db.WorkQueues.Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? NewStatusId : FailedStatusId)
                .SetProperty(i => i.ProcessedByConsumerId, i => (allowRetry && i.RetryCount + 1 < _db.WorkQueues.Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? (Guid?)null : i.ProcessedByConsumerId)
                .SetProperty(i => i.StartedAt, i => (allowRetry && i.RetryCount + 1 < _db.WorkQueues.Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? (DateTime?)null : i.StartedAt)
                .SetProperty(i => i.EndedAt, i => (allowRetry && i.RetryCount + 1 < _db.WorkQueues.Where(q => q.QueueId == i.QueueId).Select(q => q.MaxRetries).First()) ? (DateTime?)null : now)
                .SetProperty(i => i.ExceptionMessage, exceptionMessage)
                .SetProperty(i => i.OutputData, i => outputJson ?? i.OutputData))
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Diagnostic-only follow-up (no mutation) distinguishing "item does not exist (or belongs to a
    /// different tenant)" from "exists in the caller's own tenant but this caller does not hold its
    /// current claim" after a zero-row conditional update. Scoped to the ambient tenant via the same
    /// EXISTS-against-the-filtered-WorkQueues-DbSet pattern the preceding UPDATE used (see this
    /// file's header), so a cross-tenant item id is indistinguishable from a genuinely nonexistent
    /// one - the identical collapse EfApprovalTaskStore.TryResolveAsync already proved for
    /// hitl.ApprovalTasks. Read-only, so it cannot reintroduce the race the preceding UPDATE already
    /// closed.
    /// </summary>
    private async Task ThrowAppropriateClaimExceptionAsync(Guid itemId, Guid consumerId)
    {
        var existsInTenant = await _db.QueueItems
            .AnyAsync(i => i.ItemId == itemId && _db.WorkQueues.Any(q => q.QueueId == i.QueueId))
            .ConfigureAwait(false);

        if (!existsInTenant)
        {
            throw new QueueItemNotFoundException(itemId);
        }

        throw new QueueItemClaimMismatchException(itemId, consumerId);
    }

    /// <summary>
    /// Throws <see cref="QueueAuthorizationException"/> unless the ambient caller may consume in their own ambient tenant:
    /// a user holding <c>queues.manage</c>, or a service principal holding <c>svc.queues.consume</c>.
    /// </summary>
    private async Task EnsureCallerCanManageAsync() =>
        await EnsureCallerMayConsumeAsync(_tenantContext.Current.Value).ConfigureAwait(false);

    /// <summary>
    /// Throws <see cref="QueueAuthorizationException"/> unless the ambient caller may consume items of <paramref name="tenantId"/>.
    /// </summary>
    /// <param name="tenantId">The tenant whose items are touched.</param>
    /// <remarks>
    /// Steps:
    /// 1. Ask the user checker for queues.manage with the caller id. A service account id is not a user, so this is false for the consumer.
    /// 2. Otherwise, when a service checker is registered, ask it for svc.queues.consume with the same id. A user id is not a service account, so this is false for a user.
    /// 3. Neither holds: throw. There is no crossover between the two sets (threat note QC7).
    /// </remarks>
    private async Task EnsureCallerMayConsumeAsync(Guid tenantId)
    {
        var callerId = _callerContext.CurrentUserId;

        if (await _permissionChecker.HasPermissionAsync(tenantId, callerId, QueuesManagePermissionCode).ConfigureAwait(false))
        {
            return;
        }

        if (_servicePermissions is not null
            && await _servicePermissions.HasPermissionAsync(tenantId, callerId, QueuesConsumePermissionCode).ConfigureAwait(false))
        {
            return;
        }

        throw new QueueAuthorizationException(tenantId, callerId);
    }

    /// <summary>The claim statement guarded by a per-consumer concurrency limit. Internal so tests can read the real text.</summary>
    internal const string ClaimWithinLimitSql = @"
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @LockResult INT;
EXEC @LockResult = sp_getapplock @Resource = @LockName, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 10000;
IF @LockResult < 0
BEGIN
    ROLLBACK TRANSACTION;
    THROW 51000, 'The queue claim lock could not be taken.', 1;
END
DECLARE @claimed TABLE (ItemId UNIQUEIDENTIFIER, QueueId UNIQUEIDENTIFIER, Priority INT, SpecificContent NVARCHAR(MAX), Reference NVARCHAR(400), RetryCount INT, ProcessedByConsumerId UNIQUEIDENTIFIER, CreatedAt DATETIME2, StartedAt DATETIME2, DueDate DATETIME2, BatchId NVARCHAR(100), AddedByRunId UNIQUEIDENTIFIER);
DECLARE @Active INT = (SELECT COUNT(*) FROM queues.QueueItems
                       WHERE QueueId = @QueueId AND StatusId = @InProgressStatusId AND ProcessedByConsumerId = @ConsumerId);
IF @Active < @MaxInProgress
BEGIN
    ;WITH candidate AS (
        SELECT TOP (1) i.ItemId
        FROM queues.QueueItems i WITH (UPDLOCK, ROWLOCK, READPAST)
        WHERE i.QueueId = @QueueId
          AND i.StatusId = @NewStatusId
          AND EXISTS (SELECT 1 FROM queues.WorkQueues q WHERE q.QueueId = i.QueueId AND q.TenantId = @TenantId)
        ORDER BY i.Priority DESC, i.CreatedAt ASC
    )
    UPDATE i
    SET i.StatusId = @InProgressStatusId,
        i.ProcessedByConsumerId = @ConsumerId,
        i.StartedAt = @Now
    OUTPUT inserted.ItemId, inserted.QueueId, inserted.Priority, inserted.SpecificContent,
           inserted.Reference, inserted.RetryCount, inserted.ProcessedByConsumerId,
           inserted.CreatedAt, inserted.StartedAt, inserted.DueDate, inserted.BatchId, inserted.AddedByRunId
    INTO @claimed (ItemId, QueueId, Priority, SpecificContent, Reference, RetryCount, ProcessedByConsumerId, CreatedAt, StartedAt, DueDate, BatchId, AddedByRunId)
    FROM queues.QueueItems i
    JOIN candidate c ON c.ItemId = i.ItemId
    WHERE i.StatusId = @NewStatusId;
END
COMMIT TRANSACTION;
SELECT ItemId, QueueId, Priority, SpecificContent, Reference, RetryCount, ProcessedByConsumerId, CreatedAt, StartedAt, DueDate, BatchId, AddedByRunId FROM @claimed;";

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Check the permission for the explicit tenant (queues.manage for a user, svc.queues.consume for a service principal).
    /// 2. Reject a limit below 1.
    /// 3. Up to ClaimRetryLimit times, run ClaimWithinLimitSql: it takes an application lock named for (queue, consumer), counts the consumer's InProgress items of the queue and,
    ///    only below the limit, runs the same single-statement tenant-joined claim as ClaimNextAsync, all in one transaction. Two workers therefore serialise on the lock and
    ///    can never both pass the count.
    /// 4. A null result is ambiguous exactly as in ClaimNextAsync (empty, a lost race, or now at the limit): at the limit return null; with claimable items left, try again; else null.
    /// </remarks>
    public async Task<QueueItem?> ClaimNextWithinLimitAsync(Guid queueId, Guid consumerId, Guid tenantId, int maxInProgress)
    {
        await EnsureCallerMayConsumeAsync(tenantId).ConfigureAwait(false);
        if (maxInProgress < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxInProgress), maxInProgress, "The concurrency limit must be at least 1.");
        }

        for (var attempt = 0; attempt < ClaimRetryLimit; attempt++)
        {
            var claimed = await TryClaimWithinLimitOnceAsync(queueId, consumerId, tenantId, maxInProgress).ConfigureAwait(false);
            if (claimed is not null)
            {
                return claimed;
            }

            var held = await _db.QueueItems
                .CountAsync(i => i.QueueId == queueId && i.StatusId == InProgressStatusId && i.ProcessedByConsumerId == consumerId)
                .ConfigureAwait(false);
            if (held >= maxInProgress || !await AnyClaimableAsync(queueId, tenantId).ConfigureAwait(false))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>One attempt at <see cref="ClaimWithinLimitSql"/>; null when it claimed nothing.</summary>
    private async Task<QueueItem?> TryClaimWithinLimitOnceAsync(Guid queueId, Guid consumerId, Guid tenantId, int maxInProgress)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var connection = _db.Database.GetDbConnection();
        await _db.Database.OpenConnectionAsync().ConfigureAwait(false);
        try
        {
            await using var command = (SqlCommand)connection.CreateCommand();
            command.CommandText = ClaimWithinLimitSql;
            command.CommandType = CommandType.Text;
            command.Parameters.AddWithValue("@LockName", $"queue-claim:{consumerId:N}:{queueId:N}");
            command.Parameters.AddWithValue("@QueueId", queueId);
            command.Parameters.AddWithValue("@TenantId", tenantId);
            command.Parameters.AddWithValue("@ConsumerId", consumerId);
            command.Parameters.AddWithValue("@Now", now);
            command.Parameters.AddWithValue("@MaxInProgress", maxInProgress);
            command.Parameters.AddWithValue("@NewStatusId", NewStatusId);
            command.Parameters.AddWithValue("@InProgressStatusId", InProgressStatusId);

            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
            if (!await reader.ReadAsync().ConfigureAwait(false))
            {
                return null;
            }

            return new QueueItem(
                ItemId: reader.GetGuid(0),
                QueueId: reader.GetGuid(1),
                Priority: reader.GetInt32(2),
                SpecificContentJson: reader.GetString(3),
                Reference: reader.IsDBNull(4) ? null : reader.GetString(4),
                RetryCount: reader.GetInt32(5),
                ProcessedByConsumerId: reader.GetGuid(6),
                CreatedAt: new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(7), DateTimeKind.Utc)),
                StartedAt: new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(8), DateTimeKind.Utc)),
                DueDate: reader.IsDBNull(9) ? null : new DateTimeOffset(DateTime.SpecifyKind(reader.GetDateTime(9), DateTimeKind.Utc)),
                BatchId: reader.IsDBNull(10) ? null : reader.GetString(10),
                AddedByRunId: reader.IsDBNull(11) ? null : reader.GetGuid(11));
        }
        finally
        {
            await _db.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Check the permission in the ambient tenant.
    /// 2. ONE conditional UPDATE (same predicate as CompleteAsync: item, claim holder, InProgress, queue visible to the tenant) back to New, with the claim and times cleared and
    ///    RetryCount and the last error left as they are: no retry is consumed.
    /// 3. Zero rows: the same NotFound / ClaimMismatch diagnostic as CompleteAsync.
    /// </remarks>
    public async Task ReleaseClaimAsync(Guid itemId, Guid consumerId)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);

        if (await ReleaseCoreAsync(itemId, consumerId, null).ConfigureAwait(false) == 1)
        {
            return;
        }

        await ThrowAppropriateClaimExceptionAsync(itemId, consumerId).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>Steps: check the permission; run the shared release UPDATE with the claim time in the WHERE; true when one row changed, false (nothing changed, no exception) for a stale claim.</remarks>
    public async Task<bool> ReleaseClaimAsync(Guid itemId, Guid consumerId, DateTime claimedAtUtc)
    {
        await EnsureCallerCanManageAsync().ConfigureAwait(false);
        return await ReleaseCoreAsync(itemId, consumerId, claimedAtUtc).ConfigureAwait(false) == 1;
    }

    /// <summary>The conditional release UPDATE shared by both ReleaseClaimAsync overloads.</summary>
    /// <param name="itemId">The item.</param>
    /// <param name="consumerId">The claim holder.</param>
    /// <param name="claimedAtUtc">When not null, the UPDATE also requires StartedAt to equal it.</param>
    /// <returns>The rows changed (0 or 1).</returns>
    /// <remarks>Steps: build the predicate (item, holder, InProgress, queue visible to the tenant, optionally the claim time); run ONE ExecuteUpdateAsync back to New, claim and times cleared, no retry consumed.</remarks>
    private async Task<int> ReleaseCoreAsync(Guid itemId, Guid consumerId, DateTime? claimedAtUtc)
    {
        var query = _db.QueueItems
            .Where(i => i.ItemId == itemId
                     && i.ProcessedByConsumerId == consumerId
                     && i.StatusId == InProgressStatusId
                     && _db.WorkQueues.Any(q => q.QueueId == i.QueueId));
        if (claimedAtUtc is { } claimed)
        {
            query = query.Where(i => i.StartedAt == claimed);
        }

        return await query
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(i => i.StatusId, NewStatusId)
                .SetProperty(i => i.ProcessedByConsumerId, (Guid?)null)
                .SetProperty(i => i.StartedAt, (DateTime?)null)
                .SetProperty(i => i.EndedAt, (DateTime?)null))
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the item's status through the tenant-filtered queue (a foreign item reads as missing).
    /// </remarks>
    public async Task<QueueItemStatus?> GetItemStatusAsync(Guid itemId)
    {
        var statusId = await _db.QueueItems.AsNoTracking()
            .Where(i => i.ItemId == itemId && _db.WorkQueues.Any(q => q.QueueId == i.QueueId))
            .Select(i => (byte?)i.StatusId)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);
        return statusId is null ? null : QueueItemStatusExtensions.ParseStatusId(statusId.Value);
    }
}
