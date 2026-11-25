// File: AgentCatalogExceptions.cs
// The catalog's failure vocabulary. The Gateway controllers map each type to one HTTP status:
// NotFound 404 (a missing record and another tenant's record are the SAME exception with the SAME
// message, so a probe learns nothing), Authorization 403, Validation 400, Conflict 409,
// MakerChecker 409 (the same status the Registry uses for its own maker-checker refusal),
// PreconditionRequired 428 (publish without the If-Match token of the version the reviewer saw).
// A stale token is an ordinary Conflict (409).

namespace AgentPlatform.AgentCatalog.Domain.Exceptions;

/// <summary>The record does not exist for the caller's tenant (never distinguishable from "another tenant's").</summary>
public sealed class AgentCatalogNotFoundException : Exception
{
    /// <summary>Creates the exception. The message is deliberately identical for every missing or foreign record.</summary>
    public AgentCatalogNotFoundException() : base("The requested item was not found.") { }
}

/// <summary>The caller lacks a permission the service re-checked.</summary>
public sealed class AgentCatalogAuthorizationException : Exception
{
    /// <summary>The permission code that was missing.</summary>
    public string PermissionCode { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="permissionCode">The missing permission code.</param>
    public AgentCatalogAuthorizationException(string permissionCode)
        : base($"The '{permissionCode}' permission is required.") => PermissionCode = permissionCode;
}

/// <summary>The request content breaks a rule; <see cref="Errors"/> lists every problem found.</summary>
public sealed class AgentCatalogValidationException : Exception
{
    /// <summary>One message per problem, none containing submitted secret values.</summary>
    public IReadOnlyList<string> Errors { get; }

    /// <summary>Creates the exception.</summary>
    /// <param name="errors">The problems found; at least one.</param>
    public AgentCatalogValidationException(IReadOnlyList<string> errors)
        : base(string.Join(" ", errors)) => Errors = errors;

    /// <summary>Creates the exception for a single problem.</summary>
    /// <param name="error">The problem.</param>
    public AgentCatalogValidationException(string error) : this(new[] { error }) { }

    /// <summary>Creates the exception for a single problem that carries a machine-readable code.</summary>
    /// <param name="code">The code, for example OPERATION_NOT_AVAILABLE.</param>
    /// <param name="error">The problem.</param>
    public AgentCatalogValidationException(string code, string error) : this(new[] { error }) => Code = code;

    /// <summary>Creates the exception for a list of coded problems with masked JSON paths (connector manifests, connections; never values).</summary>
    /// <param name="code">The overall code, for example MANIFEST_INVALID.</param>
    /// <param name="details">The problems found; at least one.</param>
    public AgentCatalogValidationException(string code, IReadOnlyList<ValidationDetail> details)
        : this(details.Select(d => $"{d.Code} at {d.Path}: {d.Message}").ToList())
    {
        Code = code;
        Details = details;
    }

    /// <summary>The coded problems with masked paths, or null when the exception carries plain messages only.</summary>
    public IReadOnlyList<ValidationDetail>? Details { get; }

    /// <summary>A machine-readable error code (for example OPERATION_NOT_AVAILABLE), or null for an ordinary validation problem.</summary>
    public string? Code { get; }
}

/// <summary>The request is valid but clashes with the current state (duplicate name, already published, archived).</summary>
public sealed class AgentCatalogConflictException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What clashed.</param>
    public AgentCatalogConflictException(string message) : base(message) { }

    /// <summary>Creates the exception with a stable machine-readable code (the problem body carries it as "code"), e.g. DEFINITION_NOT_OWNED, USE_CONNECTION_APPROVAL, SUBMISSION_STALE.</summary>
    /// <param name="code">The stable code.</param>
    /// <param name="message">What clashed (fixed text, never a submitted value).</param>
    public AgentCatalogConflictException(string code, string message) : base(message) => Code = code;

    /// <summary>The stable code, or null for an ordinary conflict.</summary>
    public string? Code { get; }
}

