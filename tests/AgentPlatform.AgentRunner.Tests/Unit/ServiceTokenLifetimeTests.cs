// File: ServiceTokenLifetimeTests.cs
// Security hardening (N8): a service token's lifetime is capped at five minutes whatever is configured, and a
// zero or negative lifetime is refused instead of minting an already-expired (or unbounded) token.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.IdentityModel.Tokens.Jwt;

using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using Microsoft.Extensions.Options;

using Xunit;

/// <summary>Lifetime clamp tests for <see cref="ServiceTokenIssuer"/>.</summary>
public sealed class ServiceTokenLifetimeTests
{
    private const string Key = "c3ZjLWRldi1wbGFjZWhvbGRlci1rZXktbm90LWEtc2VjcmV0LTAwMDE=";

    private static TimeSpan LifetimeOf(TimeSpan configured)
    {
        var issuer = new ServiceTokenIssuer(Options.Create(new ServiceAuthOptions { SigningKeyBase64 = Key, Lifetime = configured }), TimeProvider.System);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(issuer.Mint(Guid.NewGuid()));
        return token.ValidTo - token.ValidFrom;
    }

    /// <summary>The default (two minutes) is unchanged.</summary>
    [Fact]
    public void DefaultLifetime_IsTwoMinutes() => Assert.Equal(TimeSpan.FromMinutes(2), LifetimeOf(new ServiceAuthOptions().Lifetime));

    /// <summary>A value at the cap is honoured.</summary>
    [Fact]
    public void LifetimeAtTheCap_IsHonoured() => Assert.Equal(TimeSpan.FromMinutes(5), LifetimeOf(TimeSpan.FromMinutes(5)));

    /// <summary>A longer configured lifetime is clamped to five minutes.</summary>
    [Theory]
    [InlineData(6)]
    [InlineData(60)]
    [InlineData(60 * 24 * 365)]
    public void LongerLifetimes_AreClampedToFiveMinutes(int minutes) => Assert.Equal(TimeSpan.FromMinutes(5), LifetimeOf(TimeSpan.FromMinutes(minutes)));

    /// <summary>Zero or negative lifetimes are refused.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(-3600)]
    public void ZeroOrNegativeLifetimes_AreRefused(int seconds) =>
        Assert.Throws<InvalidOperationException>(() => LifetimeOf(TimeSpan.FromSeconds(seconds)));
}
