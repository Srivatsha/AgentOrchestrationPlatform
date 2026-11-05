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

    /// <summary>Connection string to the same physical database the Workflow Registry's own
    /// DbContext uses - used only by <see cref="ListAsync"/>'s optional project filter, to read
    /// <c>registry.WorkflowVersions</c>/<c>registry.WorkflowDefinitions</c> read-only. Same
    /// established pattern as EfPromotedWorkflowVersionResolver.cs (see that file's own header):
    /// a narrow, single-purpose cross-component read via plain ADO.NET, not a second EF model.</summary>
    private readonly string _registryConnectionString;

    /// <summary>Creates the repository over the given context.</summary>
    /// <param name="dbContext">The scoped EF Core context to read and write through.</param>
    /// <param name="registryConnectionString">Connection string to the same physical database the
    /// Workflow Registry's own <c>WorkflowRegistryDbContext</c> uses - see this type's own field
    /// header for why <see cref="ListAsync"/> needs it.</param>
    public EfWorkflowRunRepository(WebApiGatewayDbContext dbContext, string registryConnectionString)
    {
        _dbContext = dbContext;
        _registryConnectionString = registryConnectionString;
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
    /// </remarks>
    public async Task UpdateStatusAsync(Domain.Entities.WorkflowRun run, string? outputPayloadJson, CancellationToken cancellationToken = default)
    {
        await _dbContext.Database.ExecuteSqlInterpolatedAsync($@"
            SET XACT_ABORT ON;
            BEGIN TRANSACTION;
            UPDATE execution.RunHistory
               SET Status = {run.Status.ToString()}, StartedAt = {run.StartedAt}, CompletedAt = {run.CompletedAt}
             WHERE RunId = {run.RunId.Value} AND TenantId = {run.TenantId.Value};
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
    /// Steps:
    /// 1. Query WorkflowRuns filtered to tenantId (the Multi-Tenancy library's ambient global
    ///    query filter also applies, but the explicit predicate here matches GetByIdAsync's own
    ///    defense-in-depth stance rather than relying solely on ambient state).
    /// 2. Order by StartedAt descending, nulls (not-yet-started runs) sorted first - the most
    ///    immediately relevant rows for an operator scanning the list.
    /// 3. Skip/Take for the simple offset-cursor pagination this list uses.
    /// </remarks>
    public async Task<IReadOnlyList<Domain.Entities.WorkflowRun>> ListAsync(Domain.ValueObjects.TenantId tenantId, int pageSize, int offset, Guid? projectId = null, CancellationToken cancellationToken = default)
    {
        var tenant = new TenantId(tenantId.Value);
        var query = _dbContext.WorkflowRuns.AsNoTracking().Where(x => x.TenantId == tenant);

        if (projectId.HasValue)
        {
            var workflowVersionIds = await ListWorkflowVersionIdsForProjectAsync(projectId.Value, cancellationToken).ConfigureAwait(false);
            query = query.Where(x => workflowVersionIds.Contains(x.WorkflowVersionId));
        }

        var records = await query
            .OrderByDescending(x => x.StartedAt ?? DateTime.MaxValue)
            .ThenByDescending(x => x.RunId)
            .Skip(offset)
            .Take(pageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return records.Select(ToDomain).ToList();
    }

    /// <summary>
    /// Added 2026-10-30 (flat project scoping): a narrow, read-only lookup of every
    /// <c>WorkflowVersionId</c> belonging to workflow definitions under the given project - see
    /// this type's own field header for why this is plain ADO.NET against the Registry's tables
    /// rather than a second EF model. There is no write here and no tenant filter needed beyond
    /// what <see cref="ListAsync"/> already applies to <c>execution.RunHistory</c> itself - a
    /// project id that resolves to another tenant's workflows simply returns zero runs, the same
    /// safe "exists nothing visible" outcome as any other cross-tenant miss in this codebase.
    /// </summary>
    /// <param name="projectId">The project to resolve workflow versions for.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    private async Task<List<Guid>> ListWorkflowVersionIdsForProjectAsync(Guid projectId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_registryConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT wv.WorkflowVersionId FROM registry.WorkflowVersions wv " +
            "JOIN registry.WorkflowDefinitions wd ON wd.WorkflowId = wv.WorkflowId " +
            "WHERE wd.ProjectId = @ProjectId;";
        command.Parameters.AddWithValue("@ProjectId", projectId);

        var ids = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetGuid(0));
        }

        return ids;
    }

    /// <summary>Maps a persisted <see cref="WorkflowRunRecord"/> into its Domain representation.</summary>
    /// <param name="record">The EF-mapped record just read.</param>
    /// <returns>The equivalent <see cref="Domain.Entities.WorkflowRun"/>.</returns>
    private static Domain.Entities.WorkflowRun ToDomain(WorkflowRunRecord record) => new(
        new Domain.ValueObjects.RunId(record.RunId),
        new Domain.ValueObjects.TenantId(record.TenantId.Value),
        new Domain.ValueObjects.WorkflowVersionId(record.WorkflowVersionId),
        record.TriggerId,
        Enum.Parse<RunStatus>(record.Status),
        record.StartedAt,
        record.CompletedAt);
}
