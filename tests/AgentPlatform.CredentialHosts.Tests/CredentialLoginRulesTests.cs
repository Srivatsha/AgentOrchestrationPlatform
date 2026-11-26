// File: CredentialLoginRulesTests.cs
// build-browser-connection-wizard A4: the pure rules of "logins by name": the target type the platform derives from the connection type (REST and anything else refused), the scope name
// it derives from the connection name (lower-case, runs of anything outside a-z0-9 become one hyphen, trimmed, at most 40 characters cut at a hyphen when possible, "login" when empty),
// the -2 to -99 candidates that stay within 40 characters, the credential and name limits, and the sliding-window rate limiter (10 per user per 10 minutes, 30 per tenant per hour).

using AgentPlatform.CredentialHosts.Application;
using Xunit;

namespace AgentPlatform.CredentialHosts.Tests;

/// <summary>Tests of the login derivation and validation rules and the rate limiter.</summary>
public sealed class CredentialLoginRulesTests
{
    /// <summary>The connection type maps to the target type; REST and everything else are refused.</summary>
    [Theory]
    [InlineData("browser", "Browser")]
    [InlineData("Browser", "Browser")]
    [InlineData("sql-server", "Relational")]
    [InlineData("mailbox", "Mailbox")]
    public void TargetType_IsDerivedFromTheConnectionType(string type, string expected)
    {
        Assert.True(CredentialLoginRules.TryMapTargetType(type, out var target));
        Assert.Equal(expected, target);
    }

    /// <summary>REST, HttpApi, a raw target type and blanks are not login types (a client cannot pass a target type through).</summary>
    [Theory]
    [InlineData("rest-api")]
    [InlineData("httpapi")]
    [InlineData("Relational")]
    [InlineData("")]
    [InlineData(null)]
    public void TargetType_RefusesOtherTypes(string? type) => Assert.False(CredentialLoginRules.TryMapTargetType(type, out _));

    /// <summary>The scope derivation: lower-case, one hyphen per run, trimmed, "login" when nothing is left.</summary>
    [Theory]
    [InlineData("Portal Login", "portal-login")]
    [InlineData("  ACME -- Invoices (EU)  ", "acme-invoices-eu")]
    [InlineData("a_b.c/d", "a-b-c-d")]
    [InlineData("Erp 2024", "erp-2024")]
    [InlineData("###", "login")]
    [InlineData("üß", "login")]
    [InlineData("xüy", "x-y")]
    [InlineData("K", "login")] // the Kelvin sign is not ASCII and is never folded onto k
    public void DeriveScope_Examples(string name, string expected) => Assert.Equal(expected, CredentialLoginRules.DeriveScope(name));

    /// <summary>A long name is cut at 40 characters, at a hyphen when possible, with no trailing hyphen; the result is always a valid scope (a-z0-9 and inner hyphens, 1 to 40).</summary>
    [Fact]
    public void DeriveScope_CutsLongNamesAtAHyphen()
    {
        var cutAtBoundary = CredentialLoginRules.DeriveScope("alpha bravo charlie delta echo foxtrot golf hotel india");
        Assert.True(cutAtBoundary.Length <= 40);
        Assert.Equal("alpha-bravo-charlie-delta-echo-foxtrot", cutAtBoundary);

        var noHyphen = CredentialLoginRules.DeriveScope(new string('a', 100));
        Assert.Equal(new string('a', 40), noHyphen);

        var hyphenAtFortyOne = CredentialLoginRules.DeriveScope(new string('b', 40) + " tail");
        Assert.Equal(new string('b', 40), hyphenAtFortyOne);

        foreach (var name in new[] { "x-" + new string('y', 80), new string('z', 39) + " q", "a b c d e f g h i j k l m n o p q r s t u v w x y z 0 1 2 3 4 5 6 7 8 9" })
        {
            var scope = CredentialLoginRules.DeriveScope(name);
            Assert.Matches("^[a-z0-9]([a-z0-9-]*[a-z0-9])?$", scope);
            Assert.InRange(scope.Length, 1, 40);
        }
    }

