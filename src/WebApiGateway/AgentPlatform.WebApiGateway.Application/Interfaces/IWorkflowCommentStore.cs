// File: IWorkflowCommentStore.cs
// Port for Studio's threaded workflow comments (studio.WorkflowComments, 0026). Kept out of the
// versioned graph document so commenting never mints a workflow version.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>One comment, root or reply.</summary>
/// <param name="CommentId">Identity.</param>
/// <param name="WorkflowId">Owning workflow.</param>
/// <param name="ParentCommentId">Null for a thread root; otherwise the root this replies to.</param>
/// <param name="NodeId">Graph node id the thread is about, or null for the workflow as a whole. Not an FK: it may refer to a node since deleted.</param>
/// <param name="Body">Plain text (the UI renders it as text, never HTML).</param>
/// <param name="AuthorId">Author user id.</param>
/// <param name="AuthorName">Author display name (resolved server-side from the users table).</param>
/// <param name="CreatedAt">UTC.</param>
/// <param name="EditedAt">UTC of the last edit, or null.</param>
/// <param name="ResolvedAt">UTC when the thread was resolved, or null if open (only meaningful on roots).</param>
/// <param name="ResolvedBy">Who resolved it.</param>
public sealed record WorkflowCommentDto(
    Guid CommentId, Guid WorkflowId, Guid? ParentCommentId, string? NodeId, string Body,
    Guid AuthorId, string AuthorName, DateTime CreatedAt, DateTime? EditedAt, DateTime? ResolvedAt, Guid? ResolvedBy);

/// <summary>Reads and writes workflow comments, tenant-scoped. Identity always comes from validated claims, passed in by the controller.</summary>
public interface IWorkflowCommentStore
{
    /// <summary>All comments of a workflow, oldest first.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="tenantId">The calling tenant.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <exception cref="Domain.Exceptions.StudioWorkflowNotFoundException">Workflow not visible to the tenant.</exception>
    Task<IReadOnlyList<WorkflowCommentDto>> ListAsync(Guid workflowId, Guid tenantId, CancellationToken ct);

    /// <summary>Adds a root comment (parent null) or a reply. A reply inherits its parent's NodeId and must target a root of the same workflow.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="tenantId">The calling tenant.</param>
    /// <param name="userId">The author (from claims).</param>
    /// <param name="nodeId">Node the root is about, or null.</param>
    /// <param name="parentCommentId">Root being replied to, or null.</param>
    /// <param name="body">1..4000 characters after trimming.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <exception cref="ArgumentException">Bad body/node id/parent.</exception>
    /// <exception cref="Domain.Exceptions.StudioWorkflowNotFoundException">Workflow not visible to the tenant.</exception>
    Task<WorkflowCommentDto> AddAsync(Guid workflowId, Guid tenantId, Guid userId, string? nodeId, Guid? parentCommentId, string body, CancellationToken ct);

    /// <summary>Edits a comment's body. Author only.</summary>
    /// <param name="commentId">The comment.</param>
    /// <param name="tenantId">The calling tenant.</param>
    /// <param name="userId">The caller (from claims).</param>
    /// <param name="body">New text.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <exception cref="Domain.Exceptions.WorkflowCommentForbiddenException">Caller is not the author.</exception>
    /// <exception cref="Domain.Exceptions.WorkflowCommentNotFoundException">Not visible to the tenant.</exception>
    Task<WorkflowCommentDto> EditAsync(Guid commentId, Guid tenantId, Guid userId, string body, CancellationToken ct);

    /// <summary>Deletes a comment (and, for a root, its replies) in one transaction. Author only.</summary>
    /// <param name="commentId">The comment.</param>
    /// <param name="tenantId">The calling tenant.</param>
    /// <param name="userId">The caller (from claims).</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <exception cref="Domain.Exceptions.WorkflowCommentForbiddenException">Caller is not the author.</exception>
    /// <exception cref="Domain.Exceptions.WorkflowCommentNotFoundException">Not visible to the tenant.</exception>
    Task DeleteAsync(Guid commentId, Guid tenantId, Guid userId, CancellationToken ct);

    /// <summary>Resolves or reopens a thread root. Any tenant member may do this (resolution is a review action, not authorship).</summary>
    /// <param name="commentId">The thread root.</param>
    /// <param name="tenantId">The calling tenant.</param>
    /// <param name="userId">The caller (from claims).</param>
    /// <param name="resolved">True to resolve, false to reopen.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <exception cref="ArgumentException">The comment is a reply.</exception>
    /// <exception cref="Domain.Exceptions.WorkflowCommentNotFoundException">Not visible to the tenant.</exception>
    Task<WorkflowCommentDto> SetResolvedAsync(Guid commentId, Guid tenantId, Guid userId, bool resolved, CancellationToken ct);
}
