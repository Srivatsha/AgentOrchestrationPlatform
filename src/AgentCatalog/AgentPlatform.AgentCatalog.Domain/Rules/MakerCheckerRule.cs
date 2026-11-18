// File: MakerCheckerRule.cs
// Spec section 21 Decisions, "Maker-checker": an agent version with any Write tool or any credential
// scope cannot be published by its author. Read-only, no-credential versions may be self-published.
// "Author" is the LAST user to save the draft's content (the store sets AuthoredBy on every save), so
// a checker who edits a draft becomes its author and cannot publish it. The same rule is repeated as a
// trigger in SQL.
// Tool maker-checker (build-agent-catalog-hardening): the author of a tool version that writes or has a
// credential scope cannot publish it, and the publisher of an agent version cannot be the author of any
// pinned tool version that writes or has a credential scope.

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>The pure maker-checker decision.</summary>
public static class MakerCheckerRule
{
    /// <summary>True when a tool, by its side effect and credential scope, needs an independent checker.</summary>
    /// <param name="writes">The tool writes.</param>
    /// <param name="credentialScopeName">The tool's credential scope, or null.</param>
    /// <returns>True when the tool forces maker-checker.</returns>
    public static bool ToolRequiresChecker(bool writes, string? credentialScopeName) =>
        writes || !string.IsNullOrWhiteSpace(credentialScopeName);

    /// <summary>True when publishing is refused because the publisher is the author and a tool needs a checker.</summary>
    /// <param name="publisherId">The caller publishing.</param>
    /// <param name="authorId">The draft's author (last saver).</param>
    /// <param name="anyToolRequiresChecker">Whether any pinned tool version forces maker-checker.</param>
    /// <returns>True when the publish must be refused.</returns>
    public static bool IsViolation(Guid publisherId, Guid authorId, bool anyToolRequiresChecker) =>
        anyToolRequiresChecker && publisherId == authorId;

    /// <summary>True when a tool version's own publish is refused: the publisher authored it and it needs a checker.</summary>
    /// <param name="publisherId">The caller publishing the tool version.</param>
    /// <param name="authorId">The tool version's author (last saver).</param>
    /// <param name="writes">The tool version writes.</param>
    /// <param name="credentialScopeName">The tool version's credential scope, or null.</param>
    /// <returns>True when the tool publish must be refused.</returns>
    public static bool IsToolPublishViolation(Guid publisherId, Guid authorId, bool writes, string? credentialScopeName) =>
        ToolRequiresChecker(writes, credentialScopeName) && publisherId == authorId;

    /// <summary>True when an agent publish is refused because the publisher authored a pinned tool version that needs a checker.</summary>
    /// <param name="publisherId">The caller publishing the agent version.</param>
    /// <param name="toolAuthorId">A pinned tool version's author.</param>
    /// <param name="writes">That tool version writes.</param>
    /// <param name="credentialScopeName">That tool version's credential scope, or null.</param>
    /// <returns>True when the agent publish must be refused.</returns>
    public static bool IsPublisherAuthoredToolViolation(Guid publisherId, Guid toolAuthorId, bool writes, string? credentialScopeName) =>
        ToolRequiresChecker(writes, credentialScopeName) && publisherId == toolAuthorId;
}
