// File: AssigneeRuleTests.cs
// Unit tests for AssigneeRule.Parse's two supported forms and its rejection of anything else -
// including the deliberately-unsupported "group:" form (see AssigneeKind.cs's header for why).

namespace AgentPlatform.ApprovalsHitl.Tests.Domain;

using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.Exceptions;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

using Xunit;

/// <summary>Tests for <see cref="AssigneeRule"/> parsing and rendering.</summary>
public sealed class AssigneeRuleTests
{
    /// <summary>A well-formed "user:&lt;guid&gt;" rule parses to a User rule carrying that guid.</summary>
    [Fact]
    public void Parse_UserRule_ParsesToUserKind()
    {
        var userId = Guid.NewGuid();

        var rule = AssigneeRule.Parse($"user:{userId}");

        Assert.Equal(AssigneeKind.User, rule.Kind);
        Assert.Equal(userId.ToString(), rule.Identifier);
    }

    /// <summary>A well-formed "role:&lt;name&gt;" rule parses to a Role rule carrying that name.</summary>
    [Fact]
    public void Parse_RoleRule_ParsesToRoleKind()
    {
        var rule = AssigneeRule.Parse("role:Approver");

        Assert.Equal(AssigneeKind.Role, rule.Kind);
        Assert.Equal("Approver", rule.Identifier);
    }

    /// <summary>A "user:" rule with a non-guid remainder is rejected, not silently treated as a role.</summary>
    [Fact]
    public void Parse_UserRuleWithNonGuidRemainder_Throws()
    {
        Assert.Throws<InvalidAssigneeRuleException>(() => AssigneeRule.Parse("user:not-a-guid"));
    }

    /// <summary>The deliberately-unsupported "group:" form is rejected loudly, never silently resolved to nobody.</summary>
    [Fact]
    public void Parse_GroupRule_Throws()
    {
        Assert.Throws<InvalidAssigneeRuleException>(() => AssigneeRule.Parse("group:on-call"));
    }

    /// <summary>Text with no colon separator at all is rejected.</summary>
    [Fact]
    public void Parse_NoColon_Throws()
    {
        Assert.Throws<InvalidAssigneeRuleException>(() => AssigneeRule.Parse("just-some-text"));
    }

    /// <summary>Round-tripping through ToString/Parse recovers an equal rule.</summary>
    [Fact]
    public void ToString_ThenParse_RoundTrips()
    {
        var original = AssigneeRule.Role("Admin");

        var roundTripped = AssigneeRule.Parse(original.ToString());

        Assert.Equal(original, roundTripped);
    }
}
