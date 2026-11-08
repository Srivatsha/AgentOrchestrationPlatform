// File: CatalogRulesTests.cs
// Unit tests for the catalog's pure rules: the maker-checker decision, the secret-looking-content scan,
// the content validation (limits, alias, JSON, credential pointer pair) and the trigger-error
// translation. No database: these prove the rule logic; the integration tests prove it end to end.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Unit;

/// <summary>Pure-rule tests; see the file header.</summary>
public sealed class CatalogRulesTests
{
    private static readonly CatalogValidation Validation = new(new AgentCatalogLimits());

    private static AgentDraft GoodAgent(params Guid[] tools) => new("Be helpful.", "standard", 10, 8000, tools);

    private static ToolDraft GoodTool() =>
        new("HttpApi", "{\"url\":\"https://example.test\"}", "{\"type\":\"object\"}", ToolSideEffect.ReadOnly, null, null);

    /// <summary>A Write tool or a credential scope forces a checker; a read-only tool without one does not.</summary>
    [Theory]
    [InlineData(true, null, true)]
    [InlineData(false, "scope-a", true)]
    [InlineData(true, "scope-a", true)]
    [InlineData(false, null, false)]
    [InlineData(false, "  ", false)]
    public void ToolRequiresChecker_TrueForWriteOrCredentialScope(bool writes, string? scope, bool expected) =>
        Assert.Equal(expected, MakerCheckerRule.ToolRequiresChecker(writes, scope));

    /// <summary>The author is refused only when a tool needs a checker.</summary>
    [Fact]
    public void IsViolation_OnlyWhenAuthorPublishesAndAToolNeedsAChecker()
    {
        var author = Guid.NewGuid();
        Assert.True(MakerCheckerRule.IsViolation(author, author, true));
        Assert.False(MakerCheckerRule.IsViolation(author, author, false));
        Assert.False(MakerCheckerRule.IsViolation(Guid.NewGuid(), author, true));
    }

    /// <summary>Secret-looking keys are found at any depth, in arrays, and by value shape.</summary>
    [Theory]
    [InlineData("{\"password\":\"x\"}", "$.password")]
    [InlineData("{\"headers\":{\"Authorization\":\"x\"}}", "$.headers.Authorization")]
    [InlineData("{\"a\":[{\"apiKey\":\"x\"}]}", "$.a[0].apiKey")]
    [InlineData("{\"accessToken\":\"x\"}", "$.accessToken")]
    [InlineData("{\"client_secret\":\"x\"}", "$.client_secret")]
    [InlineData("{\"connectionString\":\"Server=x\"}", "$.connectionString")]
    [InlineData("{\"h\":\"Bearer abc.def\"}", "$.h")]
    [InlineData("{\"k\":\"-----BEGIN RSA PRIVATE KEY-----abc\"}", "$.k")]
    public void SecretLikeContent_FlagsSecrets(string json, string expectedPath) =>
        Assert.Contains(expectedPath, SecretLikeContent.FindPaths(json));

    /// <summary>Ordinary operation settings are not flagged, and invalid JSON yields nothing (validity is checked elsewhere).</summary>
    [Fact]
    public void SecretLikeContent_LeavesOrdinarySettingsAlone()
    {
        Assert.Empty(SecretLikeContent.FindPaths("{\"url\":\"https://example.test\",\"method\":\"GET\",\"timeoutSeconds\":10,\"maxTokens\":5}"));
        Assert.Empty(SecretLikeContent.FindPaths("not json"));
    }

    /// <summary>A valid agent draft passes.</summary>
    [Fact]
    public void AgentDraft_Valid_Passes() => Validation.ValidateAgentDraft(GoodAgent(Guid.NewGuid()));

    /// <summary>Each broken agent rule is reported.</summary>
    [Fact]
    public void AgentDraft_BreakingEveryRule_ReportsEachProblem()
    {
        var id = Guid.NewGuid();
        var ex = Assert.Throws<AgentCatalogValidationException>(() => Validation.ValidateAgentDraft(
            new AgentDraft(" ", "gpt-secret-model-id", 0, 999_999_999, new[] { id, id })));
        Assert.Equal(5, ex.Errors.Count);
    }

