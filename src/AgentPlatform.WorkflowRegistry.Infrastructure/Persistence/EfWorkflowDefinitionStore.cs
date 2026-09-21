// File: EfWorkflowDefinitionStore.cs
// The concrete implementation of IWorkflowDefinitionStore/IWorkflowVersionReader - EF Core is a
// concrete SDK, so per the Project structure convention this concrete class lives in
// Infrastructure/Persistence, implementing the port Application declares, exactly as
// component-technical-specification.md's own "Application/Interfaces: the ports... Infrastructure
// implements them" framing describes for every component's persistence-shaped interfaces.

using Microsoft.EntityFrameworkCore;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Mapping;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IWorkflowDefinitionStore"/>.</summary>
public sealed class EfWorkflowDefinitionStore : IWorkflowDefinitionStore
{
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
    /// 1. Run the server-side structural validator (never trust the client-side validation
    ///    alone) - reject on any blocking issue.
    /// 2. Resolve the owning WorkflowDefinitionRecord through the tenant-filtered
    ///    WorkflowDefinitions DbSet first (see WorkflowRegistryDbContext.cs's file header on why
    ///    this order matters for tenant isolation) - a miss here means either the workflow truly
    ///    doesn't exist or belongs to a different tenant, and both cases throw the same
    ///    WorkflowNotFoundException.
    /// 3. Compute a content hash of the graph document; if it matches the current draft's hash,
    ///    no-op and return the existing version.
    /// 4. Otherwise insert a new WorkflowVersions row with Status = Draft, at VersionNumber one
    ///    past the highest existing version number for this workflow.
    /// 5. Return the new (or, on the no-op path, pre-existing) version identifier.
    /// </remarks>
    public async Task<WorkflowVersionId> SaveDraftAsync(WorkflowId workflowId, WorkflowGraphDocument graph, UserId author)
    {
        _validator.Validate(graph);

        var definitionExists = await _db.WorkflowDefinitions
            .AnyAsync(d => d.WorkflowId == workflowId.Value)
            .ConfigureAwait(false);
        if (!definitionExists)
        {
            throw new WorkflowNotFoundException(workflowId);
        }

        var graphJson = GraphDocumentJsonMapper.ToJson(graph);
        var candidateHash = ContentHash.Compute(graphJson);

        var currentDraft = await _db.WorkflowVersions
            .Where(v => v.WorkflowId == workflowId.Value && v.Status == "Draft")
            .OrderByDescending(v => v.VersionNumber)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        if (currentDraft is not null && candidateHash.Equals(new ContentHash(currentDraft.ContentHash)))
        {
            return new WorkflowVersionId(currentDraft.WorkflowVersionId);
        }

        var highestVersionNumber = await _db.WorkflowVersions
            .Where(v => v.WorkflowId == workflowId.Value)
            .Select(v => (int?)v.VersionNumber)
            .MaxAsync()
            .ConfigureAwait(false) ?? 0;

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
        await _db.SaveChangesAsync().ConfigureAwait(false);

        return new WorkflowVersionId(newVersion.WorkflowVersionId);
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
        var definitionExists = await _db.WorkflowDefinitions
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
}
