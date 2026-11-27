// File: EfLeaseStore.cs
// The real ILeaseStore over security.CredentialLeases (migration 0049). Every method is one parameterised EF Core statement; revocation is a single
// UPDATE of RevokedAt only (the database denies the application role UPDATE on every other column of this table), written with ExecuteUpdate so no
// tracked entity is involved. A failed insert clears the change tracker: the shared per-request DbContext must not keep the failed row and retry it
// inside the next SaveChanges of the audit logger.

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Infrastructure.Persistence.Entities;

using Microsoft.EntityFrameworkCore;

/// <summary>Persists and reads the Broker's lease records in <c>security.CredentialLeases</c>.</summary>
public sealed class EfLeaseStore : ILeaseStore
{
    private readonly CredentialBrokerDbContext _db;

    /// <summary>Creates the store over the given context.</summary>
    /// <param name="db">The Broker's narrow DbContext.</param>
    public EfLeaseStore(CredentialBrokerDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Map the record to the EF shape (times as UTC; no secret value exists in the shape).
    /// 2. Add and SaveChanges: one INSERT, awaited before the Broker returns the lease.
    /// 3. On any failure clear the change tracker (so the failed row is not retried by a later SaveChanges on this context) and rethrow.
    /// </remarks>
    public async Task AddAsync(LeaseRecord record)
    {
        _db.CredentialLeases.Add(new CredentialLeaseRecord
        {
            LeaseId = record.LeaseId,
            RunId = record.RunId?.Value,
            ConnectionTestId = record.ConnectionTestId,
            RelationalJobId = record.RelationalJobId,
            IntakeCycleId = record.IntakeCycleId,
            MailboxJobId = record.MailboxJobId,
            TenantId = record.TenantId.Value,
            TargetType = record.Scope.TargetType,
            ScopeName = record.Scope.ScopeName,
            BackendLeaseId = record.BackendLeaseId,
            IssuedToClientId = record.IssuedToClientId,
            IssuedAt = record.IssuedAt.UtcDateTime,
            ExpiresAt = record.ExpiresAt.UtcDateTime,
            RevokedAt = record.RevokedAt?.UtcDateTime,
        });

        try
        {
            await _db.SaveChangesAsync().ConfigureAwait(false);
        }
        catch
        {
            _db.ChangeTracker.Clear();
            throw;
        }
    }

    /// <inheritdoc/>
    /// <remarks>Steps: read the row by primary key without tracking; map it to the Application record, or return null.</remarks>
    public async Task<LeaseRecord?> FindAsync(Guid leaseId)
    {
        var row = await _db.CredentialLeases.AsNoTracking().FirstOrDefaultAsync(r => r.LeaseId == leaseId).ConfigureAwait(false);
        return row is null ? null : Map(row);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: UPDATE RevokedAt where the lease id matches and RevokedAt is still null, so the earliest revocation time is kept.</remarks>
    public async Task MarkRevokedAsync(Guid leaseId, DateTimeOffset revokedAt)
    {
        var at = revokedAt.UtcDateTime;
        await _db.CredentialLeases
            .Where(r => r.LeaseId == leaseId && r.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.RevokedAt, at))
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: UPDATE ReapAttempts = ReapAttempts + 1 and NextReapAt on a still-unrevoked row (only these two columns; every other column is denied to the application role).</remarks>
    public async Task RecordReapFailureAsync(Guid leaseId, DateTimeOffset nextAttemptAt)
    {
        var next = nextAttemptAt.UtcDateTime;
        await _db.CredentialLeases
            .Where(r => r.LeaseId == leaseId && r.RevokedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ReapAttempts, r => r.ReapAttempts + 1).SetProperty(r => r.NextReapAt, next))
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: select unrevoked rows with ExpiresAt at or before the cut-off, oldest expiry first, at most the batch size; map each.</remarks>
    public async Task<IReadOnlyList<LeaseRecord>> ListExpiredUnrevokedAsync(DateTimeOffset expiredBefore, int batchSize)
    {
        var cutoff = expiredBefore.UtcDateTime;
        var rows = await _db.CredentialLeases.AsNoTracking()
            .Where(r => r.RevokedAt == null && r.ExpiresAt <= cutoff && (r.NextReapAt == null || r.NextReapAt <= cutoff))
            .OrderBy(r => r.ReapAttempts)
            .ThenBy(r => r.ExpiresAt)
            .Take(batchSize)
            .ToListAsync()
            .ConfigureAwait(false);
        return rows.Select(Map).ToList();
    }

    /// <inheritdoc/>
    /// <remarks>Steps: one EXISTS query on ConnectionTestId with RevokedAt null (backed by the filtered unique index).</remarks>
    public Task<bool> HasOutstandingProbeLeaseAsync(Guid connectionTestId) =>
        _db.CredentialLeases.AsNoTracking().AnyAsync(r => r.ConnectionTestId == connectionTestId && r.RevokedAt == null);

    /// <inheritdoc/>
    /// <remarks>Steps: one EXISTS query on RelationalJobId with RevokedAt null (backed by the filtered unique index UX_CredentialLeases_OpenRelationalJob).</remarks>
    public Task<bool> HasOutstandingRelationalJobLeaseAsync(Guid relationalJobId) =>
        _db.CredentialLeases.AsNoTracking().AnyAsync(r => r.RelationalJobId == relationalJobId && r.RevokedAt == null);

    /// <inheritdoc/>
    /// <remarks>Steps: one EXISTS query on IntakeCycleId or MailboxJobId with RevokedAt null (backed by the filtered unique indexes of migration 0059).</remarks>
    public Task<bool> HasOutstandingIntakeLeaseAsync(Guid ownerId, bool isMailboxJob) => isMailboxJob
        ? _db.CredentialLeases.AsNoTracking().AnyAsync(r => r.MailboxJobId == ownerId && r.RevokedAt == null)
        : _db.CredentialLeases.AsNoTracking().AnyAsync(r => r.IntakeCycleId == ownerId && r.RevokedAt == null);

    /// <inheritdoc/>
    /// <remarks>Steps: count the tenant's rows that carry a ConnectionTestId, a RelationalJobId or a MailboxJobId and were issued at or after the window start (revoked or not);
    /// intake cycle leases have their own cap (EI-R06).</remarks>
    public async Task<int> CountProbeLeasesAsync(TenantId tenantId, DateTimeOffset windowStart)
    {
        var from = windowStart.UtcDateTime;
        var tenant = tenantId.Value;
        var ownCapJobs = OwnCapJobIds();
        return await _db.CredentialLeases.AsNoTracking()
            .CountAsync(r => r.TenantId == tenant && (r.ConnectionTestId != null || (r.RelationalJobId != null && !ownCapJobs.Contains(r.RelationalJobId.Value)) || r.MailboxJobId != null) && r.IssuedAt >= from)
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    /// <remarks>Steps: count the tenant's lease rows issued at or after the window start (revoked or not) whose RelationalJobId is a job of kind LinkLoginCheck (build-project-connections-b L2).</remarks>
    public async Task<int> CountLinkLoginCheckLeasesAsync(TenantId tenantId, DateTimeOffset windowStart)
    {
        var from = windowStart.UtcDateTime;
        var tenant = tenantId.Value;
        var linkCheckJobs = _db.Database.SqlQuery<Guid>($"SELECT JobId AS Value FROM connectors.RelationalIntrospectionJobs WHERE JobKind = N'LinkLoginCheck'");
        return await _db.CredentialLeases.AsNoTracking()
            .CountAsync(r => r.TenantId == tenant && r.RelationalJobId != null && linkCheckJobs.Contains(r.RelationalJobId.Value) && r.IssuedAt >= from)
            .ConfigureAwait(false);
    }

    /// <summary>The ids of the relational jobs whose leases have their own cap (QueryTest and LinkLoginCheck), so the probe cap does not count them.</summary>
    /// <returns>A composable query over the job ids.</returns>
    private IQueryable<Guid> OwnCapJobIds() =>
        _db.Database.SqlQuery<Guid>($"SELECT JobId AS Value FROM connectors.RelationalIntrospectionJobs WHERE JobKind IN (N'QueryTest', N'LinkLoginCheck')");

    /// <inheritdoc/>
    /// <remarks>Steps: count the tenant's lease rows issued at or after the window start (revoked or not) whose RelationalJobId is a job of kind QueryTest (SE-B03).</remarks>
    public async Task<int> CountQueryTestLeasesAsync(TenantId tenantId, DateTimeOffset windowStart)
    {
        var from = windowStart.UtcDateTime;
        var tenant = tenantId.Value;
        var queryTestJobs = QueryTestJobIds();
        return await _db.CredentialLeases.AsNoTracking()
            .CountAsync(r => r.TenantId == tenant && r.RelationalJobId != null && queryTestJobs.Contains(r.RelationalJobId.Value) && r.IssuedAt >= from)
            .ConfigureAwait(false);
    }

    /// <summary>The ids of the relational jobs of kind QueryTest (read-only; the Broker's context already reads connectors.RelationalIntrospectionJobs for the job reader).</summary>
    /// <returns>A composable query over the job ids.</returns>
    private IQueryable<Guid> QueryTestJobIds() =>
        _db.Database.SqlQuery<Guid>($"SELECT JobId AS Value FROM connectors.RelationalIntrospectionJobs WHERE JobKind = N'QueryTest'");

    /// <inheritdoc/>
    /// <remarks>Steps: count the tenant's rows that carry an IntakeCycleId and were issued at or after the window start (revoked or not).</remarks>
    public Task<int> CountIntakeCycleLeasesAsync(TenantId tenantId, DateTimeOffset windowStart)
    {
        var from = windowStart.UtcDateTime;
        var tenant = tenantId.Value;
        return _db.CredentialLeases.AsNoTracking().CountAsync(r => r.TenantId == tenant && r.IntakeCycleId != null && r.IssuedAt >= from);
    }

    /// <summary>Maps an EF row to the Application record (DATETIME2 values come back Unspecified; they are UTC by construction).</summary>
    /// <param name="row">The row.</param>
    /// <returns>The record.</returns>
    private static LeaseRecord Map(CredentialLeaseRecord row) => new(
        row.LeaseId,
        row.RunId is { } runId ? new RunId(runId) : null,
        new TenantId(row.TenantId),
        new CredentialScope(row.TargetType, row.ScopeName),
        row.BackendLeaseId,
        row.IssuedToClientId,
        new DateTimeOffset(DateTime.SpecifyKind(row.IssuedAt, DateTimeKind.Utc)),
        new DateTimeOffset(DateTime.SpecifyKind(row.ExpiresAt, DateTimeKind.Utc)),
        row.RevokedAt is { } revoked ? new DateTimeOffset(DateTime.SpecifyKind(revoked, DateTimeKind.Utc)) : null,
        row.ConnectionTestId,
        row.ReapAttempts,
        row.RelationalJobId,
        row.IntakeCycleId,
        row.MailboxJobId);
}
