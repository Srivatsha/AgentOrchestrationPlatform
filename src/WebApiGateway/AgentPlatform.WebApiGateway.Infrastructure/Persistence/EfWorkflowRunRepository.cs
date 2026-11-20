// File: EfWorkflowRunRepository.cs
// The concrete IWorkflowRunRepository implementation over WebApiGatewayDbContext. This is the one
// class in this component that converts between Domain's WorkflowRun/RunStatus and the real
// Multi-Tenancy library's TenantId on one side, and the EF-mapped WorkflowRunRecord on the other -
// per the Project structure convention, Infrastructure is where that conversion belongs, never
// Domain or Application.

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Entities;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IWorkflowRunRepository"/> over <c>execution.RunHistory</c>.</summary>
public sealed class EfWorkflowRunRepository : IWorkflowRunRepository
{
    /// <summary>The scoped EF Core context to read and write through.</summary>
    private readonly WebApiGatewayDbContext _dbContext;

    /// <summary>Creates the repository over the given context.</summary>
    /// <param name="dbContext">The scoped EF Core context to read and write through.</param>
    public EfWorkflowRunRepository(WebApiGatewayDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Map the Domain WorkflowRun (already in Queued status) and its input payload into a
    ///    WorkflowRunRecord + RunInputRecord pair, attached via the record's own Input navigation
    ///    so both insert in a single SaveChangesAsync call.
    /// 2. Add and save. The DtfInstanceId is set equal to RunId's string form - see RunId.cs's
    ///    file header for why the two are the same value by design.
    /// </remarks>
    public async Task InsertAsync(Domain.Entities.WorkflowRun run, string inputPayloadJson, CancellationToken cancellationToken = default)
    {
        var record = new WorkflowRunRecord
        {
            RunId = run.RunId.Value,
            TenantId = new TenantId(run.TenantId.Value),
            WorkflowVersionId = run.WorkflowVersionId.Value,
            TriggerId = run.TriggerId,
            IntakeMessageId = run.IntakeMessageId,
            RerunOfRunId = run.RerunOfRunId,
            StartedByUserId = run.StartedByUserId,
            Status = run.Status.ToString(),
            DtfInstanceId = run.RunId.ToString(),
            StartedAt = run.StartedAt,
            CompletedAt = run.CompletedAt,
            Input = new RunInputRecord { RunId = run.RunId.Value, InputPayloadJson = inputPayloadJson }
        };

        _dbContext.WorkflowRuns.Add(record);
        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Query WorkflowRuns by RunId - the Multi-Tenancy library's global query filter already
    ///    restricts this to the ambient resolved tenant, but this method ALSO takes an explicit
    ///    tenantId parameter and checks it against the loaded row, as defense in depth: the
    ///    interface's own tenant-scoping guarantee must hold even if a future caller somehow
    ///    resolves this repository outside a request scope where the ambient filter is populated.
    /// 2. Return null (never throw) if no row matches - RunNotFoundException is the caller's
    ///    (IWorkflowRunReader's) responsibility to raise, not this repository's.
    /// </remarks>
    public async Task<Domain.Entities.WorkflowRun?> GetByIdAsync(Domain.ValueObjects.RunId runId, Domain.ValueObjects.TenantId tenantId, CancellationToken cancellationToken = default)
    {
        var record = await _dbContext.WorkflowRuns
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.RunId == runId.Value, cancellationToken)
            .ConfigureAwait(false);

        if (record is null || record.TenantId.Value != tenantId.Value)
        {
            return null;
        }

        return ToDomain(record);
    }

    /// <inheritdoc />
    /// <remarks>
    /// One raw statement batch rather than load, mutate and save, for two reasons. Several readers
    /// can reconcile the same just-finished run at once, and through the change tracker the loser's
    /// failed output insert stayed tracked and was retried by the next save on that request, which
    /// is how a quota check became a 500. Nothing is tracked here, so nothing can linger. And the
    /// first output recorded wins, so the race has no loser: a finished run's output doesn't change.
    /// The batch has its own transaction so a status can't commit without its output. It must not run
    /// inside another transaction: under XACT_ABORT a failure here would roll back the outer one too,
    /// which is why quota reconciling happens before the run-start lock is taken.
    /// The tenant is explicit because raw SQL skips the filter.
    /// A row that no longer exists, or belongs to another tenant, updates nothing and adds no output.
    /// The terminal guard is in the WHERE clause on purpose (build-run-status-sync, S2): the Runner records
    /// final statuses too, and a Gateway read that observed the engine a moment earlier must not write an
    /// older, unfinished status over a final one. A row already final updates nothing and adds no output.
    /// </remarks>
    public async Task UpdateStatusAsync(Domain.Entities.WorkflowRun run, string? outputPayloadJson, CancellationToken cancellationToken = default)
    {
        await _dbContext.Database.ExecuteSqlInterpolatedAsync($@"
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            UPDATE execution.RunHistory
               SET Status = {run.Status.ToString()},
                   StartedAt = COALESCE(StartedAt, {run.StartedAt}),
                   CompletedAt = COALESCE(CompletedAt, {run.CompletedAt})
             WHERE RunId = {run.RunId.Value} AND TenantId = {run.TenantId.Value}
               AND {run.Status.ToString()} IN ('Completed', 'Failed', 'Cancelled')
               AND Status NOT IN ('Completed', 'Failed', 'Cancelled');
            IF @@ROWCOUNT = 1 AND {outputPayloadJson} IS NOT NULL
                INSERT INTO execution.RunOutputs (RunId, OutputPayloadJson)
                SELECT {run.RunId.Value}, {outputPayloadJson}
                 WHERE NOT EXISTS (SELECT 1 FROM execution.RunOutputs WITH (UPDLOCK, HOLDLOCK) WHERE RunId = {run.RunId.Value});
            COMMIT TRANSACTION;", cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Count WorkflowRuns rows for the given tenant whose Status is not one of the three
    ///    terminal codes (Completed/Failed/Cancelled) - the ambient tenant filter already scopes
    ///    this to the caller's own tenant; the explicit tenantId parameter is asserted equal to
    ///    the ambient ITenantContextAccessor.Current by IRunQuotaGuard's own caller
    ///    (WorkflowRunService), so no second filter is needed here.
    /// </remarks>
    public async Task<int> CountActiveRunsAsync(Domain.ValueObjects.TenantId tenantId, CancellationToken cancellationToken = default)
    {
        var tenant = new TenantId(tenantId.Value);
        var terminalCodes = new[] { RunStatus.Completed.ToString(), RunStatus.Failed.ToString(), RunStatus.Cancelled.ToString() };

        return await _dbContext.WorkflowRuns
            .Where(x => x.TenantId == tenant && !terminalCodes.Contains(x.Status))
            .CountAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Domain.ValueObjects.RunId>> ListActiveRunIdsAsync(Domain.ValueObjects.TenantId tenantId, int limit, CancellationToken cancellationToken = default)
    {
        var tenant = new TenantId(tenantId.Value);
        var terminalCodes = new[] { RunStatus.Completed.ToString(), RunStatus.Failed.ToString(), RunStatus.Cancelled.ToString() };

        var ids = await _dbContext.WorkflowRuns
            .AsNoTracking()
            .Where(x => x.TenantId == tenant && !terminalCodes.Contains(x.Status))
            .OrderBy(x => x.StartedAt)
            .Take(limit)
            .Select(x => x.RunId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return ids.Select(id => new Domain.ValueObjects.RunId(id)).ToList();
    }

    /// <inheritdoc />
    /// <remarks>
    /// One conditional UPDATE, so it arbitrates the race with <see cref="TryCancelQueuedAsync"/>: both
    /// are "WHERE Status = 'Queued'", and a cancel request already recorded blocks the claim.
    /// </remarks>
    public async Task<bool> TryClaimForDispatchAsync(Domain.ValueObjects.RunId runId, CancellationToken cancellationToken = default)
    {
        var id = runId.Value;
        var rows = await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $@"UPDATE execution.RunHistory
               SET Status = 'Dispatched', StartedAt = COALESCE(StartedAt, SYSUTCDATETIME())
               WHERE RunId = {id} AND Status = 'Queued'
                 AND NOT EXISTS (SELECT 1 FROM execution.RunCancellationRequests c WHERE c.RunId = {id})",
            cancellationToken).ConfigureAwait(false);
        return rows == 1;
    }

    /// <inheritdoc />
    public async Task<bool> TryCancelQueuedAsync(Domain.ValueObjects.RunId runId, DateTime atUtc, CancellationToken cancellationToken = default)
    {
        var id = runId.Value;
        var rows = await _dbContext.Database.ExecuteSqlInterpolatedAsync(
            $@"UPDATE execution.RunHistory
               SET Status = 'Cancelled', CompletedAt = {atUtc}
               WHERE RunId = {id} AND Status = 'Queued'",
            cancellationToken).ConfigureAwait(false);
        return rows == 1;
    }

    /// <inheritdoc />
    public async Task<bool> RecordCancellationRequestAsync(Domain.ValueObjects.RunId runId, Domain.ValueObjects.UserId requestedBy, string? reason, CancellationToken cancellationToken = default)
    {
        var id = runId.Value;
        var by = requestedBy.Value;
        try
        {
            var rows = await _dbContext.Database.ExecuteSqlInterpolatedAsync(
                $@"INSERT INTO execution.RunCancellationRequests (RunId, RequestedBy, Reason)
                   SELECT {id}, {by}, {reason}
                   WHERE NOT EXISTS (SELECT 1 FROM execution.RunCancellationRequests c WHERE c.RunId = {id})",
                cancellationToken).ConfigureAwait(false);
            return rows == 1;
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2627 or 2601 })
        {
            // Two requests raced past the NOT EXISTS check; the primary key made the second a no-op.
            return false;
        }
        catch (SqlException ex) when (ex.Number is 2627 or 2601)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<bool> IsCancellationRequestedAsync(Domain.ValueObjects.RunId runId, CancellationToken cancellationToken = default)
    {
        var id = runId.Value;
        var rows = await _dbContext.Database
            .SqlQuery<int>($"SELECT 1 AS Value FROM execution.RunCancellationRequests WHERE RunId = {id}")
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Count > 0;
    }

    /// <inheritdoc />
    public async Task<string?> GetInputPayloadAsync(Domain.ValueObjects.RunId runId, Domain.ValueObjects.TenantId tenantId, CancellationToken cancellationToken = default)
    {
        var tenant = new TenantId(tenantId.Value);
        return await _dbContext.WorkflowRuns
            .AsNoTracking()
            .Where(x => x.RunId == runId.Value && x.TenantId == tenant)
            .Select(x => x.Input == null ? null : x.Input.InputPayloadJson)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private static Domain.Entities.WorkflowRun ToDomain(WorkflowRunRecord record) => new(
        new Domain.ValueObjects.RunId(record.RunId),
        new Domain.ValueObjects.TenantId(record.TenantId.Value),
        new Domain.ValueObjects.WorkflowVersionId(record.WorkflowVersionId),
        record.TriggerId,
        Enum.Parse<RunStatus>(record.Status),
        record.StartedAt,
        record.CompletedAt,
        record.RerunOfRunId,
        record.StartedByUserId);
}
