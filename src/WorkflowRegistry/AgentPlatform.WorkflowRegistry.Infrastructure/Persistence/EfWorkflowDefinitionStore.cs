// File: EfWorkflowDefinitionStore.cs
// The concrete implementation of IWorkflowDefinitionStore/IWorkflowVersionReader - EF Core is a
// concrete SDK, so per the Project structure convention this concrete class lives in
// Infrastructure/Persistence, implementing the port Application declares, exactly as
// component-technical-specification.md's own "Application/Interfaces: the ports... Infrastructure
// implements them" framing describes for every component's persistence-shaped interfaces.

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Mapping;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IWorkflowDefinitionStore"/>.</summary>
public sealed class EfWorkflowDefinitionStore : IWorkflowDefinitionStore
{
    /// <summary>SQL Server error numbers for a UNIQUE index/constraint violation - matching
    /// build-projects-service's EfProjectStore.cs precedent for the identical translation.</summary>
    private static readonly int[] UniqueConstraintViolationErrorNumbers = { 2627, 2601 };

    private readonly WorkflowRegistryDbContext _db;
    private readonly IGraphStructuralValidator _validator;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Creates the store.
    /// </summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    /// <param name="validator">The server-side structural validator - always run, regardless of
    /// what client-side validation the caller may already have done.</param>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    public EfWorkflowDefinitionStore(WorkflowRegistryDbContext db, IGraphStructuralValidator validator, TimeProvider timeProvider)
    {
        _db = db;
        _validator = validator;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the ambient tenant from the DbContext's own IHasTenantContextAccessor -
    ///    identical source the global query filter itself resolves from, so a newly inserted row
    ///    is immediately visible to this same tenant's subsequent reads.
    /// 2. Insert, letting the real per-project unique indexes (UQ_WorkflowDefinitions_ProjectName / _NoProjectName, 0046) be the actual
    ///    backstop for name collisions (never a check-then-insert race) - matching
    ///    EfProjectStore.InsertAsync's identical precedent.
    /// </remarks>
    public async Task<WorkflowId> CreateAsync(string name, string? description, Guid? projectId, UserId createdBy)
    {
        var tenantId = _db.TenantContextAccessor.Current.Value;
        var newWorkflowId = WorkflowId.New();

        _db.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = newWorkflowId.Value,
            TenantId = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(tenantId),
            Name = name,
            Description = description,
            ProjectId = projectId,
            CreatedBy = createdBy.Value,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime,
        });