/// <summary>A tool named in a <see cref="AgentCatalogToolsNotReadyException"/>.</summary>
/// <param name="ToolId">The tool's id.</param>
/// <param name="Name">The tool's name.</param>
public sealed record NotReadyTool(Guid ToolId, string Name);

/// <summary>
/// An agent made from a template cannot be published because the tools the template intended for it would be missing: HTTP 409 with code
/// TOOLS_NOT_PUBLISHED (a tool is still Draft) or TOOLS_NOT_IN_DRAFT (published, but not pinned in the draft). Carries the tools so the Console can link them.
/// </summary>
public sealed class AgentCatalogToolsNotReadyException : Exception
{
    /// <summary>The code for tools whose latest version is not Published.</summary>
    public const string NotPublishedCode = "TOOLS_NOT_PUBLISHED";

    /// <summary>The code for Published tools missing from the draft.</summary>
    public const string NotInDraftCode = "TOOLS_NOT_IN_DRAFT";

    /// <summary>Creates the exception.</summary>
    /// <param name="code">One of the two codes.</param>
    /// <param name="message">Fixed text for the caller.</param>
    /// <param name="tools">The tools at fault (ids and names only).</param>
    public AgentCatalogToolsNotReadyException(string code, string message, IReadOnlyList<NotReadyTool> tools) : base(message)
    {
        Code = code;
        Tools = tools;
    }

    /// <summary>The stable code.</summary>
    public string Code { get; }

    /// <summary>The tools at fault.</summary>
    public IReadOnlyList<NotReadyTool> Tools { get; }
}

/// <summary>The author tried to publish a version that needs an independent checker.</summary>
public sealed class AgentCatalogMakerCheckerException : Exception
{
    /// <summary>Creates the exception for an author publishing an agent version whose tools write or need a credential scope.</summary>
    public AgentCatalogMakerCheckerException()
        : base("The author of this version cannot publish it: it pins a tool that writes or needs a credential scope, so a different person must publish it.") { }

    /// <summary>Creates the exception with a specific reason (a tool version, or a pinned tool the publisher authored).</summary>
    /// <param name="message">Why a different person must publish; contains no request content.</param>
    public AgentCatalogMakerCheckerException(string message) : base(message) { }
}

/// <summary>A publish arrived without the version token (If-Match) that proves which content the reviewer saw.</summary>
public sealed class AgentCatalogPreconditionRequiredException : Exception
{
    /// <summary>Creates the exception.</summary>
    public AgentCatalogPreconditionRequiredException()
        : base("Publishing requires an If-Match header carrying the version's row version, so that exactly the content that was reviewed is published.") { }
}

/// <summary>One coded validation problem: a stable code, a masked JSON path and fixed text. Never a submitted value.</summary>
/// <param name="Code">Stable machine-readable code.</param>
/// <param name="Path">Masked JSON path.</param>
/// <param name="Message">Fixed explanatory text.</param>
public sealed record ValidationDetail(string Code, string Path, string Message);

/// <summary>Maker-checker refusal for connector definitions and connection revisions (build-connector-framework, C4, C18): HTTP 403 with code MAKER_CHECKER.</summary>
public sealed class ConnectorMakerCheckerException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">Why a different person must act; contains no request content.</param>
    public ConnectorMakerCheckerException(string message) : base(message) { }
}

/// <summary>A per-tenant rate limit was hit (test connection, C29): HTTP 429.</summary>
public sealed class ConnectorRateLimitedException : Exception
{
    /// <summary>Creates the exception (the per-tenant limit, no code).</summary>
    public ConnectorRateLimitedException() : base("Too many requests; try again in a minute.") { }

    /// <summary>Creates the exception for a limit that has a stable code (build-connection-wizard W11: the per-user and per-connection test limits, code TEST_RATE_LIMITED).</summary>
    /// <param name="code">The stable code.</param>
    public ConnectorRateLimitedException(string code) : base("Too many tests were requested; try again later.") => Code = code;

    /// <summary>The stable code of the limit that was hit, or null for the per-tenant limit.</summary>
    public string? Code { get; }
}
