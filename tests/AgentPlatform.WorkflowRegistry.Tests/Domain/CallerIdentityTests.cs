// File: CallerIdentityTests.cs
// Proves the identity used for "author" and "approver" is read from the validated token claims
// and nothing else - the property maker-checker depends on.

using System.Security.Claims;
using AgentPlatform.WorkflowRegistry.Api.Auth;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Domain;

/// <summary>Tests for <see cref="CallerIdentity"/>.</summary>
public class CallerIdentityTests
{
    /// <summary>Builds a principal holding the given claims.</summary>
    private static ClaimsPrincipal With(params Claim[] claims) => new(new ClaimsIdentity(claims, "test"));

    /// <summary>A well-formed "sub" claim yields the user id.</summary>
    [Fact]
    public void TryGetUserId_WithSubClaim_ReturnsIt()
    {
        var id = Guid.NewGuid();
        Assert.True(CallerIdentity.TryGetUserId(With(new Claim("sub", id.ToString())), out var user));
        Assert.Equal(id, user.Value);
    }

    /// <summary>The NameIdentifier claim is accepted as a fallback.</summary>
    [Fact]
    public void TryGetUserId_WithNameIdentifier_ReturnsIt()
    {
        var id = Guid.NewGuid();
        Assert.True(CallerIdentity.TryGetUserId(With(new Claim(ClaimTypes.NameIdentifier, id.ToString())), out var user));
        Assert.Equal(id, user.Value);
    }

    /// <summary>No claim, a malformed claim, or an empty GUID all mean "not identified" (the endpoint answers 401).</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void TryGetUserId_WithMissingOrMalformedClaim_ReturnsFalse(string? value)
    {
        var principal = value is null ? With() : With(new Claim("sub", value));
        Assert.False(CallerIdentity.TryGetUserId(principal, out _));
    }
}
