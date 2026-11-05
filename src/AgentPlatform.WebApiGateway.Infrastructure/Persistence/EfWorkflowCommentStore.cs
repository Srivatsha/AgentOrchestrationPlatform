// File: EfWorkflowCommentStore.cs
// EF Core implementation of IWorkflowCommentStore over studio.WorkflowComments. Reads are tenant
// filtered by ApplyTenantFilters. Writes additionally verify the workflow belongs to the caller's tenant,
// because the table's FK only proves the workflow EXISTS - without the explicit check tenant A could
// attach a comment (under A's TenantId) to tenant B's workflow id.
//
// Concurrency / lock order: every multi-row write touches the thread's REPLIES first and then the ROOT,
// and only ever one workflow's rows, so two concurrent deletes of the same thread serialise rather than
// deadlock. Edit/resolve are single-row conditional writes (the author check is part of the WHERE, not a
// read-then-write), and no transaction spans anything but this table.

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IWorkflowCommentStore"/>.</summary>
public sealed class EfWorkflowCommentStore : IWorkflowCommentStore
{
    private const int MaxBodyLength = 4000;
    private const int MaxNodeIdLength = 200;

    private readonly WebApiGatewayDbContext _dbContext;
    private readonly ILogger<EfWorkflowCommentStore> _logger;

    /// <summary>Row shape for the display-name lookup.</summary>
    private sealed class NameRow
    {
        public Guid UserId { get; set; }
        public string DisplayName { get; set; } = "";
    }

    /// <summary>Creates the store.</summary>
    /// <param name="dbContext">The scoped EF Core context.</param>
    /// <param name="logger">Logger (NLog is the host's provider).</param>
    public EfWorkflowCommentStore(WebApiGatewayDbContext dbContext, ILogger<EfWorkflowCommentStore> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkflowCommentDto>> ListAsync(Guid workflowId, Guid tenantId, CancellationToken ct)
    {
        await EnsureWorkflowVisibleAsync(workflowId, tenantId, ct).ConfigureAwait(false);
        var tenant = new TenantId(tenantId);
        var rows = await _dbContext.WorkflowComments.AsNoTracking()
            .Where(c => c.WorkflowId == workflowId && c.TenantId == tenant)
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct).ConfigureAwait(false);
        var names = await LoadNamesAsync(workflowId, tenantId, ct).ConfigureAwait(false);
        return rows.Select(r => ToDto(r, names)).ToList();
    }

    /// <inheritdoc />
    public async Task<WorkflowCommentDto> AddAsync(Guid workflowId, Guid tenantId, Guid userId, string? nodeId, Guid? parentCommentId, string body, CancellationToken ct)
    {
        var trimmed = ValidateBody(body);
        if (nodeId is not null && (string.IsNullOrWhiteSpace(nodeId) || nodeId.Length > MaxNodeIdLength))
        {
            throw new ArgumentException($"Node id must be 1..{MaxNodeIdLength} characters.", nameof(nodeId));
        }

        await EnsureWorkflowVisibleAsync(workflowId, tenantId, ct).ConfigureAwait(false);
        var tenant = new TenantId(tenantId);

        if (parentCommentId is { } parentId)
        {
            var parent = await _dbContext.WorkflowComments.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CommentId == parentId && c.TenantId == tenant && c.WorkflowId == workflowId, ct)
                .ConfigureAwait(false);
            if (parent is null)
            {
                throw new ArgumentException("The comment being replied to does not exist on this workflow.", nameof(parentCommentId));
            }
            if (parent.ParentCommentId is not null)
            {
                throw new ArgumentException("Replies can only target a thread root.", nameof(parentCommentId));
            }
            nodeId = parent.NodeId; // a reply always belongs to its thread's node
        }

        var record = new WorkflowCommentRecord
        {
            CommentId = Guid.NewGuid(), WorkflowId = workflowId, TenantId = tenant, ParentCommentId = parentCommentId,
            NodeId = nodeId, Body = trimmed, AuthorId = userId, CreatedAt = DateTime.UtcNow
        };
        _dbContext.WorkflowComments.Add(record);
        await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
        _logger.LogDebug("Comment {CommentId} added to workflow {WorkflowId} (node {NodeId}, reply {IsReply}).", record.CommentId, workflowId, nodeId, parentCommentId is not null);

