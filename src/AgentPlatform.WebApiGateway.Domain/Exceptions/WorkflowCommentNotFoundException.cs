// File: WorkflowCommentNotFoundException.cs
// Thrown when a comment is absent or belongs to another tenant (existence-hiding, as elsewhere).

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>The comment is not visible to the calling tenant.</summary>
public sealed class WorkflowCommentNotFoundException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="commentId">The requested comment id.</param>
    public WorkflowCommentNotFoundException(Guid commentId) : base($"Comment '{commentId}' was not found.") { }
}
