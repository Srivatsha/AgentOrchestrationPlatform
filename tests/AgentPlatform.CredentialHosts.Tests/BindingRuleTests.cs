// File: BindingRuleTests.cs
// The pure binding rule (owner decision 2026-11-20; Security Architect decisions D1 and D2) and the fail-closed policy over a fake reader: an Active revision gets the credential for its own
// destination only; a Draft only after submission, only for its own destination, and only at a current approved destination of an ever-approved scope (claims ignored) or, on a
// fresh scope, at the earliest open claim's destination (SE-D09/SE-D10); every refusal has a stable code.
// A read failure is an Unavailable refusal, never an allow. The real SQL implementation is proven in RealBindingPolicyTests.

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>The binding rule and the fail-closed policy.</summary>
public sealed class BindingRuleTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly Guid Revision = Guid.NewGuid();

    private static CredentialHost Host(string name, int port = 443) => CredentialHostNormalizer.FromServer(name, port).Value!;

    private static CredentialHostQuery Query(CredentialHost host, CredentialRevisionState state = CredentialRevisionState.Active, Guid? revision = null, string scope = "orders-read", string type = "HttpApi") =>
        new(Tenant, type, scope, host, state, CredentialHostPurpose.RunCall, revision ?? Revision);

    private static readonly DateTime T0 = new(2026, 11, 25, 8, 0, 0, DateTimeKind.Utc);

    /// <summary>A binding whose scope was ever approved exactly when <paramref name="approved"/> is not empty; no claims.</summary>
    private static RevisionBinding Binding(string status, CredentialHost? destination, bool submitted = false, params CredentialHost?[] approved) =>
        new(status, "HttpApi", "orders-read", destination, submitted ? T0 : null, approved.Length > 0, approved, Array.Empty<ScopeClaim>());

    /// <summary>A submitted Draft on a scope with the given approval facts and claims.</summary>
    private static RevisionBinding Draft(CredentialHost destination, DateTime submittedAt, bool everApproved, CredentialHost?[] approved, params ScopeClaim[] claims) =>
        new("Draft", "HttpApi", "orders-read", destination, submittedAt, everApproved, approved, claims);

    /// <summary>An Active revision delivers to its own destination (name and port) and nowhere else.</summary>
    [Fact]
    public void Active_OwnDestinationOnly()
    {
        var own = Host("api.one.example.com");
        Assert.True(CredentialHostRules.Decide(Query(Host("API.One.Example.com.")), Binding("Active", own)).MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, CredentialHostRules.Decide(Query(Host("api.two.example.com")), Binding("Active", own)).Refusal);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, CredentialHostRules.Decide(Query(Host("api.one.example.com", 8443)), Binding("Active", own)).Refusal);
    }

    /// <summary>A shared scope: each Active revision is delivered only its own destination, whatever the others are.</summary>
    [Fact]
    public void Active_SharedScope_EachGetsOnlyItsOwn()
    {
        var one = Host("one.example.com");
        var two = Host("two.example.com");
        Assert.True(CredentialHostRules.Decide(Query(one), Binding("Active", one, true, two)).MayDeliver);
        Assert.True(CredentialHostRules.Decide(Query(two), Binding("Active", two, true, one)).MayDeliver);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, CredentialHostRules.Decide(Query(two), Binding("Active", one, true, two)).Refusal);
    }

    /// <summary>D1: a Draft before submission is refused NotSubmitted; submitted it is delivered for its own destination.</summary>
    [Fact]
    public void Draft_NeedsSubmission()
    {
        var own = Host("new.example.com");
        Assert.Equal(CredentialHostRefusal.NotSubmitted, CredentialHostRules.Decide(Query(own, CredentialRevisionState.Draft), Binding("Draft", own, false)).Refusal);
        Assert.True(CredentialHostRules.Decide(Query(own, CredentialRevisionState.Draft), Binding("Draft", own, true)).MayDeliver);
    }

    /// <summary>D1: a submitted Draft that names another destination than the Active revision of the same scope is refused ScopeBoundElsewhere; the same destination is delivered.</summary>
    [Fact]
    public void Draft_ScopeBoundElsewhere()
    {
        var active = Host("approved.example.com");
        var changed = Host("changed.example.com");
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, CredentialHostRules.Decide(Query(changed, CredentialRevisionState.Draft), Binding("Draft", changed, true, active)).Refusal);
        Assert.True(CredentialHostRules.Decide(Query(active, CredentialRevisionState.Draft), Binding("Draft", active, true, active)).MayDeliver);
    }

    /// <summary>SE-D01: a Draft is delivered at ANY one of the scope's current approved destinations (one per connection) and refused at a destination that is none of them; an unnormalisable approved destination never matches.</summary>
    [Fact]
    public void Draft_ApprovedDestinations_AreAMembershipTest()
    {
        var one = Host("one.example.com");
        var two = Host("two.example.com");
        var never = Host("never.example.com");
        Assert.True(CredentialHostRules.Decide(Query(two, CredentialRevisionState.Draft), Binding("Draft", two, true, one, two)).MayDeliver);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, CredentialHostRules.Decide(Query(never, CredentialRevisionState.Draft), Binding("Draft", never, true, one, two)).Refusal);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, CredentialHostRules.Decide(Query(never, CredentialRevisionState.Draft), Binding("Draft", never, true, (CredentialHost?)null)).Refusal);
    }

    /// <summary>SE-D09/SE-D10: on an ever-approved scope claims are ignored entirely (a claim at the Draft's destination never makes it deliverable), and with no current approved destination (only Superseded ones) every Draft is refused.</summary>
    [Fact]
    public void Draft_EverApprovedScope_IgnoresClaims()
    {
        var erp = Host("erp.example.com");
        var evil = Host("evil.example.com");
        var claimAtEvil = new ScopeClaim(evil, T0.AddMinutes(-1));
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere,
            CredentialHostRules.Decide(Query(evil, CredentialRevisionState.Draft), Draft(evil, T0, true, new CredentialHost?[] { erp }, claimAtEvil)).Refusal);
        Assert.True(CredentialHostRules.Decide(Query(erp, CredentialRevisionState.Draft), Draft(erp, T0, true, new CredentialHost?[] { erp }, claimAtEvil)).MayDeliver);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere,
            CredentialHostRules.Decide(Query(erp, CredentialRevisionState.Draft), Draft(erp, T0, true, Array.Empty<CredentialHost?>())).Refusal);
    }

    /// <summary>SE-D09 on a fresh scope: only the earliest claim counts; a later claim is delivered only at the earliest claim's destination; a tie at the earliest time with different destinations refuses both; an unnormalisable earliest claim refuses.</summary>
    [Fact]
    public void Draft_FreshScope_EarliestClaimDecides()
    {
        var a = Host("a.example.com");
        var b = Host("b.example.com");
        var none = Array.Empty<CredentialHost?>();
        Assert.True(CredentialHostRules.Decide(Query(a, CredentialRevisionState.Draft), Draft(a, T0, false, none, new ScopeClaim(b, T0.AddMinutes(1)))).MayDeliver);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere,
            CredentialHostRules.Decide(Query(b, CredentialRevisionState.Draft), Draft(b, T0, false, none, new ScopeClaim(a, T0.AddMinutes(-2)), new ScopeClaim(b, T0.AddMinutes(-1)))).Refusal);
        Assert.True(CredentialHostRules.Decide(Query(a, CredentialRevisionState.Draft), Draft(a, T0, false, none, new ScopeClaim(a, T0.AddMinutes(-2)), new ScopeClaim(b, T0.AddMinutes(-1)))).MayDeliver);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, CredentialHostRules.Decide(Query(a, CredentialRevisionState.Draft), Draft(a, T0, false, none, new ScopeClaim(b, T0))).Refusal);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, CredentialHostRules.Decide(Query(a, CredentialRevisionState.Draft), Draft(a, T0, false, none, new ScopeClaim(null, T0.AddMinutes(-1)))).Refusal);
    }

    private static CredentialHostQuery ProbeQuery(CredentialHost host, CredentialHostPurpose purpose) =>
        new(Tenant, "HttpApi", "orders-read", host, CredentialRevisionState.Draft, purpose, Revision);

    /// <summary>Option 2: an unsubmitted Draft at exactly a current approved destination is delivered for every Test and Discover purpose, with the ApprovedDestination audit text; a case or form variant matches through the normaliser.</summary>
    [Theory]
    [InlineData(CredentialHostPurpose.ConnectionTest)]
    [InlineData(CredentialHostPurpose.SampleRequest)]
    [InlineData(CredentialHostPurpose.TestRequest)]
    [InlineData(CredentialHostPurpose.Introspection)]
    public void Draft_Unsubmitted_AtApprovedDestination_ProbePurposes_Allowed(CredentialHostPurpose purpose)
    {
        var approved = Host("erp.example.com", 1433);
        var variant = Host("ERP.Example.com.", 1433);
        var decision = CredentialHostRules.Decide(ProbeQuery(variant, purpose), Binding("Draft", variant, false, approved));

        Assert.True(decision.MayDeliver);
        Assert.Equal("ApprovedDestination", decision.HostPolicy);
        Assert.Null(decision.ReasonCode);
    }

    /// <summary>Option 2 is exact and probe-only: a different port or server, a never-approved scope, a Superseded-only scope, and every non-probe purpose keep the earlier rules.</summary>
    [Fact]
    public void Draft_Unsubmitted_Option2_DoesNotWiden()
    {
        var approved = Host("erp.example.com", 1433);
        var otherPort = Host("erp.example.com", 1434);
        var otherServer = Host("erp2.example.com", 1433);
        Assert.Equal(CredentialHostRefusal.NotSubmitted, CredentialHostRules.Decide(ProbeQuery(otherPort, CredentialHostPurpose.ConnectionTest), Binding("Draft", otherPort, false, approved)).Refusal);
        Assert.Equal(CredentialHostRefusal.NotSubmitted, CredentialHostRules.Decide(ProbeQuery(otherServer, CredentialHostPurpose.Introspection), Binding("Draft", otherServer, false, approved)).Refusal);
        // Submitted elsewhere on an approved scope: still bound elsewhere, never the earliest-claim rule.
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, CredentialHostRules.Decide(ProbeQuery(otherPort, CredentialHostPurpose.ConnectionTest), Binding("Draft", otherPort, true, approved)).Refusal);
        // A never-approved scope (nothing in Approved) still needs the submission.
        Assert.Equal(CredentialHostRefusal.NotSubmitted, CredentialHostRules.Decide(ProbeQuery(approved, CredentialHostPurpose.ConnectionTest), Binding("Draft", approved, false)).Refusal);
        // Superseded-only scope: Approved is empty (SE-D10), so the retired destination is not matchable.
        var supersededOnly = new RevisionBinding("Draft", "HttpApi", "orders-read", approved, null, true, Array.Empty<CredentialHost?>(), Array.Empty<ScopeClaim>());
        Assert.Equal(CredentialHostRefusal.NotSubmitted, CredentialHostRules.Decide(ProbeQuery(approved, CredentialHostPurpose.ConnectionTest), supersededOnly).Refusal);
        // An unnormalisable approved destination never matches.
        Assert.Equal(CredentialHostRefusal.NotSubmitted, CredentialHostRules.Decide(ProbeQuery(approved, CredentialHostPurpose.ConnectionTest), Binding("Draft", approved, false, (CredentialHost?)null)).Refusal);
        foreach (var purpose in new[] { CredentialHostPurpose.RunCall, CredentialHostPurpose.BrowserSecureText, CredentialHostPurpose.MailboxIntake, CredentialHostPurpose.QueryTest })
        {
            Assert.Equal(CredentialHostRefusal.NotSubmitted, CredentialHostRules.Decide(ProbeQuery(approved, purpose), Binding("Draft", approved, false, approved)).Refusal);
        }
    }

    /// <summary>SE-B02: QueryTest is NOT a probe purpose. On an unsubmitted Draft at an approved destination it is refused NotSubmitted (unlike Introspection, which is allowed), and an Active revision still delivers for its own destination.</summary>
    [Fact]
    public void QueryTest_IsNotAProbePurpose_RefusedOnUnsubmittedDraft_AtApprovedDestination()
    {
        var approved = Host("erp.example.com", 1433);

        Assert.False(CredentialHostRules.IsProbePurpose(CredentialHostPurpose.QueryTest));
        Assert.True(CredentialHostRules.IsProbePurpose(CredentialHostPurpose.Introspection));
        Assert.True(CredentialHostRules.Decide(ProbeQuery(approved, CredentialHostPurpose.Introspection), Binding("Draft", approved, false, approved)).MayDeliver);
        var refused = CredentialHostRules.Decide(ProbeQuery(approved, CredentialHostPurpose.QueryTest), Binding("Draft", approved, false, approved));
        Assert.False(refused.MayDeliver);
        Assert.Equal(CredentialHostRefusal.NotSubmitted, refused.Refusal);
        Assert.True(CredentialHostRules.Decide(ProbeQuery(approved, CredentialHostPurpose.QueryTest), Binding("Active", approved, true, approved)).MayDeliver);
    }

    /// <summary>build-project-connections-b L2: LinkLoginCheck is NOT a probe purpose either. The binding rule only ever delivers it for an ACTIVE revision's own destination (a Draft is refused, a different destination is a mismatch), so the rule neither wrongly refuses nor widens: the link-revision authorization is the Broker's own explicit check.</summary>
    [Fact]
    public void LinkLoginCheck_IsNotAProbePurpose_DeliversOnlyForTheActiveRevisionsOwnDestination()
    {
        var approved = Host("erp.example.com", 1433);
        var other = Host("other.example.com", 1433);

        Assert.False(CredentialHostRules.IsProbePurpose(CredentialHostPurpose.LinkLoginCheck));
        Assert.True(CredentialHostRules.Decide(ProbeQuery(approved, CredentialHostPurpose.LinkLoginCheck), Binding("Active", approved, true)).MayDeliver);
        Assert.Equal(CredentialHostRefusal.NotSubmitted, CredentialHostRules.Decide(ProbeQuery(approved, CredentialHostPurpose.LinkLoginCheck), Binding("Draft", approved, false, approved)).Refusal);
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, CredentialHostRules.Decide(ProbeQuery(other, CredentialHostPurpose.LinkLoginCheck), Binding("Active", approved, true)).Refusal);
    }

    /// <summary>The archived-connection binding (SE-D01) is unchanged: whatever the reader reports as Approved (archived Active revisions included) is what Option 2 matches, through the policy.</summary>
    [Fact]
    public async Task Policy_Option2_UsesReaderApprovedSet()
    {
        var archivedApproved = Host("archived.example.com", 1433);
        var policy = new CredentialHostPolicy(new FixedReader(Binding("Draft", archivedApproved, false, archivedApproved), false), NullLogger<CredentialHostPolicy>.Instance);
        var decision = await policy.EvaluateAsync(ProbeQuery(archivedApproved, CredentialHostPurpose.ConnectionTest), CancellationToken.None);
        Assert.True(decision.MayDeliver);
        Assert.True(decision.ViaApprovedDestination);

        var run = await policy.EvaluateAsync(ProbeQuery(archivedApproved, CredentialHostPurpose.RunCall), CancellationToken.None);
        Assert.Equal(CredentialHostRefusal.NotSubmitted, run.Refusal);
    }

    /// <summary>A Draft is delivered only for its own destination even when submitted.</summary>
    [Fact]
    public void Draft_OwnDestinationOnly()
    {
        var own = Host("new.example.com");
        Assert.Equal(CredentialHostRefusal.DestinationMismatch, CredentialHostRules.Decide(Query(Host("evil.example.com"), CredentialRevisionState.Draft), Binding("Draft", own, true)).Refusal);
    }

    /// <summary>Malformed input, a missing revision id, an unknown revision, an unusable status, another credential pair and an unnormalisable stored destination are all refused.</summary>
    [Fact]
    public void OtherRefusals()
    {
        var own = Host("api.example.com");
        Assert.Equal(CredentialHostRefusal.ScopeInvalid, CredentialHostRules.Decide(Query(own, scope: "-bad"), Binding("Active", own)).Refusal);
        Assert.Equal(CredentialHostRefusal.ConnectionRequired, CredentialHostRules.Decide(new CredentialHostQuery(Tenant, "HttpApi", "orders-read", own, CredentialRevisionState.Active, CredentialHostPurpose.RunCall), Binding("Active", own)).Refusal);
        Assert.Equal(CredentialHostRefusal.RevisionNotUsable, CredentialHostRules.Decide(Query(own), null).Refusal);
        Assert.Equal(CredentialHostRefusal.RevisionNotUsable, CredentialHostRules.Decide(Query(own), Binding("Superseded", own)).Refusal);
        Assert.Equal(CredentialHostRefusal.RevisionNotUsable, CredentialHostRules.Decide(Query(own), Binding("Discarded", own)).Refusal);
        Assert.Equal(CredentialHostRefusal.ScopeInvalid, CredentialHostRules.Decide(Query(own, scope: "other-scope"), Binding("Active", own)).Refusal);
        Assert.Equal(CredentialHostRefusal.HostInvalid, CredentialHostRules.Decide(Query(own), Binding("Active", null)).Refusal);
    }

    /// <summary>The reason codes are the stable names of the refusals; an allow has no code and the policy text Bound.</summary>
    [Fact]
    public void ReasonCodes_AreStable()
    {
        Assert.Equal("NotSubmitted", CredentialHostDecision.Refuse(CredentialHostRefusal.NotSubmitted).ReasonCode);
        Assert.Equal("DestinationMismatch", CredentialHostDecision.Refuse(CredentialHostRefusal.DestinationMismatch).ReasonCode);
        Assert.Equal("ScopeBoundElsewhere", CredentialHostDecision.Refuse(CredentialHostRefusal.ScopeBoundElsewhere).ReasonCode);
        Assert.Equal("FixedProtection", CredentialHostDecision.Refuse(CredentialHostRefusal.FixedProtection).ReasonCode);
        Assert.Equal("Unavailable", CredentialHostDecision.Refuse(CredentialHostRefusal.Unavailable).ReasonCode);
        Assert.Null(CredentialHostDecision.Allowed.ReasonCode);
        Assert.Equal("Bound", CredentialHostDecision.Allowed.HostPolicy);
        Assert.Equal("Refused", CredentialHostDecision.Refuse(CredentialHostRefusal.HostInvalid).HostPolicy);
    }

    /// <summary>Fail closed: a reader that throws is an Unavailable refusal for both questions, and the exception type only is logged.</summary>
    [Fact]
    public async Task ReaderFailure_IsRefusal()
    {
        var policy = new CredentialHostPolicy(new ThrowingReader(), NullLogger<CredentialHostPolicy>.Instance);
        var decision = await policy.EvaluateAsync(Query(Host("api.example.com")), CancellationToken.None);
        Assert.False(decision.MayDeliver);
        Assert.Equal(CredentialHostRefusal.Unavailable, decision.Refusal);
        Assert.Equal(CredentialScopeBindingState.Unavailable, await policy.GetStateAsync(Tenant, "HttpApi", "orders-read", CancellationToken.None));
    }

    /// <summary>Nothing is read for a malformed question, and a null revision id is refused ConnectionRequired.</summary>
    [Fact]
    public async Task MalformedQuestions_AreRefusedWithoutReading()
    {
        var policy = new CredentialHostPolicy(new ThrowingReader(), NullLogger<CredentialHostPolicy>.Instance);
        Assert.Equal(CredentialHostRefusal.ScopeInvalid, (await policy.EvaluateAsync(Query(Host("api.example.com"), scope: "bad scope"), CancellationToken.None)).Refusal);
        Assert.Equal(CredentialHostRefusal.ConnectionRequired,
            (await policy.EvaluateAsync(new CredentialHostQuery(Tenant, "HttpApi", "orders-read", Host("api.example.com"), CredentialRevisionState.Active, CredentialHostPurpose.RunCall), CancellationToken.None)).Refusal);
        Assert.Equal(CredentialScopeBindingState.Unbound, await policy.GetStateAsync(Tenant, "HttpApi", "bad scope", CancellationToken.None));
    }

    /// <summary>D2: a scope referenced by any connection revision is Bound; an unreferenced one is Unbound.</summary>
    [Fact]
    public async Task ScopeUsage_IsBoundWhenReferenced()
    {
        var policy = new CredentialHostPolicy(new FixedReader(null, referenced: true), NullLogger<CredentialHostPolicy>.Instance);
        Assert.Equal(CredentialScopeBindingState.Bound, await policy.GetStateAsync(Tenant, "HttpApi", "orders-read", CancellationToken.None));
        policy = new CredentialHostPolicy(new FixedReader(null, referenced: false), NullLogger<CredentialHostPolicy>.Instance);
        Assert.Equal(CredentialScopeBindingState.Unbound, await policy.GetStateAsync(Tenant, "HttpApi", "orders-read", CancellationToken.None));
    }

    private sealed class ThrowingReader : IRevisionBindingReader
    {
        public Task<RevisionBinding?> ReadAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken) => throw new InvalidOperationException("read failed");

        public Task<bool> IsScopeReferencedAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) => throw new InvalidOperationException("read failed");
    }

    private sealed class FixedReader : IRevisionBindingReader
    {
        private readonly RevisionBinding? _binding;
        private readonly bool _referenced;

        public FixedReader(RevisionBinding? binding, bool referenced)
        {
            _binding = binding;
            _referenced = referenced;
        }

        public Task<RevisionBinding?> ReadAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken) => Task.FromResult(_binding);

        public Task<bool> IsScopeReferencedAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) => Task.FromResult(_referenced);
    }
}
