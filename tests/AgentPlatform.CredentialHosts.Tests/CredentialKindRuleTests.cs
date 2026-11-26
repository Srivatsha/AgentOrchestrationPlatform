// File: CredentialKindRuleTests.cs
// build-project-connections D5: the pure kind rule (CredentialKindRule) that decides which Credential assets a connection accepts as a project link's login. Proven here for every cell
// of the brief's table: the target type must match; Relational, Browser and Mailbox over IMAP accept UsernamePassword or NULL; Mailbox over Graph (Microsoft 365) accepts ONLY
// Microsoft365App and never a plain password or NULL; HttpApi accepts anything except Microsoft365App; an unknown kind text is never accepted; plus the display labels and the implied
// target types. No database, no I/O.

using AgentPlatform.CredentialHosts.Domain;
using Xunit;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>Tests of <see cref="CredentialKindRule"/>.</summary>
public sealed class CredentialKindRuleTests
{
    /// <summary>The accept table for the three password-capable connection types.</summary>
    [Theory]
    [InlineData("Relational", null, "Relational", "UsernamePassword", true)]
    [InlineData("Relational", null, "Relational", null, true)]
    [InlineData("Relational", null, "Relational", "Microsoft365App", false)]
    [InlineData("Relational", null, "Relational", "ApiCredential", false)]
    [InlineData("Browser", null, "Browser", "UsernamePassword", true)]
    [InlineData("Browser", null, "Browser", null, true)]
    [InlineData("Browser", null, "Browser", "ApiCredential", false)]
    [InlineData("Mailbox", "imap", "Mailbox", "UsernamePassword", true)]
    [InlineData("Mailbox", "imap", "Mailbox", null, true)]
    [InlineData("Mailbox", "imap", "Mailbox", "Microsoft365App", false)]
    public void PasswordTypes_AcceptUsernamePasswordOrNotStated(string connectionTarget, string? protocol, string assetTarget, string? kind, bool expected) =>
        Assert.Equal(expected, CredentialKindRule.Accepts(connectionTarget, protocol, assetTarget, kind));

    /// <summary>Microsoft 365 (mailbox over Graph) accepts only a Microsoft 365 app: never a password login, never an unstated kind, never an API credential.</summary>
    [Theory]
    [InlineData("UsernamePassword", false)]
    [InlineData(null, false)]
    [InlineData("ApiCredential", false)]
    [InlineData("Microsoft365App", true)]
    public void MailboxOverGraph_AcceptsOnlyAMicrosoft365App(string? kind, bool expected)
    {
        Assert.Equal(expected, CredentialKindRule.Accepts("Mailbox", "graph", "Mailbox", kind));
        Assert.Equal(expected, CredentialKindRule.Accepts("Mailbox", "GRAPH", "Mailbox", kind)); // the protocol compares case-insensitively
    }

    /// <summary>HttpApi accepts anything except a Microsoft 365 app, an unstated kind included.</summary>
    [Theory]
    [InlineData("ApiCredential", true)]
    [InlineData("UsernamePassword", true)]
    [InlineData(null, true)]
    [InlineData("Microsoft365App", false)]
    public void HttpApi_AcceptsAnythingExceptMicrosoft365(string? kind, bool expected) =>
        Assert.Equal(expected, CredentialKindRule.Accepts("HttpApi", null, "HttpApi", kind));

    /// <summary>The asset's target type must equal the connection's; a connection with no login takes nothing; an unknown kind text is never accepted.</summary>
    [Theory]
    [InlineData("Relational", null, "Browser", "UsernamePassword")]
    [InlineData("Mailbox", "imap", "Relational", null)]
    [InlineData(null, null, "Relational", null)]
    [InlineData("", null, "Relational", null)]
    [InlineData("Relational", null, null, null)]
    [InlineData("Relational", null, "Relational", "Anything")]
    public void Mismatches_AreRefused(string? connectionTarget, string? protocol, string? assetTarget, string? kind) =>
        Assert.False(CredentialKindRule.Accepts(connectionTarget, protocol, assetTarget, kind));

    /// <summary>Target types compare case-insensitively, as credential pairs do everywhere.</summary>
    [Fact]
    public void TargetTypes_CompareCaseInsensitively() =>
        Assert.True(CredentialKindRule.Accepts("relational", null, "RELATIONAL", null));

    /// <summary>The labels the Console shows and the offered-kind sentence.</summary>
    [Fact]
    public void Labels_AreThePlainWords()
    {
        Assert.Equal("SQL login", CredentialKindRule.KindLabel("Relational", CredentialKindRule.UsernamePassword));
        Assert.Equal("Website login", CredentialKindRule.KindLabel("Browser", CredentialKindRule.UsernamePassword));
        Assert.Equal("Mailbox login", CredentialKindRule.KindLabel("Mailbox", CredentialKindRule.UsernamePassword));
        Assert.Equal("Microsoft 365 app", CredentialKindRule.KindLabel("Mailbox", CredentialKindRule.Microsoft365App));
        Assert.Equal("API credential", CredentialKindRule.KindLabel("HttpApi", CredentialKindRule.ApiCredential));
        Assert.Equal("Credential", CredentialKindRule.KindLabel("Relational", null));
        Assert.Equal("Microsoft 365 app", CredentialKindRule.OfferedLabel("Mailbox", "graph"));
        Assert.Equal("Mailbox login", CredentialKindRule.OfferedLabel("Mailbox", "imap"));
        Assert.Equal("API credential", CredentialKindRule.OfferedLabel("HttpApi", null));
        Assert.Equal("SQL login", CredentialKindRule.OfferedLabel("Relational", null));
    }

    /// <summary>The implied target types and the known-kind check.</summary>
    [Fact]
    public void ImpliedTargetTypes_AndKnownKinds()
    {
        Assert.Equal("HttpApi", CredentialKindRule.ImpliedTargetType("rest-api"));
        Assert.Equal("Relational", CredentialKindRule.ImpliedTargetType("sql-server"));
        Assert.Equal("Browser", CredentialKindRule.ImpliedTargetType("browser"));
        Assert.Equal("Mailbox", CredentialKindRule.ImpliedTargetType("mailbox"));
        Assert.Null(CredentialKindRule.ImpliedTargetType("something-else"));
        Assert.True(CredentialKindRule.IsKnownKind("ApiCredential"));
        Assert.False(CredentialKindRule.IsKnownKind("apicredential"));
        Assert.False(CredentialKindRule.IsKnownKind(null));
    }
}
