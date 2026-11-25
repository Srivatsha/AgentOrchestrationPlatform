// File: BindingRuleTests.cs
// The pure binding rule (owner decision 2026-11-20; Security Architect decisions D1 and D2) and the fail-closed policy over a fake reader: an Active revision gets the credential for its own
// destination only; a Draft only after submission, only for its own destination and only when that destination is one of the scope's bound destinations (or there are none);
// every refusal has a stable code.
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

    private static RevisionBinding Binding(string status, CredentialHost? destination, bool submitted = false, params CredentialHost?[] others) =>
        new(status, "HttpApi", "orders-read", destination, submitted, others);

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

    /// <summary>SE-D01: a Draft is delivered at ANY one of the scope's bound destinations and refused at a destination that is none of them; an unnormalisable bound destination never matches.</summary>
    [Fact]
    public void Draft_BoundDestinations_AreAMembershipTest()
    {
        var current = Host("current.example.com");
        var old = Host("old.example.com");
        var never = Host("never.example.com");
        Assert.True(CredentialHostRules.Decide(Query(old, CredentialRevisionState.Draft), Binding("Draft", old, true, current, old)).MayDeliver);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, CredentialHostRules.Decide(Query(never, CredentialRevisionState.Draft), Binding("Draft", never, true, current, old)).Refusal);
        Assert.Equal(CredentialHostRefusal.ScopeBoundElsewhere, CredentialHostRules.Decide(Query(never, CredentialRevisionState.Draft), Binding("Draft", never, true, (CredentialHost?)null)).Refusal);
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
