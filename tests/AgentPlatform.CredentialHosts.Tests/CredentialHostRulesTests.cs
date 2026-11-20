// File: CredentialHostRulesTests.cs
// Controls W2 and W3 (threat model connection-wizard.md 5.1.2 step 6 and 5.2): wildcard semantics (exactly one label, never bare *, never for Relational) and the decision
// table of CredentialHostRules.Decide (every row, binding monotonic, Pending never matches, port exact), plus the parity theory that keeps the Domain's copy of the scope-name
// shape equal to the catalog's CredentialScopeNameRule.

using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>W2 and W3: wildcard matching and the decision table.</summary>
public sealed class CredentialHostRulesTests
{
    private static readonly Guid Tenant = Guid.NewGuid();

    /// <summary>Normalises a list entry (fails the test when it does not normalise).</summary>
    private static CredentialHostPattern Entry(string text, string targetType = "HttpApi", int? port = null) =>
        CredentialHostNormalizer.FromEntry(text, port, targetType).Value ?? throw new InvalidOperationException("entry did not normalise: " + text);

    /// <summary>Normalises a destination URL.</summary>
    private static CredentialHost Host(string url) => CredentialHostNormalizer.FromUrl(new Uri(url)).Value!;

    /// <summary>A bound list of Active entries with fresh ids.</summary>
    private static CredentialHostList List(params string[] entries) =>
        new(entries.Select(e => new CredentialHostEntry(Guid.NewGuid(), Entry(e))).ToList());

    /// <summary>A host question for a tenant, an HttpApi scope, a destination, a revision state and a purpose.</summary>
    private static CredentialHostQuery Query(string url, CredentialRevisionState state = CredentialRevisionState.Active, CredentialHostPurpose purpose = CredentialHostPurpose.RunCall, string scope = "invoke") =>
        new(Tenant, "HttpApi", scope, Host(url), state, purpose);

    /// <summary>W2: "*.example.com" matches exactly one label under the suffix.</summary>
    /// <param name="url">The destination.</param>
    /// <param name="expected">Whether the wildcard matches.</param>
    [Theory]
    [InlineData("https://api.example.com/", true)]
    [InlineData("https://API.Example.COM/", true)]
    [InlineData("https://example.com/", false)]
    [InlineData("https://a.b.example.com/", false)]
    [InlineData("https://evilexample.com/", false)]
    [InlineData("https://api.example.com.evil.net/", false)]
    [InlineData("https://api.example.com:8443/", false)]
    [InlineData("https://203.0.113.5/", false)]
    public void WildcardMatchesExactlyOneLabel(string url, bool expected)
    {
        var pattern = Entry("*.example.com");
        Assert.True(pattern.IsWildcard);
        Assert.Equal(expected, CredentialHostRules.Matches(pattern, Host(url)));
    }

    /// <summary>W2: wildcard-shaped entries that are not "*." plus a two-label suffix are refused, and a Relational wildcard is never allowed.</summary>
    /// <param name="text">The entry text.</param>
    /// <param name="targetType">The target type.</param>
    [Theory]
    [InlineData("*", "HttpApi")]
    [InlineData("*.com", "HttpApi")]
    [InlineData("a.*.com", "HttpApi")]
    [InlineData("*example.com", "HttpApi")]
    [InlineData("**.example.com", "HttpApi")]
    [InlineData("*.*.example.com", "HttpApi")]
    [InlineData("*.10.0.0.1", "HttpApi")]
    [InlineData("*.example.com", "Relational")]
    public void WildcardEntryRefusals(string text, string targetType)
    {
        var result = CredentialHostNormalizer.FromEntry(text, null, targetType);
        Assert.False(result.IsOk);
        Assert.Equal(CredentialHostNormalizer.HostWildcardInvalid, result.ReasonCode);
    }

