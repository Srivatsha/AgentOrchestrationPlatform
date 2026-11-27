// File: LinkLoginRuleTests.cs
// Unit tests of the pure link-login rule (build-project-connections-b, slice L3): which approvals need read-only evidence, which verdicts block, and the fixed wire words. No database.

using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.RelationalEngine.Domain;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Unit;

/// <summary>Tests of <see cref="LinkLoginRule"/>.</summary>
public sealed class LinkLoginRuleTests
{
    private static readonly ConnectionOperation[] Operations =
    {
        new("read_orders", "Orders", "Table", "Table"),
        new("vendor_by_id", "Vendor", "Query", "Query"),
    };

    /// <summary>Evidence is needed for Relational + pair + (all data, or a Selected list that names a query); never for another engine, a revision with no pair, or tables only.</summary>
    [Theory]
    [InlineData("sql-server", true, "All", "", true)]
    [InlineData("sql-server", true, "Selected", "vendor_by_id", true)]
    [InlineData("sql-server", true, "Selected", "read_orders,vendor_by_id", true)]
    [InlineData("sql-server", true, "Selected", "read_orders", false)]
    [InlineData("sql-server", false, "All", "", false)]
    [InlineData("rest-api", true, "All", "", false)]
    [InlineData("browser", true, "All", "", false)]
    [InlineData("relational", true, "All", "", true)]
    public void RequiresReadOnlyEvidence_FollowsTheScope(string typeKey, bool hasPair, string scope, string keys, bool expected)
    {
        var selected = keys.Length == 0 ? Array.Empty<string>() : keys.Split(',');

        Assert.Equal(expected, LinkLoginRule.RequiresReadOnlyEvidence(typeKey, hasPair, scope, selected, Operations));
    }

    /// <summary>Only ReadOnly lets an approval through.</summary>
    [Theory]
    [InlineData(LoginRightsVerdict.ReadOnly, false)]
    [InlineData(LoginRightsVerdict.CanWrite, true)]
    [InlineData(LoginRightsVerdict.Unchecked, true)]
    [InlineData(LoginRightsVerdict.NoEvidence, true)]
    public void Blocks_EverythingButReadOnly(LoginRightsVerdict verdict, bool expected) => Assert.Equal(expected, LinkLoginRule.Blocks(verdict));

    /// <summary>The wire words and the fixed refusal sentence are stable.</summary>
    [Fact]
    public void WireWords_AndMessage_AreFixed()
    {
        Assert.Equal(new[] { "readOnly", "canWrite", "unchecked", "notChecked" },
            new[] { LoginRightsVerdict.ReadOnly, LoginRightsVerdict.CanWrite, LoginRightsVerdict.Unchecked, LoginRightsVerdict.NoEvidence }.Select(LinkLoginRule.VerdictWord).ToArray());
        Assert.Equal("WRITABLE_LOGIN_NOT_ALLOWED", LinkLoginRule.RefusalCode);
        Assert.Equal("This project's login can change data. Ask your DBA for a read-only login, then check the login again.", LinkLoginRule.RefusalMessage);
        Assert.Equal(LinkLoginRule.RefusalMessage, RelationalErrorCodes.MessageFor(RelationalErrorCodes.WritableLoginNotAllowed));
    }
}
