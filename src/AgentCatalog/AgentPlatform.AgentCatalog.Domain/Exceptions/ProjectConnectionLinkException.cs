// File: ProjectConnectionLinkException.cs
// The coded refusal of the project connection link service (build-project-connections A3). Every refusal carries a stable machine-readable code, the HTTP status it maps to and a plain-words
// message for the ProblemDetails detail. The message never holds a username, password, vault path, secret name, key id, scope name or a submitted value: it is fixed text. The Gateway
// controller maps the exception; a 404 (LINK_TARGET_NOT_FOUND for a missing or unreachable connection, project, asset or link) never says which of them was missing.

namespace AgentPlatform.AgentCatalog.Domain.Exceptions;

/// <summary>A refusal of a project connection link operation, with a fixed code, status and plain message.</summary>
public sealed class ProjectConnectionLinkException : Exception
{
    /// <summary>Creates the refusal.</summary>
    /// <param name="code">The fixed code (for example LINK_TARGET_NOT_FOUND, PROJECT_ADMIN_REQUIRED, LINK_EXISTS, CHANGE_PENDING, MAKER_CHECKER, LINK_CHANGED).</param>
    /// <param name="status">The HTTP status the code maps to (400, 403, 404, 409, 429).</param>
    /// <param name="message">A fixed, plain message that is safe to show to the caller.</param>
    public ProjectConnectionLinkException(string code, int status, string message)
        : base(message)
    {
        Code = code;
        Status = status;
    }

    /// <summary>Gets the fixed code.</summary>
    public string Code { get; }

    /// <summary>Gets the HTTP status.</summary>
    public int Status { get; }

    /// <summary>The one 404 of every missing or unreachable connection, project, asset or link.</summary>
    /// <returns>The refusal.</returns>
    public static ProjectConnectionLinkException TargetNotFound() =>
        new("LINK_TARGET_NOT_FOUND", 404, "The connection, project or login was not found.");
}