        var names = await LoadNamesAsync(workflowId, tenantId, ct).ConfigureAwait(false);
        return ToDto(record, names);
    }

    /// <inheritdoc />
    public async Task<WorkflowCommentDto> EditAsync(Guid commentId, Guid tenantId, Guid userId, string body, CancellationToken ct)
    {
        var trimmed = ValidateBody(body);
        var tenant = new TenantId(tenantId);
        var now = DateTime.UtcNow;

        // Conditional update: the author check lives in the WHERE so there is no read-then-write window.
        var affected = await _dbContext.WorkflowComments
            .Where(c => c.CommentId == commentId && c.TenantId == tenant && c.AuthorId == userId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Body, trimmed).SetProperty(c => c.EditedAt, now), ct)
            .ConfigureAwait(false);
        if (affected == 0)
        {
            await ThrowNotFoundOrForbiddenAsync(commentId, tenant, "edit", ct).ConfigureAwait(false);
        }
        return await LoadOneAsync(commentId, tenant, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid commentId, Guid tenantId, Guid userId, CancellationToken ct)
    {
        var tenant = new TenantId(tenantId);
        await using var tx = await _dbContext.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        // Replies first, then the root (documented lock order). Replies are removed only if the ROOT is
        // the caller's; the root delete below is the authoritative author-only conditional.
        var rootOwned = await _dbContext.WorkflowComments
            .AnyAsync(c => c.CommentId == commentId && c.TenantId == tenant && c.AuthorId == userId, ct).ConfigureAwait(false);
        if (rootOwned)
        {
            await _dbContext.WorkflowComments
                .Where(c => c.ParentCommentId == commentId && c.TenantId == tenant)
                .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        }

        var affected = await _dbContext.WorkflowComments
            .Where(c => c.CommentId == commentId && c.TenantId == tenant && c.AuthorId == userId)
            .ExecuteDeleteAsync(ct).ConfigureAwait(false);
        if (affected == 0)
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            await ThrowNotFoundOrForbiddenAsync(commentId, tenant, "delete", ct).ConfigureAwait(false);
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<WorkflowCommentDto> SetResolvedAsync(Guid commentId, Guid tenantId, Guid userId, bool resolved, CancellationToken ct)
    {
        var tenant = new TenantId(tenantId);
        var existing = await _dbContext.WorkflowComments.AsNoTracking()
            .FirstOrDefaultAsync(c => c.CommentId == commentId && c.TenantId == tenant, ct).ConfigureAwait(false)
            ?? throw new WorkflowCommentNotFoundException(commentId);
        if (existing.ParentCommentId is not null)
        {
            throw new ArgumentException("Only a thread root can be resolved or reopened.", nameof(commentId));
        }

        var now = DateTime.UtcNow;
        Guid? resolver = resolved ? userId : null;
        DateTime? at = resolved ? now : null;
        await _dbContext.WorkflowComments
            .Where(c => c.CommentId == commentId && c.TenantId == tenant)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ResolvedAt, at).SetProperty(c => c.ResolvedBy, resolver), ct)
            .ConfigureAwait(false);
        return await LoadOneAsync(commentId, tenant, ct).ConfigureAwait(false);
    }

    /// <summary>Distinguishes 404 from 403 after a conditional write matched nothing: the row either is not this tenant's or is not this user's.</summary>
    private async Task ThrowNotFoundOrForbiddenAsync(Guid commentId, TenantId tenant, string verb, CancellationToken ct)
    {
        var exists = await _dbContext.WorkflowComments.AsNoTracking()
            .AnyAsync(c => c.CommentId == commentId && c.TenantId == tenant, ct).ConfigureAwait(false);
        if (!exists)
        {
            throw new WorkflowCommentNotFoundException(commentId);
        }
        throw new WorkflowCommentForbiddenException($"Only the author can {verb} this comment.");
    }

    /// <summary>Reloads one comment with its author's name, so a write returns exactly what a later read would.</summary>
    private async Task<WorkflowCommentDto> LoadOneAsync(Guid commentId, TenantId tenant, CancellationToken ct)
    {
        var row = await _dbContext.WorkflowComments.AsNoTracking()
            .FirstOrDefaultAsync(c => c.CommentId == commentId && c.TenantId == tenant, ct).ConfigureAwait(false)
            ?? throw new WorkflowCommentNotFoundException(commentId);
        var names = await LoadNamesAsync(row.WorkflowId, tenant.Value, ct).ConfigureAwait(false);
        return ToDto(row, names);
    }

    /// <summary>Display names for every author/resolver on a workflow's comments, in one query (no N+1).</summary>
    private async Task<Dictionary<Guid, string>> LoadNamesAsync(Guid workflowId, Guid tenantId, CancellationToken ct)
    {
        var rows = await _dbContext.Database.SqlQuery<NameRow>(
            $@"SELECT u.UserId AS UserId, u.DisplayName AS DisplayName FROM tenancy.Users u
               WHERE u.UserId IN (SELECT c.AuthorId FROM studio.WorkflowComments c WHERE c.WorkflowId = {workflowId} AND c.TenantId = {tenantId})")
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.ToDictionary(r => r.UserId, r => r.DisplayName);
    }

    /// <summary>Confirms the workflow is live and in this tenant. Raw SQL because this context does not map the Registry's tables, and a miss looks like not-found so another tenant learns nothing.</summary>
    private async Task EnsureWorkflowVisibleAsync(Guid workflowId, Guid tenantId, CancellationToken ct)
    {
        var owned = await _dbContext.Database
            .SqlQuery<Guid>($"SELECT WorkflowId AS Value FROM registry.WorkflowDefinitions WHERE WorkflowId = {workflowId} AND TenantId = {tenantId} AND DeletedAt IS NULL")
            .ToListAsync(ct).ConfigureAwait(false);
        if (owned.Count == 0)
        {
            throw new StudioWorkflowNotFoundException(workflowId);
        }
    }

    /// <summary>Trims and bounds comment text, on the server because a client limit can be bypassed.</summary>
    private static string ValidateBody(string body)
    {
        var trimmed = (body ?? "").Trim();
        if (trimmed.Length == 0 || trimmed.Length > MaxBodyLength)
        {
            throw new ArgumentException($"Comment text must be 1..{MaxBodyLength} characters.", nameof(body));
        }
        return trimmed;
    }

    /// <summary>Maps a stored comment to its response, resolving the author id to a display name so Studio never shows raw ids.</summary>
    private static WorkflowCommentDto ToDto(WorkflowCommentRecord r, IReadOnlyDictionary<Guid, string> names) =>
        new(r.CommentId, r.WorkflowId, r.ParentCommentId, r.NodeId, r.Body, r.AuthorId,
            names.TryGetValue(r.AuthorId, out var n) ? n : "Unknown member",
            r.CreatedAt, r.EditedAt, r.ResolvedAt, r.ResolvedBy);
}