    /// <summary>W2: an IP literal entry matches only the identical literal; a name never matches an IP entry.</summary>
    [Fact]
    public void IpLiteralMatchesOnlyIdenticalLiteral()
    {
        var pattern = Entry("203.0.113.5");
        Assert.True(CredentialHostRules.Matches(pattern, Host("https://203.0.113.5/")));
        Assert.False(CredentialHostRules.Matches(pattern, Host("https://203.0.113.6/")));
        Assert.False(CredentialHostRules.Matches(Entry("example.com"), Host("https://203.0.113.5/")));
    }

    /// <summary>W3: every row of the decision table of section 5.2, in order.</summary>
    [Fact]
    public void DecisionTable()
    {
        var bound = List("api.example.com");

        // 1. malformed scope or target type
        Assert.Equal(CredentialHostRefusal.ScopeInvalid, CredentialHostRules.Decide(Query("https://api.example.com/", scope: "-bad"), bound).Refusal);
        Assert.Equal(CredentialHostRefusal.ScopeInvalid, CredentialHostRules.Decide(Query("https://api.example.com/", scope: new string('a', 41)), null).Refusal);

        // 2. bound: listed host (exact name and port) allows with the entry id; otherwise HostNotListed (Draft and Active alike, every purpose)
        var allowed = CredentialHostRules.Decide(Query("https://api.example.com/"), bound);
        Assert.Equal(CredentialHostOutcome.Allow, allowed.Outcome);
        Assert.Equal(bound.Entries[0].EntryId, allowed.MatchedEntryId);
        Assert.True(allowed.MayDeliver);
        Assert.Equal(CredentialHostOutcome.Allow, CredentialHostRules.Decide(Query("https://api.example.com/", CredentialRevisionState.Draft), bound).Outcome);
        Assert.Equal(CredentialHostRefusal.HostNotListed, CredentialHostRules.Decide(Query("https://other.example.com/"), bound).Refusal);
        Assert.Equal(CredentialHostRefusal.HostNotListed, CredentialHostRules.Decide(Query("https://api.example.com:8443/"), bound).Refusal);
        Assert.Equal(CredentialHostRefusal.HostNotListed, CredentialHostRules.Decide(Query("https://other.example.com/", CredentialRevisionState.Draft, CredentialHostPurpose.ConnectionTest), bound).Refusal);

        // 3. unbound Draft: never a credential
        var draft = CredentialHostRules.Decide(Query("https://api.example.com/", CredentialRevisionState.Draft), null);
        Assert.Equal(CredentialHostRefusal.NoListDraft, draft.Refusal);
        Assert.False(draft.MayDeliver);
        Assert.Equal("NoListDraft", draft.ReasonCode);

        // 4. unbound Active browser secure text, sample request or test request (new capabilities, WA-F02): refused
        foreach (var refused in new[] { CredentialHostPurpose.BrowserSecureText, CredentialHostPurpose.SampleRequest, CredentialHostPurpose.TestRequest })
        {
            Assert.Equal(CredentialHostRefusal.NoListNotPermitted, CredentialHostRules.Decide(Query("https://api.example.com/", purpose: refused), null).Refusal);
        }

        // 5. unbound Active, any other purpose (reachability probe, introspection, run call): legacy allow, audited as such
        foreach (var purpose in new[] { CredentialHostPurpose.ConnectionTest, CredentialHostPurpose.Introspection, CredentialHostPurpose.RunCall })
        {
            var legacy = CredentialHostRules.Decide(Query("https://api.example.com/", purpose: purpose), null);
            Assert.Equal(CredentialHostOutcome.NoListLegacyAllow, legacy.Outcome);
            Assert.True(legacy.MayDeliver);
            Assert.Equal("NoListLegacyAllow", legacy.HostPolicy);
        }

        Assert.Equal("HostNotListed", CredentialHostRules.Decide(Query("https://x.example.com/"), bound).ReasonCode);
        Assert.Null(allowed.ReasonCode);
    }

