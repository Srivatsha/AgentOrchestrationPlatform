// File: ProjectLinkPolicyTests.cs
// Unit tests (fake reader, no database) of the Broker's project link decision (build-project-connections D4, D9): every deny reason and the Allow that carries the frozen pair, the SE-P01 provenance
// cases (a) to (d) with the cross-project refusal, SE-P16 (the connection's own pair wins), SE-P07 (a replaced pair), the NULL-project key and that the policy asks the reader fresh each time.
// The real reader over the real tables is exercised by Integration/BrokerProjectLinkTests.

namespace AgentPlatform.CredentialBroker.Tests;

using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Application.Services;
using AgentPlatform.CredentialBroker.Domain.Enums;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;
using AgentPlatform.CredentialBroker.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

/// <summary>Tests of <see cref="ProjectLinkPolicy"/>.</summary>
public sealed class ProjectLinkPolicyTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Connection = Guid.NewGuid();
    private static readonly Guid ProjectA = Guid.NewGuid();
    private static readonly Guid ProjectB = Guid.NewGuid();
    private static readonly CredentialScope Active = new("Relational", "own-login");

    private static ProjectConnectionLinkFacts Link(string? type = "Relational", string? scope = "login-a", string dataScope = "All", bool assetExists = true, Guid? assetProject = null, params string[] ops) =>
        new(Guid.NewGuid(), Guid.NewGuid(), dataScope, type, scope, assetExists, assetProject, ops);

    private static (ProjectLinkPolicy Policy, FakeProjectConnectionLinkReader Reader) Build(ProjectConnectionLinkFacts? link, Guid? project, LinkPairFacts? pair = null)
    {
        var reader = new FakeProjectConnectionLinkReader();
        if (link is not null)
        {
            reader.Add(Tenant, Connection, project, link);
            if (pair is not null && link.TargetType is not null && link.ScopeName is not null)
            {
                reader.AddPair(Tenant, Connection, link.TargetType, link.ScopeName, pair);
            }
        }

        return (new ProjectLinkPolicy(reader, NullLogger<ProjectLinkPolicy>.Instance), reader);
    }

    /// <summary>No live link: ProjectNotLinked, with no link ids.</summary>
    [Fact]
    public async Task NoLink_IsProjectNotLinked()
    {
        var (policy, _) = Build(null, ProjectA);

        var decision = await policy.DecideAsync(Tenant, Connection, ProjectA, Active, null);

        Assert.Equal(CredentialDenyReason.ProjectNotLinked, decision.Reason);
        Assert.Null(decision.Link.LinkId);
        Assert.Null(decision.Link.IssuedScope);
    }

    /// <summary>The link of another project, or of no project, never serves this one: the key is exact.</summary>
    [Fact]
    public async Task LinkOfAnotherProject_IsNotUsed()
    {
        var (policy, reader) = Build(Link(), ProjectB);

        Assert.Equal(CredentialDenyReason.ProjectNotLinked, (await policy.DecideAsync(Tenant, Connection, ProjectA, Active, null)).Reason);
        Assert.Equal(CredentialDenyReason.ProjectNotLinked, (await policy.DecideAsync(Tenant, Connection, null, Active, null)).Reason);
        Assert.Equal(new Guid?[] { ProjectA, null }, reader.ProjectsAsked);
    }

    /// <summary>A link with no login, or a login of another target type: LinkLoginInvalid.</summary>
    [Fact]
    public async Task LoginMissingOrOfAnotherType_IsLinkLoginInvalid()
    {
        var (noLogin, _) = Build(Link(null, null), ProjectA);
        var (wrongType, _) = Build(Link("Browser", "login-a"), ProjectA);
        var (noAsset, _) = Build(Link(assetExists: false), ProjectA);

        Assert.Equal(CredentialDenyReason.LinkLoginInvalid, (await noLogin.DecideAsync(Tenant, Connection, ProjectA, Active, null)).Reason);
        Assert.Equal(CredentialDenyReason.LinkLoginInvalid, (await wrongType.DecideAsync(Tenant, Connection, ProjectA, Active, null)).Reason);
        Assert.Equal(CredentialDenyReason.LinkLoginInvalid, (await noAsset.DecideAsync(Tenant, Connection, ProjectA, Active, null)).Reason);
    }

    /// <summary>A Selected link: a missing key, an unlisted key and a differently cased key are OperationNotAllowed (the keys are exact); a listed key is allowed; an All link ignores the key.</summary>
    [Fact]
    public async Task SelectedLink_NeedsAListedExactKey()
    {
        var (selected, _) = Build(Link(dataScope: "Selected", ops: new[] { "getInvoice" }), ProjectA);
        var (all, _) = Build(Link(), ProjectA);

        Assert.Equal(CredentialDenyReason.OperationNotAllowed, (await selected.DecideAsync(Tenant, Connection, ProjectA, Active, null)).Reason);
        Assert.Equal(CredentialDenyReason.OperationNotAllowed, (await selected.DecideAsync(Tenant, Connection, ProjectA, Active, "other")).Reason);
        Assert.Equal(CredentialDenyReason.OperationNotAllowed, (await selected.DecideAsync(Tenant, Connection, ProjectA, Active, "GETINVOICE")).Reason);
        Assert.True((await selected.DecideAsync(Tenant, Connection, ProjectA, Active, "getInvoice")).Allowed);
        Assert.True((await all.DecideAsync(Tenant, Connection, ProjectA, Active, null)).Allowed);
    }

    /// <summary>Allow carries the frozen pair and the ids; a link on the connection's own pair issues exactly the requested pair.</summary>
    [Fact]
    public async Task Allow_CarriesTheFrozenPair_AndCarriedOverIssuesTheRequestedOne()
    {
        var own = Link(scope: "own-login");
        var (ownPolicy, _) = Build(own, ProjectA);
        var other = Link(scope: "login-a");
        var (otherPolicy, _) = Build(other, ProjectA, new LinkPairFacts(false, null, false));

        var ownDecision = await ownPolicy.DecideAsync(Tenant, Connection, ProjectA, Active, null);
        var otherDecision = await otherPolicy.DecideAsync(Tenant, Connection, ProjectA, Active, null);

        Assert.True(ownDecision.Allowed);
        Assert.Equal(new CredentialScope("Relational", "own-login"), ownDecision.Link.IssuedScope);
        Assert.True(otherDecision.Allowed);
        Assert.Equal(new CredentialScope("Relational", "login-a"), otherDecision.Link.IssuedScope);
        Assert.Equal(other.LinkId, otherDecision.Link.LinkId);
        Assert.Equal(other.RevisionId, otherDecision.Link.RevisionId);
    }

    /// <summary>SE-P01: (b) registered to the link's project, (c) a tenant login and (d) an unregistered pair pass through a shared asset only; another project's pair is refused whichever asset names it.</summary>
    [Theory]
    [InlineData("link", "project", true)]    // (b) registered to the link's project, project asset
    [InlineData("link", "shared", true)]     // (b) registered to the link's project, shared asset
    [InlineData("tenant", "shared", true)]   // (c) tenant login via a shared asset
    [InlineData("tenant", "project", false)] // (c) tenant login via a project asset: refused
    [InlineData("none", "shared", true)]     // (d) unregistered via a shared asset
    [InlineData("none", "project", false)]   // (d) unregistered via a project asset: refused
    [InlineData("other", "shared", false)]   // another project's login via a shared asset: refused
    [InlineData("other", "project", false)]  // another project's login via a project asset: refused
    public async Task Provenance_Cases(string registeredTo, string asset, bool expectedAllowed)
    {
        Guid? registeredProject = registeredTo switch { "link" => ProjectA, "other" => ProjectB, _ => null };
        var facts = new LinkPairFacts(registeredTo != "none", registeredProject, false);
        var (policy, _) = Build(Link(assetProject: asset == "project" ? ProjectA : null), ProjectA, facts);

        var decision = await policy.DecideAsync(Tenant, Connection, ProjectA, Active, null);

        Assert.Equal(expectedAllowed, decision.Allowed);
        if (!expectedAllowed)
        {
            Assert.Equal(CredentialDenyReason.LinkLoginInvalid, decision.Reason);
        }
    }

    /// <summary>A project login registered to another project is refused for a link with no project too (workflows outside a project).</summary>
    [Fact]
    public async Task ProjectLogin_IsRefused_ForTheNullProjectLink()
    {
        var (policy, _) = Build(Link(), null, new LinkPairFacts(true, ProjectB, false));

        Assert.Equal(CredentialDenyReason.LinkLoginInvalid, (await policy.DecideAsync(Tenant, Connection, null, Active, null)).Reason);
    }

    /// <summary>SE-P07: a pair the connection replaced is LinkLoginInvalid; SE-P16: the connection's own Active pair stays valid whatever the facts say.</summary>
    [Fact]
    public async Task ReplacedPair_IsInvalid_ButTheActivePairWins()
    {
        var (replaced, _) = Build(Link(scope: "login-a"), ProjectA, new LinkPairFacts(false, null, true));
        var (activePair, _) = Build(Link(scope: "OWN-LOGIN"), ProjectA, new LinkPairFacts(true, ProjectB, true));

        Assert.Equal(CredentialDenyReason.LinkLoginInvalid, (await replaced.DecideAsync(Tenant, Connection, ProjectA, Active, null)).Reason);
        Assert.True((await activePair.DecideAsync(Tenant, Connection, ProjectA, Active, null)).Allowed);
    }

    /// <summary>The denial texts are fixed and never name the pair, the link or the project.</summary>
    [Fact]
    public async Task DenialTexts_NameNoPairLinkOrProject()
    {
        var link = Link(scope: "login-secret-name");
        var (policy, _) = Build(link, ProjectA, new LinkPairFacts(true, ProjectB, false));

        var decision = await policy.DecideAsync(Tenant, Connection, ProjectA, Active, null);

        Assert.DoesNotContain("login-secret-name", decision.Text);
        Assert.DoesNotContain(link.LinkId.ToString(), decision.Text);
        Assert.DoesNotContain(ProjectA.ToString(), decision.Text);
    }
}
