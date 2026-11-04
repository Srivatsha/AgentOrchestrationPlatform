// File: WorkflowCommentForbiddenException.cs
// Thrown when a non-author tries to edit or delete a comment (author-only rule).

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>The caller is a tenant member but not the comment's author.</summary>
public sealed class WorkflowCommentForbiddenException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What was refused.</param>
    public WorkflowCommentForbiddenException(string message) : base(message) { }
}
