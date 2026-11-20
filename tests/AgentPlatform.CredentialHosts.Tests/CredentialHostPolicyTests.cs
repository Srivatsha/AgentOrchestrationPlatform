// File: CredentialHostPolicyTests.cs
// Control W4 (threat model connection-wizard.md 5.2): the policy FAILS CLOSED. A reader that throws is a ListUnavailable refusal (and the binding reader reports Unavailable);
// a missing host and a malformed scope are refused without reading anything; cancellation is not swallowed.

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>W4: fail closed.</summary>
public sealed class CredentialHostPolicyTests
{
    private sealed class ThrowingReader : ICredentialHostListReader
    {
        public int Calls;

        public Task<CredentialHostList?> ReadAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("Server=secret;Password=hunter2");
        }
    }

    private sealed class FixedReader : ICredentialHostListReader
    {
        private readonly CredentialHostList? _list;

        public FixedReader(CredentialHostList? list) => _list = list;

        public Task<CredentialHostList?> ReadAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken) => Task.FromResult(_list);
    }

    private static CredentialHostQuery Query(string scope = "invoke", CredentialRevisionState state = CredentialRevisionState.Active) =>
        new(Guid.NewGuid(), "HttpApi", scope, CredentialHostNormalizer.FromUrl(new Uri("https://api.example.com/")).Value!, state, CredentialHostPurpose.RunCall);

    /// <summary>W4: a reader failure is ListUnavailable for both the decision and the binding question, even for an Active revision that would otherwise be allowed.</summary>
    [Fact]
    public async Task ReaderThrows_RefusesListUnavailable()
    {
        var reader = new ThrowingReader();
        var policy = new CredentialHostPolicy(reader, NullLogger<CredentialHostPolicy>.Instance);

        var decision = await policy.EvaluateAsync(Query(), CancellationToken.None);

        Assert.False(decision.MayDeliver);
        Assert.Equal(CredentialHostRefusal.ListUnavailable, decision.Refusal);
        Assert.Equal("ListUnavailable", decision.ReasonCode);
        Assert.Equal(CredentialScopeBindingState.Unavailable, await policy.GetStateAsync(Guid.NewGuid(), "HttpApi", "invoke", CancellationToken.None));
    }

    /// <summary>W4: a missing host and a malformed scope or target type are refused and nothing is read.</summary>
    [Fact]
    public async Task InvalidHost_RefusesHostInvalid()
    {
        var reader = new ThrowingReader();
        var policy = new CredentialHostPolicy(reader, NullLogger<CredentialHostPolicy>.Instance);

        var noHost = await policy.EvaluateAsync(Query() with { Host = null! }, CancellationToken.None);
        var badScope = await policy.EvaluateAsync(Query("-bad"), CancellationToken.None);
        var badType = await policy.EvaluateAsync(Query() with { TargetType = "" }, CancellationToken.None);

        Assert.Equal(CredentialHostRefusal.HostInvalid, noHost.Refusal);
        Assert.Equal(CredentialHostRefusal.ScopeInvalid, badScope.Refusal);
        Assert.Equal(CredentialHostRefusal.ScopeInvalid, badType.Refusal);
        Assert.Equal(0, reader.Calls);
    }

    /// <summary>The policy applies the pure table to what the reader returns (unbound, bound and listed, bound and unlisted).</summary>
    [Fact]
    public async Task ReadsTheListAndAppliesTheTable()
    {
        var entry = new CredentialHostEntry(Guid.NewGuid(), CredentialHostNormalizer.FromEntry("api.example.com", null, "HttpApi").Value!);
        var unbound = new CredentialHostPolicy(new FixedReader(null), NullLogger<CredentialHostPolicy>.Instance);
        var listed = new CredentialHostPolicy(new FixedReader(new CredentialHostList(new[] { entry })), NullLogger<CredentialHostPolicy>.Instance);
        var other = new CredentialHostPolicy(new FixedReader(new CredentialHostList(Array.Empty<CredentialHostEntry>())), NullLogger<CredentialHostPolicy>.Instance);

        Assert.Equal(CredentialHostOutcome.NoListLegacyAllow, (await unbound.EvaluateAsync(Query(), CancellationToken.None)).Outcome);
        Assert.Equal(CredentialHostRefusal.NoListDraft, (await unbound.EvaluateAsync(Query(state: CredentialRevisionState.Draft), CancellationToken.None)).Refusal);
        Assert.Equal(entry.EntryId, (await listed.EvaluateAsync(Query(), CancellationToken.None)).MatchedEntryId);
        Assert.Equal(CredentialHostRefusal.HostNotListed, (await other.EvaluateAsync(Query(), CancellationToken.None)).Refusal);
        Assert.Equal(CredentialScopeBindingState.Unbound, await unbound.GetStateAsync(Guid.NewGuid(), "HttpApi", "invoke", CancellationToken.None));
        Assert.Equal(CredentialScopeBindingState.Bound, await other.GetStateAsync(Guid.NewGuid(), "HttpApi", "invoke", CancellationToken.None));
    }
}
