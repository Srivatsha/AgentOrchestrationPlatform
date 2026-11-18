// File: EfChatSessionStore.cs
// The concrete IChatSessionStore implementation over studio.ChatSessions/ChatMessages/
// ChatSessionShares - see that interface's own file header for the authorization semantics every
// method here enforces. Every write below is a single SaveChangesAsync per call (one short
// transaction, never a multi-step sequence that could partially apply), and no call here ever
// crosses out to the LLM Gateway or any other external service while a DbContext operation is in
// flight - the controller only calls into this store AFTER its own LLM call has already
// completed, per WorkflowStudioChatController.Chat's own updated doc comment.

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IChatSessionStore"/> over <c>studio.ChatSessions</c>/<c>ChatMessages</c>/<c>ChatSessionShares</c>.</summary>
public sealed class EfChatSessionStore : IChatSessionStore
{
    /// <summary>The scoped EF Core context to read and write through.</summary>
    private readonly WebApiGatewayDbContext _dbContext;

    /// <summary>Creates the store over the given context.</summary>
    /// <param name="dbContext">The scoped EF Core context to read and write through.</param>
    public EfChatSessionStore(WebApiGatewayDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <inheritdoc />
    public async Task<Guid> CreateSessionAsync(Guid tenantId, Guid ownerUserId, Guid? projectId, Guid? workflowId, string title, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var record = new ChatSessionRecord
        {
            SessionId = Guid.NewGuid(),
            TenantId = new TenantId(tenantId),
            ProjectId = projectId,
            WorkflowId = workflowId,
            OwnerUserId = ownerUserId,
            Title = title,
            CreatedAt = now,
            UpdatedAt = now,
        };

        _dbContext.ChatSessions.Add(record);
        await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);

        return record.SessionId;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load the session (tenant-filtered by ApplyTenantFilters' global query filter - the
    ///    ambient tenant accessor, not the caller-supplied tenantId parameter, is what the filter
    ///    actually enforces; tenantId here additionally guards against an ambient/caller-supplied
    ///    mismatch). A missing row - whether genuinely absent or hidden by the tenant filter - is
    ///    reported identically as not-found.
    /// 2. Compute the next SequenceNumber as max+1 over this session's own messages, loaded
    ///    without tracking every row (MaxAsync projects server-side) - never a wall-clock-derived
    ///    order.
    /// 3. Insert the message row and bump UpdatedAt, both in the SAME SaveChangesAsync - the
    ///    atomic unit this method promises ("appends... and bumps UpdatedAt").
    /// </remarks>
    public async Task AppendMessageAsync(Guid sessionId, Guid tenantId, string role, string content, CancellationToken ct)
    {
        var session = await _dbContext.ChatSessions
            .FirstOrDefaultAsync(s => s.SessionId == sessionId && s.TenantId == new TenantId(tenantId), ct)
            .ConfigureAwait(false);

        if (session is null)
        {
            throw new ChatSessionNotFoundException(sessionId);
        }

        var nextSequenceNumber = await _dbContext.ChatMessages
            .Where(m => m.SessionId == sessionId)
            .Select(m => (int?)m.SequenceNumber)
            .MaxAsync(ct)
            .ConfigureAwait(false) is { } max ? max + 1 : 1;

        _dbContext.ChatMessages.Add(new ChatMessageRecord
        {
            MessageId = Guid.NewGuid(),
            SessionId = sessionId,
            SequenceNumber = nextSequenceNumber,
            Role = role,
            Content = content,
            CreatedAt = DateTime.UtcNow,
        });

        session.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load the session (tenant-filtered) together with its messages, ordered by
    ///    SequenceNumber, and its shares - a single query, not one query per message (no N+1 here).
    /// 2. If it does not exist for this tenant, return null.
    /// 3. If the caller is neither the owner nor present in Shares, return null too - the same
    ///    result as "doesn't exist," per this interface's own doc comment on hiding existence from
    ///    an unauthorized caller.
    /// </remarks>
    public async Task<ChatSessionDetail?> GetSessionAsync(Guid sessionId, Guid tenantId, Guid callerUserId, CancellationToken ct)
    {
        var session = await _dbContext.ChatSessions
            .Include(s => s.Messages)
            .Include(s => s.Shares)
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.SessionId == sessionId && s.TenantId == new TenantId(tenantId), ct)
            .ConfigureAwait(false);

        if (session is null)
        {
            return null;
        }

        var isOwner = session.OwnerUserId == callerUserId;
        var isSharedWithCaller = session.Shares.Any(sh => sh.SharedWithUserId == callerUserId);
        if (!isOwner && !isSharedWithCaller)
        {
            return null;
        }

        var messages = session.Messages
            .OrderBy(m => m.SequenceNumber)
            .Select(m => new ChatMessageDto(m.Role, m.Content, m.CreatedAt))
            .ToList();

        // Share list is owner-only: a shared-with viewer must not learn who else can see the chat.
        IReadOnlyList<Guid> sharedWith = isOwner ? session.Shares.Select(sh => sh.SharedWithUserId).ToList() : Array.Empty<Guid>();

        return new ChatSessionDetail(session.SessionId, session.Title, session.ProjectId, session.WorkflowId, session.OwnerUserId, isOwner, messages, sharedWith);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Query sessions (tenant-filtered) where the caller is either the owner OR appears in
    ///    Shares - a single query expressing both conditions via OR, not two separate round trips
    ///    unioned in memory.
    /// 2. Optionally narrow to one project.
    /// 3. Order by UpdatedAt descending, projecting straight to ChatSessionSummary server-side -
    ///    never loading full message collections just to list sessions.
    /// </remarks>
    public async Task<IReadOnlyList<ChatSessionSummary>> ListSessionsAsync(Guid tenantId, Guid callerUserId, Guid? projectId, CancellationToken ct, Guid? workflowId = null, IReadOnlyCollection<Guid>? accessibleProjectIds = null)
    {
        var tenant = new TenantId(tenantId);
        var query = _dbContext.ChatSessions
            .Where(s => s.TenantId == tenant && (s.OwnerUserId == callerUserId || s.Shares.Any(sh => sh.SharedWithUserId == callerUserId)));

        // Project membership (build-admin-users): null means unrestricted (tenant Admin); otherwise sessions of the
        // caller's projects, or with no project, are listed. Filtered in the query itself.
        if (accessibleProjectIds is not null)
        {
            var accessible = accessibleProjectIds.ToList();
            query = query.Where(s => s.ProjectId == null || accessible.Contains(s.ProjectId.Value));
        }

        if (projectId.HasValue)
        {
            query = query.Where(s => s.ProjectId == projectId.Value);
        }

        if (workflowId.HasValue)
        {
            query = query.Where(s => s.WorkflowId == workflowId.Value);
        }

        return await query
            .OrderByDescending(s => s.UpdatedAt)
            .Select(s => new ChatSessionSummary(s.SessionId, s.Title, s.ProjectId, s.WorkflowId, s.UpdatedAt, s.OwnerUserId == callerUserId, s.OwnerUserId))
            .ToListAsync(ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<bool> CanAccessSessionAsync(Guid sessionId, Guid tenantId, Guid callerUserId, CancellationToken ct)
    {
        var tenant = new TenantId(tenantId);
        return await _dbContext.ChatSessions
            .AnyAsync(s => s.SessionId == sessionId && s.TenantId == tenant
                && (s.OwnerUserId == callerUserId || s.Shares.Any(sh => sh.SharedWithUserId == callerUserId)), ct)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load the session (tenant-filtered). Not found => ChatSessionNotFoundException.
    /// 2. Not owned by ownerUserId => ChatSessionShareNotAuthorizedException - the real
    ///    authorization check, evaluated against the row actually read, never trusted from the
    ///    caller's own claim alone.
    /// 3. Upsert the share row: if shareWithUserId is already shared, this is a harmless no-op
    ///    (re-sharing with the same person must not throw a duplicate-key error).
    /// </remarks>
    public async Task ShareSessionAsync(Guid sessionId, Guid tenantId, Guid ownerUserId, Guid shareWithUserId, CancellationToken ct)
    {
        var session = await _dbContext.ChatSessions
            .Include(s => s.Shares)
            .FirstOrDefaultAsync(s => s.SessionId == sessionId && s.TenantId == new TenantId(tenantId), ct)
            .ConfigureAwait(false);

        if (session is null)
        {
            throw new ChatSessionNotFoundException(sessionId);
        }

        if (session.OwnerUserId != ownerUserId)
        {
            throw new ChatSessionShareNotAuthorizedException(sessionId, ownerUserId);
        }

        if (!session.Shares.Any(sh => sh.SharedWithUserId == shareWithUserId))
        {
            session.Shares.Add(new ChatSessionShareRecord
            {
                SessionId = sessionId,
                SharedWithUserId = shareWithUserId,
                SharedAt = DateTime.UtcNow,
            });

            await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps: identical shape to ShareSessionAsync, but removes the share row instead of adding
    /// it; removing a share that doesn't exist is a harmless no-op, not an error - revoking
    /// access that was already absent achieves the caller's intent either way.
    /// </remarks>
    public async Task RevokeShareAsync(Guid sessionId, Guid tenantId, Guid ownerUserId, Guid sharedWithUserId, CancellationToken ct)
    {
        var session = await _dbContext.ChatSessions
            .Include(s => s.Shares)
            .FirstOrDefaultAsync(s => s.SessionId == sessionId && s.TenantId == new TenantId(tenantId), ct)
            .ConfigureAwait(false);

        if (session is null)
        {
            throw new ChatSessionNotFoundException(sessionId);
        }

        if (session.OwnerUserId != ownerUserId)
        {
            throw new ChatSessionShareNotAuthorizedException(sessionId, ownerUserId);
        }

        var share = session.Shares.FirstOrDefault(sh => sh.SharedWithUserId == sharedWithUserId);
        if (share is not null)
        {
            session.Shares.Remove(share);
            await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
        }
    }
}
