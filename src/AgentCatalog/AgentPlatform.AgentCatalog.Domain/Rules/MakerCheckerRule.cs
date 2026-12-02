// File: MakerCheckerRule.cs
// Spec section 21 Decisions, "Maker-checker": an agent version with any Write tool or any credential scope needs a second person to publish; a read-only, no-credential version needs none.
// "Author" is the LAST user to save the draft's content (the store sets AuthoredBy on every save), so a checker who edits a draft becomes its author.
// build-simple-approvals (2026-12-02): this class only decides WHETHER an item needs a second person (a write, or a credential scope). WHO may approve it is the single rule in
// <see cref="ApprovalRule"/> (approver is not the maker, unless the tenant turned "Require a second person" off). The rule that the publisher of an agent must not have authored a pinned tool
// was removed, and so was its SQL trigger.

namespace AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>The pure "does this item need a second person" decision.</summary>
public static class MakerCheckerRule
{
    /// <summary>True when a tool, by its side effect and credential scope, needs an independent checker.</summary>
    /// <param name="writes">The tool writes.</param>
    /// <param name="credentialScopeName">The tool's credential scope, or null.</param>
    /// <returns>True when the tool forces maker-checker.</returns>
    public static bool ToolRequiresChecker(bool writes, string? credentialScopeName) =>
        writes || !string.IsNullOrWhiteSpace(credentialScopeName);
}