    /// <summary>The suffixed candidates: the base for attempt 1, then -2 to -99, always within 40 characters and never ending in a double hyphen.</summary>
    [Fact]
    public void Candidate_AppendsASuffix_WithinFortyCharacters()
    {
        Assert.Equal("portal-login", CredentialLoginRules.Candidate("portal-login", 1));
        Assert.Equal("portal-login-2", CredentialLoginRules.Candidate("portal-login", 2));
        Assert.Equal("portal-login-99", CredentialLoginRules.Candidate("portal-login", 99));
        var longBase = new string('a', 40);
        var candidate = CredentialLoginRules.Candidate(longBase, 99);
        Assert.Equal(40, candidate.Length);
        Assert.EndsWith("-99", candidate, StringComparison.Ordinal);
        var hyphenAtCut = CredentialLoginRules.Candidate(new string('a', 37) + "-bc", 12);
        Assert.InRange(hyphenAtCut.Length, 1, 40);
        Assert.DoesNotContain("--", hyphenAtCut, StringComparison.Ordinal);
        Assert.Equal(98, Enumerable.Range(2, 98).Select(n => CredentialLoginRules.Candidate("portal-login", n)).Distinct().Count());
    }

    /// <summary>Username 1 to 256 characters, password 1 to 1,024, no NUL; the answer names the field only.</summary>
    [Theory]
    [InlineData("alice", "pw", null)]
    [InlineData("", "pw", "username")]
    [InlineData(null, "pw", "username")]
    [InlineData("alice", "", "password")]
    [InlineData("alice", null, "password")]
    [InlineData("al\0ice", "pw", "username")]
    [InlineData("alice", "p\0w", "password")]
    public void Credentials_AreValidated(string? user, string? password, string? field) => Assert.Equal(field, CredentialLoginRules.ValidateCredentials(user, password));

    /// <summary>The length limits are inclusive.</summary>
    [Fact]
    public void Credentials_LengthLimits()
    {
        Assert.Null(CredentialLoginRules.ValidateCredentials(new string('u', 256), new string('p', 1024)));
        Assert.Equal("username", CredentialLoginRules.ValidateCredentials(new string('u', 257), "pw"));
        Assert.Equal("password", CredentialLoginRules.ValidateCredentials("alice", new string('p', 1025)));
    }

    /// <summary>A name is non-blank, at most 200 characters, with no control characters.</summary>
    [Theory]
    [InlineData("Portal login", true)]
    [InlineData("  ", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("tab\there", false)]
    public void Names_AreValidated(string? name, bool valid) => Assert.Equal(valid, CredentialLoginRules.IsValidName(name));

    /// <summary>The limiter allows 10 per user in 10 minutes, then refuses without recording the refusal, and lets the user in again when the window has passed.</summary>
    [Fact]
    public void RateLimiter_PerUser_TenInTenMinutes()
    {
        var clock = new FakeClock();
        var limiter = new SlidingWindowLoginRateLimiter(clock);
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();
        for (var i = 0; i < 10; i++)
        {
            Assert.True(limiter.TryAcquire(tenant, user));
        }

        Assert.False(limiter.TryAcquire(tenant, user));
        Assert.True(limiter.TryAcquire(tenant, Guid.NewGuid())); // another user of the same tenant
        clock.Advance(TimeSpan.FromMinutes(10) + TimeSpan.FromSeconds(1));
        Assert.True(limiter.TryAcquire(tenant, user));
    }

    /// <summary>The limiter allows 30 per tenant per hour across users, then refuses everyone of that tenant but not another tenant.</summary>
    [Fact]
    public void RateLimiter_PerTenant_ThirtyAnHour()
    {
        var clock = new FakeClock();
        var limiter = new SlidingWindowLoginRateLimiter(clock);
        var tenant = Guid.NewGuid();
        for (var i = 0; i < 30; i++)
        {
            Assert.True(limiter.TryAcquire(tenant, Guid.NewGuid()));
        }

        Assert.False(limiter.TryAcquire(tenant, Guid.NewGuid()));
        Assert.True(limiter.TryAcquire(Guid.NewGuid(), Guid.NewGuid()));
        clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        Assert.True(limiter.TryAcquire(tenant, Guid.NewGuid()));
    }

    /// <summary>A settable clock.</summary>
    internal sealed class FakeClock : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 25, 12, 0, 0, TimeSpan.Zero);

        /// <inheritdoc/>
        public override DateTimeOffset GetUtcNow() => _now;

        /// <summary>Moves the clock forward.</summary>
        /// <param name="by">How far.</param>
        public void Advance(TimeSpan by) => _now = _now.Add(by);
    }
}