    /// <summary>The alias check is case-insensitive and null means the default route.</summary>
    [Fact]
    public void AgentDraft_Alias_CaseInsensitiveAndNullAllowed()
    {
        Validation.ValidateAgentDraft(GoodAgent() with { ModelAlias = "HIGH-ACCURACY" });
        Validation.ValidateAgentDraft(GoodAgent() with { ModelAlias = null });
        Assert.Throws<AgentCatalogValidationException>(() => Validation.ValidateAgentDraft(GoodAgent() with { ModelAlias = "claude-opus" }));
    }

    /// <summary>Configured limits and aliases are honored.</summary>
    [Fact]
    public void AgentDraft_HonorsConfiguredLimitsAndAliases()
    {
        var custom = new CatalogValidation(new AgentCatalogLimits { ModelAliases = new[] { "fast" }, MaxIterationsLimit = 3 });
        custom.ValidateAgentDraft(GoodAgent() with { ModelAlias = "fast", MaxIterations = 3 });
        Assert.Throws<AgentCatalogValidationException>(() => custom.ValidateAgentDraft(GoodAgent() with { ModelAlias = "standard", MaxIterations = 3 }));
        Assert.Throws<AgentCatalogValidationException>(() => custom.ValidateAgentDraft(GoodAgent() with { ModelAlias = "fast", MaxIterations = 4 }));
    }

    /// <summary>A valid tool draft passes.</summary>
    [Fact]
    public void ToolDraft_Valid_Passes() => Validation.ValidateToolDraft(GoodTool());

    /// <summary>A secret in the operation config is refused, and the message names the path but never the value.</summary>
    [Fact]
    public void ToolDraft_SecretInOperationConfig_RefusedWithoutEchoingTheValue()
    {
        var ex = Assert.Throws<AgentCatalogValidationException>(() => Validation.ValidateToolDraft(
            GoodTool() with { OperationConfigJson = "{\"apiKey\":\"sk-live-123456\"}" }));
        Assert.Contains("$.apiKey", ex.Message);
        Assert.DoesNotContain("sk-live-123456", ex.Message);
    }

    /// <summary>The credential target type and scope name are both set or both null.</summary>
    [Fact]
    public void ToolDraft_CredentialPair_BothOrNeither()
    {
        Validation.ValidateToolDraft(GoodTool() with { CredentialTargetType = "HttpApi", CredentialScopeName = "crm-read" });
        Assert.Throws<AgentCatalogValidationException>(() => Validation.ValidateToolDraft(GoodTool() with { CredentialTargetType = "HttpApi" }));
        Assert.Throws<AgentCatalogValidationException>(() => Validation.ValidateToolDraft(GoodTool() with { CredentialScopeName = "crm-read" }));
    }

    /// <summary>Both JSON fields must be valid JSON objects.</summary>
    [Theory]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("")]
    public void ToolDraft_BadJson_Refused(string json)
    {
        Assert.Throws<AgentCatalogValidationException>(() => Validation.ValidateToolDraft(GoodTool() with { OperationConfigJson = json }));
        Assert.Throws<AgentCatalogValidationException>(() => Validation.ValidateToolDraft(GoodTool() with { InputSchemaJson = json }));
    }

    /// <summary>The model-visible tool name is restricted to a safe shape.</summary>
    [Theory]
    [InlineData("search_orders", true)]
    [InlineData("a", true)]
    [InlineData("1abc", false)]
    [InlineData("has space", false)]
    [InlineData("semi;colon", false)]
    [InlineData("", false)]
    public void CreateTool_NameShape(string name, bool ok)
    {
        var request = new CreateToolRequest(null, name, "d");
        if (ok)
        {
            Validation.ValidateCreateTool(request);
        }
        else
        {
            Assert.Throws<AgentCatalogValidationException>(() => Validation.ValidateCreateTool(request));
        }
    }
}