    /// <summary>
    /// WA-F02 decision table: for an UNBOUND scope the outcome depends on the revision state and the purpose. A Draft never gets a credential; an Active revision keeps today's
    /// no-list behaviour only for the reachability probe, introspection and a run call; the wizard's test request and sample request, like browser secure text, get none even on an
    /// Active revision (the test then runs unauthenticated).
    /// </summary>
    /// <param name="state">The revision state.</param>
    /// <param name="purpose">The purpose.</param>
    /// <param name="expected">The refusal, or None for the legacy allow.</param>
    [Theory]
    [InlineData(CredentialRevisionState.Draft, CredentialHostPurpose.ConnectionTest, CredentialHostRefusal.NoListDraft)]
    [InlineData(CredentialRevisionState.Draft, CredentialHostPurpose.TestRequest, CredentialHostRefusal.NoListDraft)]
    [InlineData(CredentialRevisionState.Draft, CredentialHostPurpose.SampleRequest, CredentialHostRefusal.NoListDraft)]
    [InlineData(CredentialRevisionState.Active, CredentialHostPurpose.ConnectionTest, CredentialHostRefusal.None)]
    [InlineData(CredentialRevisionState.Active, CredentialHostPurpose.Introspection, CredentialHostRefusal.None)]
    [InlineData(CredentialRevisionState.Active, CredentialHostPurpose.RunCall, CredentialHostRefusal.None)]
    [InlineData(CredentialRevisionState.Active, CredentialHostPurpose.TestRequest, CredentialHostRefusal.NoListNotPermitted)]
    [InlineData(CredentialRevisionState.Active, CredentialHostPurpose.SampleRequest, CredentialHostRefusal.NoListNotPermitted)]
    [InlineData(CredentialRevisionState.Active, CredentialHostPurpose.BrowserSecureText, CredentialHostRefusal.NoListNotPermitted)]
    public void UnboundScope_DecisionByStateAndPurpose(CredentialRevisionState state, CredentialHostPurpose purpose, CredentialHostRefusal expected)
    {
        var decision = CredentialHostRules.Decide(Query("https://api.example.com/", state, purpose), null);

        Assert.Equal(expected, decision.Refusal);
        Assert.Equal(expected == CredentialHostRefusal.None, decision.MayDeliver);
        Assert.Equal(expected == CredentialHostRefusal.None ? CredentialHostOutcome.NoListLegacyAllow : CredentialHostOutcome.Refuse, decision.Outcome);
    }

    /// <summary>
    /// WB-F02: an UNBOUND Relational scope refuses EVERY purpose (test, discover, run call), Draft and Active alike: relational logins are new, so there is no legacy behaviour to keep.
    /// Draft keeps its own reason (NoListDraft); an Active revision is NoListNotPermitted. Both report as NoAllowedHosts to the wizard.
    /// </summary>
    /// <param name="state">The revision state.</param>
    /// <param name="purpose">The purpose.</param>
    /// <param name="expected">The refusal.</param>
    [Theory]
    [InlineData(CredentialRevisionState.Draft, CredentialHostPurpose.ConnectionTest, CredentialHostRefusal.NoListDraft)]
    [InlineData(CredentialRevisionState.Draft, CredentialHostPurpose.Introspection, CredentialHostRefusal.NoListDraft)]
    [InlineData(CredentialRevisionState.Active, CredentialHostPurpose.ConnectionTest, CredentialHostRefusal.NoListNotPermitted)]
    [InlineData(CredentialRevisionState.Active, CredentialHostPurpose.Introspection, CredentialHostRefusal.NoListNotPermitted)]
    [InlineData(CredentialRevisionState.Active, CredentialHostPurpose.RunCall, CredentialHostRefusal.NoListNotPermitted)]
    public void UnboundRelationalScope_RefusesEveryPurpose(CredentialRevisionState state, CredentialHostPurpose purpose, CredentialHostRefusal expected)
    {
        var query = new CredentialHostQuery(Tenant, "Relational", "db-read", CredentialHostNormalizer.FromServer("db1.example.test", 1433).Value!, state, purpose);

        var decision = CredentialHostRules.Decide(query, null);

        Assert.False(decision.MayDeliver);
        Assert.Equal(expected, decision.Refusal);
        Assert.Equal(CredentialHostOutcome.Refuse, decision.Outcome);
    }