        try
        {
            await _db.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: var number } && UniqueConstraintViolationErrorNumbers.Contains(number))
        {
            throw new WorkflowNameAlreadyExistsException(tenantId, name);
        }

        return newWorkflowId;
    }

    /// <inheritdoc />
    /// <remarks>Reads through the tenant-filtered WorkflowDefinitions DbSet, optionally narrowed
    /// to one project - the same tenant isolation every other read in this store relies on.</remarks>
    public async Task<IReadOnlyList<WorkflowSummary>> ListAsync(Guid? projectId, IReadOnlyCollection<Guid>? accessibleProjectIds = null)
    {
        var query = _db.ActiveWorkflowDefinitions.AsNoTracking();
        if (accessibleProjectIds is not null)
        {
            var accessible = accessibleProjectIds.ToList();
            query = query.Where(d => d.ProjectId == null || accessible.Contains(d.ProjectId.Value));
        }

        if (projectId.HasValue)
        {
            query = query.Where(d => d.ProjectId == projectId.Value);
        }

        var records = await query
            .OrderByDescending(d => d.CreatedAt)
            .ToListAsync()
            .ConfigureAwait(false);

        return records
            .Select(d => new WorkflowSummary(d.WorkflowId, d.Name, d.Description, d.ProjectId, d.CreatedAt))
            .ToList();
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Run the server-side structural validator (never trust the client-side validation
    ///    alone) - reject on any blocking issue.
    /// 2. Resolve the owning WorkflowDefinitionRecord through the tenant-filtered
    ///    WorkflowDefinitions DbSet first (see WorkflowRegistryDbContext.cs's file header on why
    ///    this order matters for tenant isolation) - a miss here means either the workflow truly
    ///    doesn't exist or belongs to a different tenant, and both cases throw the same
    ///    WorkflowNotFoundException.
    /// 3. Compute a content hash of the graph document; if it matches the newest version's hash,
    ///    no-op and return the existing version.
    /// 3b. If expectedBaseVersionId was supplied and the newest version is a different one, throw
    ///    WorkflowVersionConflictException (also when a racing save wins the unique version number).
    /// 4. Otherwise insert a new WorkflowVersions row with Status = Draft, at VersionNumber one
    ///    past the highest existing version number for this workflow.
    /// 5. Return the new (or, on the no-op path, pre-existing) version identifier.
    /// </remarks>
    public async Task<WorkflowVersionId> SaveDraftAsync(WorkflowId workflowId, WorkflowGraphDocument graph, UserId author, WorkflowVersionId? expectedBaseVersionId = null)
    {
        _validator.Validate(graph);

        var definitionExists = await _db.ActiveWorkflowDefinitions
            .AnyAsync(d => d.WorkflowId == workflowId.Value)
            .ConfigureAwait(false);
        if (!definitionExists)
        {
            throw new WorkflowNotFoundException(workflowId);
        }

        var graphJson = GraphDocumentJsonMapper.ToJson(graph);
        var candidateHash = ContentHash.Compute(graphJson);

        // The head is the newest version of ANY status. Comparing against only the newest Draft
        // (the original behaviour) breaks once the newest version has been promoted: the
        // "unchanged" check would then look at an older draft, and the id handed back as the
        // caller's concurrency base would not be the real head.
        var head = await _db.WorkflowVersions
            .AsNoTracking()
            .Where(v => v.WorkflowId == workflowId.Value)
            .OrderByDescending(v => v.VersionNumber)
            .Select(v => new { v.WorkflowVersionId, v.VersionNumber, v.ContentHash })
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        // Identical content is a no-op even when the base is stale: nothing would be lost.
        if (head is not null && candidateHash.Equals(new ContentHash(head.ContentHash)))
        {
            return new WorkflowVersionId(head.WorkflowVersionId);
        }

        if (expectedBaseVersionId is { } expectedBase && head is not null && head.WorkflowVersionId != expectedBase.Value)
        {
            throw new WorkflowVersionConflictException(workflowId, head.WorkflowVersionId, head.VersionNumber);
        }

        var highestVersionNumber = head?.VersionNumber ?? 0;

        var newVersion = new WorkflowVersionRecord
        {
            WorkflowVersionId = Guid.NewGuid(),
            WorkflowId = workflowId.Value,
            VersionNumber = highestVersionNumber + 1,
            GraphDocument = graphJson,
            ContentHash = candidateHash.Bytes.ToArray(),
            Status = WorkflowVersionStatus.Draft.ToCode(),
            AuthorId = author.Value,
            CreatedAt = _timeProvider.GetUtcNow().UtcDateTime
        };

        _db.WorkflowVersions.Add(newVersion);
        try
        {
            await _db.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (expectedBaseVersionId is not null
            && ex.InnerException is SqlException { Number: var number }
            && UniqueConstraintViolationErrorNumbers.Contains(number))
        {
            // Two saves raced past the check above with the same base; UQ_WorkflowVersions_WorkflowNumber
            // let exactly one win. The loser is a conflict, not a server error.
            _db.Entry(newVersion).State = EntityState.Detached;
            var winner = await _db.WorkflowVersions
                .AsNoTracking()
                .Where(v => v.WorkflowId == workflowId.Value)
                .OrderByDescending(v => v.VersionNumber)
                .Select(v => new { v.WorkflowVersionId, v.VersionNumber })
                .FirstAsync()
                .ConfigureAwait(false);
            throw new WorkflowVersionConflictException(workflowId, winner.WorkflowVersionId, winner.VersionNumber);
        }

        return new WorkflowVersionId(newVersion.WorkflowVersionId);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the owning WorkflowDefinitionRecord through the tenant-filtered
    ///    WorkflowDefinitions DbSet first, exactly as SaveDraftAsync does.
    /// 2. Read the highest-VersionNumber row whose Status is still 'Draft' - a null result means
    ///    this workflow has never had a draft saved (nodes.Add exists with zero WorkflowVersions
    ///    rows right after CreateAsync, or every version has since been promoted past Draft), and
    ///    this method returns null rather than throwing for that ordinary case.
    /// 3. Parse the stored GraphDocument JSON back into a structurally-validated WorkflowGraphDocument.
    /// </remarks>
    public async Task<WorkflowGraphDocument?> GetLatestDraftGraphAsync(WorkflowId workflowId)
    {
        var definitionExists = await _db.ActiveWorkflowDefinitions
            .AnyAsync(d => d.WorkflowId == workflowId.Value)
            .ConfigureAwait(false);
        if (!definitionExists)
        {
            throw new WorkflowNotFoundException(workflowId);
        }

        var currentDraft = await _db.WorkflowVersions
            .Where(v => v.WorkflowId == workflowId.Value && v.Status == "Draft")
            .OrderByDescending(v => v.VersionNumber)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        return currentDraft is null ? null : GraphDocumentJsonMapper.FromJson(currentDraft.GraphDocument);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the owning WorkflowDefinitionRecord through the tenant-filtered
    ///    WorkflowDefinitions DbSet first, exactly as SaveDraftAsync does.
    /// 2. Look up the current WorkflowPromotions pointer for (workflowId, environment); a miss
    ///    means this workflow has never been promoted to this environment.
    /// 3. Load the pointed-to WorkflowVersionRecord and parse its GraphDocument JSON back into a
    ///    structurally-validated WorkflowGraphDocument.
    /// </remarks>
    public async Task<WorkflowGraphDocument> GetPromotedGraphAsync(WorkflowId workflowId, EnvironmentName environment)
    {
        var definitionExists = await _db.ActiveWorkflowDefinitions
            .AnyAsync(d => d.WorkflowId == workflowId.Value)
            .ConfigureAwait(false);
        if (!definitionExists)
        {
            throw new WorkflowNotFoundException(workflowId);
        }

        var promotion = await _db.WorkflowPromotions
            .SingleOrDefaultAsync(p => p.WorkflowId == workflowId.Value && p.Environment == environment.Value)
            .ConfigureAwait(false);
        if (promotion is null)
        {
            throw new PromotedGraphNotFoundException(workflowId, environment);
        }

        var version = await _db.WorkflowVersions
            .SingleAsync(v => v.WorkflowVersionId == promotion.PromotedVersionId)
            .ConfigureAwait(false);

        return GraphDocumentJsonMapper.FromJson(version.GraphDocument);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Resolve the row through the tenant-filtered WorkflowDefinitions DbSet via a tracked
    ///    SingleOrDefaultAsync - a miss means either the workflow genuinely doesn't exist or
    ///    belongs to a different tenant, both throwing the same WorkflowNotFoundException, exactly
    ///    like SaveDraftAsync's own resolution order.
    /// 2. Mutate Name/Description on the tracked entity and SaveChangesAsync - a UNIQUE
    ///    (TenantId, ProjectId, Name) violation (the workflow's own, unchanged project; UpdateAsync never moves a workflow) surfaces as SqlException 2627/2601 and is translated to
    ///    WorkflowNameAlreadyExistsException, exactly like CreateAsync's own identical translation.
    /// </remarks>
    public async Task UpdateAsync(WorkflowId workflowId, string name, string? description)
    {
        var record = await _db.ActiveWorkflowDefinitions
            .SingleOrDefaultAsync(d => d.WorkflowId == workflowId.Value)
            .ConfigureAwait(false);
        if (record is null)
        {
            throw new WorkflowNotFoundException(workflowId);
        }

        var tenantId = record.TenantId.Value;
        record.Name = name;
        record.Description = description;

        try
        {
            await _db.SaveChangesAsync().ConfigureAwait(false);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: var number } && UniqueConstraintViolationErrorNumbers.Contains(number))
        {
            throw new WorkflowNameAlreadyExistsException(tenantId, name);
        }
    }

    /// <inheritdoc />
    /// <remarks>Reads through the tenant-filtered WorkflowDefinitions DbSet - a miss returns null
    /// rather than throwing, since this is a lightweight display-only read, never the resolution
    /// step a write depends on.</remarks>
    public async Task<WorkflowSummary?> GetAsync(WorkflowId workflowId)
    {
        var record = await _db.ActiveWorkflowDefinitions.AsNoTracking()
            .SingleOrDefaultAsync(d => d.WorkflowId == workflowId.Value)
            .ConfigureAwait(false);

        return record is null
            ? null
            : new WorkflowSummary(record.WorkflowId, record.Name, record.Description, record.ProjectId, record.CreatedAt);
    }

    /// <inheritdoc />
    /// <remarks>Resolves the definition first, like every other method here, because triggers and
    /// promotions are only tenant-scoped through it. One SaveChanges makes the three changes atomic.</remarks>
    public async Task DeleteAsync(WorkflowId workflowId, UserId deletedBy)
    {
        var record = await _db.ActiveWorkflowDefinitions
            .SingleOrDefaultAsync(d => d.WorkflowId == workflowId.Value)
            .ConfigureAwait(false);
        if (record is null)
        {
            throw new WorkflowNotFoundException(workflowId);
        }

        record.DeletedAt = _timeProvider.GetUtcNow().UtcDateTime;
        record.DeletedBy = deletedBy.Value;

        var triggers = await _db.Triggers.Where(t => t.WorkflowId == workflowId.Value && t.IsEnabled).ToListAsync().ConfigureAwait(false);
        foreach (var trigger in triggers)
        {
            trigger.IsEnabled = false;
        }

        var promotions = await _db.WorkflowPromotions.Where(p => p.WorkflowId == workflowId.Value).ToListAsync().ConfigureAwait(false);
        _db.WorkflowPromotions.RemoveRange(promotions);

        await _db.SaveChangesAsync().ConfigureAwait(false);
    }
}
