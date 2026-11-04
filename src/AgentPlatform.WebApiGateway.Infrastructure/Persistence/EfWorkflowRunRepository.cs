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
            RerunOfRunId = run.RerunOfRunId,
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
    /// Steps:
    /// 1. Load the tracked WorkflowRunRecord by RunId (tenant-filtered via the ambient accessor,
    ///    same as GetByIdAsync).
    /// 2. Update its Status/StartedAt/CompletedAt from the reconciled Domain entity.
    /// 3. If an output payload was supplied, upsert the RunOutputRecord child row.
    /// 4. Save - a single UPDATE (plus, on first completion, one INSERT for RunOutputs).
    /// </remarks>
    public async Task UpdateStatusAsync(Domain.Entities.WorkflowRun run, string? outputPayloadJson, CancellationToken cancellationToken = default)
    {
        var record = await _dbContext.WorkflowRuns
            .Include(x => x.Output)
            .FirstOrDefaultAsync(x => x.RunId == run.RunId.Value, cancellationToken)
            .ConfigureAwait(false);

        if (record is null)
        {
            // The row was deleted or never existed by the time reconciliation tried to persist -
            // nothing to update. This is a best-effort write (see IWorkflowRunReader.GetAsync's
            // own Steps text: "not required for this read to succeed if it fails"), so this is
            // logged upstream, never thrown from here.
            return;
        }

        record.Status = run.Status.ToString();
        record.StartedAt = run.StartedAt;
        record.CompletedAt = run.CompletedAt;

        if (outputPayloadJson is not null)
        {
            if (record.Output is null)
            {
                record.Output = new RunOutputRecord { RunId = run.RunId.Value, OutputPayloadJson = outputPayloadJson };
            }
            else
            {
                record.Output.OutputPayloadJson = outputPayloadJson;
            }
        }

        await _dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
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
    public async Task<IReadOnlyList<Domain.ValueObjects.RunId>> ListActiveRunIdsAsync(Domain.ValueObjects.TenantId tenantId, CancellationToken cancellationToken = default)
    {
        var tenant = new TenantId(tenantId.Value);
        var terminalCodes = new[] { RunStatus.Completed.ToString(), RunStatus.Failed.ToString(), RunStatus.Cancelled.ToString() };

        var ids = await _dbContext.WorkflowRuns
            .AsNoTracking()
            .Where(x => x.TenantId == tenant && !terminalCodes.Contains(x.Status))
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
        record.RerunOfRunId);
}
