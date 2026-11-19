// File: CredentialScopeNameRuleTests.cs
// Unit tests of the ONE credential scope name rule (build-connector-credentials, CC-F10) and of the places that apply it: a name the Credential Broker would
// always refuse (a dot, an underscore, a slash, more than 40 characters, a leading or trailing hyphen, the Kelvin sign) can neither be saved on a tool version
// nor on a connection revision; the seeded scope "invoke" and ordinary names stay valid.

namespace AgentPlatform.AgentCatalog.Tests;

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.AgentToolkit.Application.Manifests;

using Xunit;

/// <summary>The credential scope name rule.</summary>
public sealed class CredentialScopeNameRuleTests
{
    /// <summary>Names the Broker accepts.</summary>
    [Theory]
    [InlineData("invoke")]
    [InlineData("payments-read")]
    [InlineData("Read-Only")]
    [InlineData("a")]
    [InlineData("a1")]
    [InlineData("0")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void BrokerAcceptedNames_AreValid(string name)
    {
        Assert.True(CredentialScopeNameRule.IsValid(name));
        Assert.True(CredentialPointerRule.IsValidScopeName(name));
    }

    /// <summary>Names the Broker would always refuse, including characters that fold onto ASCII when lower-cased.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("a.b")]
    [InlineData("a_b")]
    [InlineData("a/b")]
    [InlineData("a:b")]
    [InlineData("has space")]
    [InlineData("-leading")]
    [InlineData("trailing-")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("Key")]
    [InlineData("payK")]
    [InlineData("café")]
    [InlineData("ınvoke")]
    [InlineData("inv\u0000oke")]
    public void NamesTheBrokerRefuses_AreInvalid(string name)
    {
        Assert.False(CredentialScopeNameRule.IsValid(name));
        Assert.False(CredentialPointerRule.IsValidScopeName(name));
    }

    /// <summary>A null name is invalid (no exception).</summary>
    [Fact]
    public void Null_IsInvalid() => Assert.False(CredentialScopeNameRule.IsValid(null));

    private static ToolDraft Draft(string? scope) => new("HttpApi", "{}", "{\"type\":\"object\"}", ToolSideEffect.ReadOnly, scope is null ? null : "HttpApi", scope);

    /// <summary>A tool version draft with such a scope name is refused with the shared wording; a valid one and none are accepted.</summary>
    [Theory]
    [InlineData("a.b")]
    [InlineData("a_b")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    [InlineData("Key")]
    public void ToolDraft_WithABrokerRefusedScope_IsRefused(string scope)
    {
        var validation = new CatalogValidation(new AgentCatalogLimits());
        var ex = Assert.ThrowsAny<Exception>(() => validation.ValidateToolDraft(Draft(scope)));
        Assert.Contains("credential scope name must be 1 to 40", ex.ToString(), StringComparison.OrdinalIgnoreCase);

        validation.ValidateToolDraft(Draft("invoke"));
        validation.ValidateToolDraft(Draft(null));
    }
}
