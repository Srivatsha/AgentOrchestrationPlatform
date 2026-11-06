// File: IdempotentTriggerFireLedger.cs
// EF Core-backed ITriggerFireLedger over registry.TriggerFireLog. The whole idempotency
// guarantee is the table's composite primary key (TriggerId, FireKey): this method always
// attempts an INSERT first, and treats a unique-constraint violation as the expected,
// non-exceptional "already fired" outcome - it never SELECTs first to decide whether to insert,
// which would reintroduce exactly the race a read-then-write pattern creates (two schedulers, or
// two overlapping poll cycles, both reading "not present" before either writes).

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="ITriggerFireLedger"/> using a unique-constraint-backed
/// insert as the concurrency guard.</summary>
public sealed class IdempotentTriggerFireLedger : ITriggerFireLedger
{
    /// <summary>SQL Server's error number for a primary-key/unique-constraint violation.</summary>
    private const int UniqueConstraintViolationErrorNumber = 2627;

    /// <summary>SQL Server's error number for a unique-index violation (distinct from a named
    /// constraint, but the same logical condition).</summary>
    private const int UniqueIndexViolationErrorNumber = 2601;

    private readonly WorkflowRegistryDbContext _db;
    private readonly TimeProvider _timeProvider;

    /// <summary>Creates the ledger.</summary>
    /// <param name="db">The EF Core context <c>registry.TriggerFireLog</c> is written through.</param>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    public IdempotentTriggerFireLedger(WorkflowRegistryDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Check this DbContext's own change tracker first for an already-tracked row with this
    ///    exact (TriggerId, FireKey) - calling this method twice against the SAME DbContext
    ///    instance for the same occurrence (a legitimate case: nothing in this port's contract
    ///    promises a caller a fresh context per call) would otherwise make EF Core's identity map
    ///    throw InvalidOperationException on the second Add, before a single statement reaches
    ///    SQL Server - a local, in-memory duplicate is exactly as "already fired" as a
    ///    database-level one, so it is reported the same way, not as an unhandled exception.
    /// 2. Otherwise, build a new row and attempt to insert it.
    /// 3. If the insert succeeds, this is the first time this occurrence has ever been recorded
    ///    (whether by this process or, per this component's specific requirement, a prior process
    ///    before a scheduler restart) - return true.
    /// 4. If it fails with a primary-key violation, another call already recorded this exact
    ///    occurrence (a genuine cross-process/cross-context race) - detach the failed entity,
    ///    swallow the exception, and return false. The detach is what keeps a failed attempt from
    ///    poisoning the rest of the caller's unit of work on this shared context.
    /// </remarks>
    public async Task<bool> TryRecordFireAsync(TriggerId triggerId, string fireKey, CancellationToken cancellationToken = default)
    {
        var alreadyTrackedLocally = _db.ChangeTracker.Entries<TriggerFireLogRecord>()
            .Any(e => e.Entity.TriggerId == triggerId.Value && e.Entity.FireKey == fireKey);
        if (alreadyTrackedLocally)
        {
            return false;
        }

        var entry = _db.TriggerFireLog.Add(new TriggerFireLogRecord
        {
            TriggerId = triggerId.Value,
            FireKey = fireKey,
            FiredAt = _timeProvider.GetUtcNow().UtcDateTime
        });

        try
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            entry.State = EntityState.Detached;
            return false;
        }
    }

    /// <inheritdoc />
    /// <remarks>Detaches any tracked copy first: <see cref="TryRecordFireAsync"/> treats a tracked
    /// row as already fired, so leaving it would suppress a retry on this same context.</remarks>
    public async Task ReleaseFireAsync(TriggerId triggerId, string fireKey, CancellationToken cancellationToken = default)
    {
        foreach (var entry in _db.ChangeTracker.Entries<TriggerFireLogRecord>()
            .Where(e => e.Entity.TriggerId == triggerId.Value && e.Entity.FireKey == fireKey)
            .ToList())
        {
            entry.State = EntityState.Detached;
        }

        await _db.TriggerFireLog
            .Where(f => f.TriggerId == triggerId.Value && f.FireKey == fireKey)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>True if the given <see cref="DbUpdateException"/> was caused by a SQL Server
    /// primary-key/unique-constraint or unique-index violation.</summary>
    private static bool IsUniqueConstraintViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException sqlEx &&
        sqlEx.Errors.Cast<SqlError>().Any(e => e.Number is UniqueConstraintViolationErrorNumber or UniqueIndexViolationErrorNumber);
}