    /// <summary>
    /// WS-F01: the Relational rules apply whatever the spelling of the target type, so a caller sending "relational" or "RELATIONAL" cannot reach the HTTP legacy allow.
    /// </summary>
    /// <param name="targetType">The target type spelling.</param>
    [Theory]
    [InlineData("relational")]
    [InlineData("RELATIONAL")]
    [InlineData("rElAtIoNaL")]
    public void UnboundRelationalScope_AnySpelling_IsRefused(string targetType)
    {
        var query = new CredentialHostQuery(Tenant, targetType, "db-read", CredentialHostNormalizer.FromServer("db1.example.test", 1433).Value!, CredentialRevisionState.Active, CredentialHostPurpose.RunCall);

        var decision = CredentialHostRules.Decide(query, null);

        Assert.False(decision.MayDeliver);
        Assert.Equal(CredentialHostRefusal.NoListNotPermitted, decision.Refusal);
    }

    /// <summary>WB-F02: the "no allowed hosts" warning of an unbound Relational scope says nothing can use it (no legacy wording); an HTTP scope keeps its wording; a bound scope has none.</summary>
    [Fact]
    public void UnboundRelationalScope_WarningSaysNothingIsSentWithoutAList()
    {
        var relational = new CredentialScopeView("Relational", "db-read", false, Array.Empty<CredentialHostEntryRecord>(), 0);
        var http = new CredentialScopeView("HttpApi", "invoke", false, Array.Empty<CredentialHostEntryRecord>(), 0);

        Assert.Contains("cannot Test, Discover or run", relational.Warning);
        Assert.DoesNotContain("still receive it", relational.Warning);
        Assert.Contains("Active connections still receive it", http.Warning);
        Assert.Null(new CredentialScopeView("Relational", "db-read", true, Array.Empty<CredentialHostEntryRecord>(), 0).Warning);
    }

    /// <summary>WB-F02: a BOUND Relational scope still decides on the list alone (a listed server is allowed for a Draft test and an Active run call; an unlisted one is not).</summary>
    [Fact]
    public void BoundRelationalScope_DecidesOnTheList()
    {
        var host = CredentialHostNormalizer.FromServer("db1.example.test", 1433).Value!;
        var list = new CredentialHostList(new[] { new CredentialHostEntry(Guid.NewGuid(), Entry("db1.example.test", "Relational", 1433)) });

        Assert.True(CredentialHostRules.Decide(new CredentialHostQuery(Tenant, "Relational", "db-read", host, CredentialRevisionState.Draft, CredentialHostPurpose.ConnectionTest), list).MayDeliver);
        Assert.True(CredentialHostRules.Decide(new CredentialHostQuery(Tenant, "Relational", "db-read", host, CredentialRevisionState.Active, CredentialHostPurpose.RunCall), list).MayDeliver);
        Assert.Equal(CredentialHostRefusal.HostNotListed, CredentialHostRules.Decide(new CredentialHostQuery(Tenant, "Relational", "db-read", CredentialHostNormalizer.FromServer("other.example.test", 1433).Value!, CredentialRevisionState.Active, CredentialHostPurpose.RunCall), list).Refusal);
    }

