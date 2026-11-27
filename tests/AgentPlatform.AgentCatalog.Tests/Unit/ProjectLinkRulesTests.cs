// File: ProjectLinkRulesTests.cs
// build-project-connections: the pure rules of project connection links (ProjectLinkRules and LinkOperationReader), with no database. Proven here: the data scope words and normalisation, the
// change kind of a change request, the decision comment rule, the operation key normalisation (distinct, bounded, no blank or control characters), the SE-P01 pair provenance table for every
// combination of "connection's own pair", "registered or not", "registered project", "link project" and "asset project", and the manifest operation reader (key, display name, kind label,
// tolerance of a manifest that is not JSON or has no operations), and the sliding-window rate limiter (20 per 10 minutes per user).

using AgentPlatform.AgentCatalog.Application.ProjectLinks;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.CredentialHosts.Domain;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Unit;

/// <summary>Tests of the link rules, the operation reader and the rate limiter.</summary>
public sealed class ProjectLinkRulesTests
{
    private static readonly Guid P1 = Guid.NewGuid();
    private static readonly Guid P2 = Guid.NewGuid();

    /// <summary>The wire words all and selected (any case, trimmed) map to All and Selected; anything else is null.</summary>
    [Theory]
    [InlineData("all", "All")]
    [InlineData(" ALL ", "All")]
    [InlineData("Selected", "Selected")]
    [InlineData("selected", "Selected")]
    [InlineData("everything", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void DataScope_Normalises(string? wire, string? expected) => Assert.Equal(expected, ProjectLinkRules.NormalizeDataScope(wire));

    /// <summary>The change kind: login, data, both, or nothing (NO_CHANGE).</summary>
    [Theory]
    [InlineData(true, false, "ChangeLogin")]
    [InlineData(false, true, "ChangeData")]
    [InlineData(true, true, "ChangeLoginAndData")]
    [InlineData(false, false, null)]
    public void ChangeKind(bool login, bool data, string? expected) => Assert.Equal(expected, ProjectLinkRules.ChangeKindFor(login, data));

    /// <summary>A comment is absent, or at most 1,000 characters without a NUL.</summary>
    [Fact]
    public void Comments()
    {
        Assert.True(ProjectLinkRules.IsValidComment(null));
        Assert.True(ProjectLinkRules.IsValidComment(string.Empty));
        Assert.True(ProjectLinkRules.IsValidComment(new string('x', 1000)));
        Assert.False(ProjectLinkRules.IsValidComment(new string('x', 1001)));
        Assert.False(ProjectLinkRules.IsValidComment("a\0b"));
    }

    /// <summary>Operation keys: duplicates removed in first-seen order, case kept; a blank, over-long or control-character key (or more than 500) refuses the whole list.</summary>
    [Fact]
    public void OperationKeys()
    {
        Assert.Equal(new[] { "b", "a", "B" }, ProjectLinkRules.NormalizeKeys(new[] { "b", "a", "b", "B" }));
        Assert.Empty(ProjectLinkRules.NormalizeKeys(null)!);
        Assert.Null(ProjectLinkRules.NormalizeKeys(new[] { "a", "" }));
        Assert.Null(ProjectLinkRules.NormalizeKeys(new string?[] { "a", null }));
        Assert.Null(ProjectLinkRules.NormalizeKeys(new[] { new string('k', 201) }));
        Assert.NotNull(ProjectLinkRules.NormalizeKeys(new[] { new string('k', 200) }));
        Assert.Null(ProjectLinkRules.NormalizeKeys(new[] { "bad\nkey" }));
        Assert.NotNull(ProjectLinkRules.NormalizeKeys(Enumerable.Range(0, 500).Select(i => "k" + i)));
        Assert.Null(ProjectLinkRules.NormalizeKeys(Enumerable.Range(0, 501).Select(i => "k" + i)));
    }

    /// <summary>SE-P01: the whole provenance table. (a) the connection's own pair always passes; a pair registered for the link's project passes through any asset; a tenant login or an unregistered pair passes only through a shared asset; a pair registered for ANOTHER project (or for a project when the link has none) never passes.</summary>
    [Theory]
    // own pair, registered or not, whoever the asset belongs to
    [InlineData(true, true, 2, 1, 1, true)]
    [InlineData(true, false, 0, 1, 1, true)]
    // (b) registered for the link's project, shared or project asset
    [InlineData(false, true, 1, 1, 0, true)]
    [InlineData(false, true, 1, 1, 1, true)]
    // (c) a tenant login (registered, no project): shared asset only
    [InlineData(false, true, 0, 1, 0, true)]
    [InlineData(false, true, 0, 1, 1, false)]
    // (d) not registered: shared asset only
    [InlineData(false, false, 0, 1, 0, true)]
    [InlineData(false, false, 0, 1, 1, false)]
    // registered for ANOTHER project: never
    [InlineData(false, true, 2, 1, 0, false)]
    [InlineData(false, true, 2, 1, 2, false)]
    [InlineData(false, true, 2, 1, 1, false)]
    // a link with no project (outside a project): a project login never passes, a tenant login or unregistered pair through a shared asset does
    [InlineData(false, true, 1, 0, 0, false)]
    [InlineData(false, true, 0, 0, 0, true)]
    [InlineData(false, false, 0, 0, 0, true)]
    public void PairProvenance(bool own, bool registered, int registeredProject, int linkProject, int assetProject, bool expected)
    {
        Guid? Project(int code) => code switch { 1 => P1, 2 => P2, _ => null };
        // linkProject 0 means "no project"; registeredProject/assetProject 0 mean "none".
        Assert.Equal(expected, LinkPairProvenanceRule.IsAllowed(own, registered, Project(registeredProject), Project(linkProject), Project(assetProject)));
    }

    /// <summary>The operation reader: keys and display names from a manifest, the kind label of each operation, and tolerance of anything that is not an operations manifest.</summary>
    [Fact]
    public void OperationReader()
    {
        var manifest = "{\"operations\":[{\"key\":\"get_orders\",\"displayName\":\"Get orders\",\"http\":{\"method\":\"GET\",\"path\":\"/o\"}},{\"key\":\"orders\",\"kind\":\"readTable\"},{\"key\":\"q1\",\"displayName\":\"Month end\",\"kind\":\"approvedQuery\"},{\"key\":\"x\",\"kind\":\"custom\"},{\"displayName\":\"no key\"},{\"key\":\"\"},7]}";

        var operations = LinkOperationReader.Read(manifest);

        Assert.Equal(new[] { "get_orders", "orders", "q1", "x" }, operations.Select(o => o.Key).ToArray());
        Assert.Equal(new[] { "Get orders", "orders", "Month end", "x" }, operations.Select(o => o.DisplayName).ToArray());
        Assert.Equal(new[] { "Operation (GET)", "Table", "Query", "custom" }, operations.Select(o => o.Kind).ToArray());
        Assert.Empty(LinkOperationReader.Read(null));
        Assert.Empty(LinkOperationReader.Read(string.Empty));
        Assert.Empty(LinkOperationReader.Read("not json"));
        Assert.Empty(LinkOperationReader.Read("{}"));
        Assert.Empty(LinkOperationReader.Read("{\"operations\":\"nope\"}"));
    }

    /// <summary>The limiter allows 20 per window per user, refuses (without counting) the 21st, is per user and forgets old hits.</summary>
    [Fact]
    public void RateLimiter_IsPerUser_AndSliding()
    {
        var clock = new Clock();
        var limiter = new SlidingWindowProjectLinkRateLimiter(clock);
        var user = Guid.NewGuid();
        for (var i = 0; i < 20; i++)
        {
            Assert.True(limiter.TryAcquire(user));
        }

        Assert.False(limiter.TryAcquire(user));
        Assert.False(limiter.TryAcquire(user));
        Assert.True(limiter.TryAcquire(Guid.NewGuid()));
        clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        Assert.True(limiter.TryAcquire(user));
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 26, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