    /// <summary>WA-F02: once the scope is BOUND the purpose no longer matters: a listed host is allowed for a test request and a sample request, an unlisted one is refused.</summary>
    /// <param name="purpose">The purpose.</param>
    [Theory]
    [InlineData(CredentialHostPurpose.TestRequest)]
    [InlineData(CredentialHostPurpose.SampleRequest)]
    public void BoundScope_DecidesOnTheListAlone_ForTheNewPurposes(CredentialHostPurpose purpose)
    {
        var bound = List("api.example.com");

        Assert.Equal(CredentialHostOutcome.Allow, CredentialHostRules.Decide(Query("https://api.example.com/", CredentialRevisionState.Active, purpose), bound).Outcome);
        Assert.Equal(CredentialHostRefusal.HostNotListed, CredentialHostRules.Decide(Query("https://other.example.com/", CredentialRevisionState.Active, purpose), bound).Refusal);
    }

    /// <summary>W3: a bound scope with no entries refuses every host (removing the last entry never reverts to allow-anywhere).</summary>
    [Fact]
    public void BoundScopeWithNoEntries_RefusesAll()
    {
        var empty = new CredentialHostList(Array.Empty<CredentialHostEntry>());
        foreach (var state in new[] { CredentialRevisionState.Draft, CredentialRevisionState.Active })
        {
            Assert.Equal(CredentialHostRefusal.HostNotListed, CredentialHostRules.Decide(Query("https://api.example.com/", state), empty).Refusal);
        }
    }

    /// <summary>W3: a Pending entry never matches: the real reader returns Active entries only, and a scope with only Pending entries is still UNBOUND.</summary>
    [Fact]
    public async Task PendingEntryNeverMatches()
    {
        var scope = await DbFixture.NewScopeAsync();
        var tenant = await DbFixture.NewTenantAsync();
        var adder = await DbFixture.NewUserAsync();
        var entryId = Guid.NewGuid();
        await DbFixture.ExecAsync(
            "INSERT INTO security.CredentialScopeAllowedHosts (EntryId, TenantId, TargetType, ScopeName, HostPattern, Port, IsWildcard, Status, AddedBy) VALUES (@E, @T, N'HttpApi', @S, N'api.example.com', 443, 0, N'Pending', @A);",
            ("@E", entryId), ("@T", tenant), ("@S", scope), ("@A", adder));

        var policy = new CredentialHostPolicy(new Infrastructure.SqlCredentialHostListReader(() => TestDatabase.ConnectionString(), NullLogger<Infrastructure.SqlCredentialHostListReader>.Instance), NullLogger<CredentialHostPolicy>.Instance);
        var query = new CredentialHostQuery(tenant, "HttpApi", scope, Host("https://api.example.com/"), CredentialRevisionState.Active, CredentialHostPurpose.RunCall);
        var decision = await policy.EvaluateAsync(query, CancellationToken.None);
        Assert.Equal(CredentialHostOutcome.NoListLegacyAllow, decision.Outcome); // unbound: the Pending entry did not bind the scope and did not match
        Assert.Null(decision.MatchedEntryId);
        Assert.Equal(CredentialScopeBindingState.Unbound, await policy.GetStateAsync(tenant, "HttpApi", scope, CancellationToken.None));
    }

    /// <summary>W3: the Domain's scope-name shape equals CredentialScopeNameRule for every probe string.</summary>
    /// <param name="name">The probe.</param>
    [Theory]
    [InlineData("invoke")]
    [InlineData("payments-read")]
    [InlineData("A")]
    [InlineData("a-b-c")]
    [InlineData("-a")]
    [InlineData("a-")]
    [InlineData("a_b")]
    [InlineData("a b")]
    [InlineData("")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789abcd")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789abcde")]
    [InlineData("K")]
    [InlineData("café")]
    [InlineData("a.b")]
    [InlineData("0")]
    public void ScopeShapeMatchesCredentialScopeNameRule(string name)
    {
        Assert.Equal(CredentialScopeNameRule.IsValid(name), CredentialHostRules.IsValidScopeName(name));
        Assert.Equal(CredentialScopeNameRule.MaxLength, CredentialHostRules.MaxScopeNameLength);
    }
}
