// File: CatalogRulesTests.cs
// Unit tests for the catalog's pure rules: the maker-checker decision, the secret-looking-content scan,
// the content validation (limits, alias, JSON, credential pointer pair) and the trigger-error
// translation. No database: these prove the rule logic; the integration tests prove it end to end.

using AgentPlatform.AgentCatalog.Application.Models;
using AgentPlatform.AgentCatalog.Application.Services;
using AgentPlatform.AgentCatalog.Domain.Enums;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using System.Text.Json;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Unit;

/// <summary>Pure-rule tests; see the file header.</summary>
public sealed class CatalogRulesTests
{
    private static readonly CatalogValidation Validation = new(new AgentCatalogLimits());

    /// <summary>A valid agent draft pinning the given tool versions.</summary>
    /// <param name="tools">Tool version ids to pin.</param>
    private static AgentDraft GoodAgent(params Guid[] tools) => new("Be helpful.", "standard", 10, 8000, tools);

    /// <summary>A valid read-only HttpApi tool draft with no credential scope.</summary>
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

    /// <summary>build-simple-approvals: the maker is refused while the tenant requires a second person.</summary>
    [Fact]
    public void ApprovalRule_MakerRefused_WhileTheSettingIsOn()
    {
        var maker = Guid.NewGuid();
        Assert.Equal(ApprovalVerdict.Refused, ApprovalRule.Evaluate(maker, maker, requireSecondPerson: true));
        Assert.Equal(ApprovalVerdict.Refused, ApprovalRule.Evaluate(maker, new[] { Guid.NewGuid(), maker }, requireSecondPerson: true));
    }

    /// <summary>build-simple-approvals: the maker is allowed, and marked self-approved, while the setting is off.</summary>
    [Fact]
    public void ApprovalRule_MakerAllowedAsSelfApproved_WhileTheSettingIsOff()
    {
        var maker = Guid.NewGuid();
        Assert.Equal(ApprovalVerdict.SelfApproved, ApprovalRule.Evaluate(maker, maker, requireSecondPerson: false));
    }

    /// <summary>build-simple-approvals: anyone who is not a maker is allowed whatever the setting says; a contributor who is not a maker is not excluded.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ApprovalRule_AnyOtherPersonIsAllowed(bool requireSecondPerson)
    {
        var maker = Guid.NewGuid();
        Assert.Equal(ApprovalVerdict.Allowed, ApprovalRule.Evaluate(Guid.NewGuid(), maker, requireSecondPerson));
        Assert.Equal(ApprovalVerdict.Allowed, ApprovalRule.Evaluate(Guid.NewGuid(), Array.Empty<Guid>(), requireSecondPerson));
    }

    /// <summary>build-simple-approvals: the policy marks the request note on a self-approval only (and a policy with no row requires a second person).</summary>
    [Fact]
    public async Task ApprovalPolicy_MarksTheNote_OnlyOnSelfApproval_AndNoRowMeansRequired()
    {
        var store = new FakeApprovalSettingsStore();
        var note = new SelfApprovalNote();
        var policy = new ApprovalPolicy(store, note, Microsoft.Extensions.Logging.Abstractions.NullLogger<ApprovalPolicy>.Instance);
        var tenant = Guid.NewGuid();
        var maker = Guid.NewGuid();

        Assert.True(await policy.RequireSecondPersonAsync(tenant, CancellationToken.None));
        Assert.Equal(ApprovalVerdict.Refused, policy.Judge(true, maker, new[] { maker }));
        Assert.Equal(ApprovalVerdict.Allowed, policy.Judge(false, Guid.NewGuid(), new[] { maker }));
        Assert.False(note.IsSelfApproved);

        store.Rows[tenant] = new TenantApprovalSettings(false, DateTime.UtcNow, maker);
        Assert.False(await policy.RequireSecondPersonAsync(tenant, CancellationToken.None));
        Assert.Equal(ApprovalVerdict.SelfApproved, policy.Judge(false, maker, new[] { maker }));
        Assert.True(note.IsSelfApproved);
    }

    /// <summary>An in-memory settings store for the policy test.</summary>
    private sealed class FakeApprovalSettingsStore : IApprovalSettingsStore
    {
        /// <summary>Gets the rows by tenant.</summary>
        public Dictionary<Guid, TenantApprovalSettings> Rows { get; } = new();

        /// <inheritdoc />
        public Task<TenantApprovalSettings?> FindAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult(Rows.TryGetValue(tenantId, out var row) ? row : null);

        /// <inheritdoc />
        public Task UpsertAsync(Guid tenantId, bool requireSecondPerson, Guid actorUserId, CancellationToken cancellationToken)
        {
            Rows[tenantId] = new TenantApprovalSettings(requireSecondPerson, DateTime.UtcNow, actorUserId);
            return Task.CompletedTask;
        }
    }

    /// <summary>Secret-looking keys are found at any depth, in arrays, and by value shape.</summary>
    [Theory]
    [InlineData("{\"password\":\"x\"}", "$.pas…")]
    [InlineData("{\"headers\":{\"Authorization\":\"x\"}}", "$.headers.Aut…")]
    [InlineData("{\"a\":[{\"apiKey\":\"x\"}]}", "$.a[0].api…")]
    [InlineData("{\"accessToken\":\"x\"}", "$.acc…")]
    [InlineData("{\"client_secret\":\"x\"}", "$.cli…")]
    [InlineData("{\"connectionString\":\"Server=x\"}", "$.con…")]
    [InlineData("{\"h\":\"Bearer abc.def\"}", "$.h")]
    [InlineData("{\"k\":\"-----BEGIN RSA PRIVATE KEY-----abc\"}", "$.k")]
    public void SecretLikeContent_FlagsSecrets(string json, string expectedPath) =>
        Assert.Contains(expectedPath, SecretLikeContent.FindPaths(json));

    /// <summary>The widened key heuristics: short secret words match as whole words, and any name containing "token" is flagged.</summary>
    [Theory]
    [InlineData("{\"pwd\":\"x\"}")]
    [InlineData("{\"pass\":\"x\"}")]
    [InlineData("{\"db_passwd\":\"x\"}")]
    [InlineData("{\"auth\":\"x\"}")]
    [InlineData("{\"x-auth\":\"x\"}")]
    [InlineData("{\"authMode\":\"x\"}")]
    [InlineData("{\"signature\":\"x\"}")]
    [InlineData("{\"sig\":\"x\"}")]
    [InlineData("{\"sas\":\"x\"}")]
    [InlineData("{\"tokenValue\":\"x\"}")]
    [InlineData("{\"my_token_value\":\"x\"}")]
    [InlineData("{\"authorization_mode\":\"basic\"}")]
    public void SecretLikeContent_FlagsWidenedKeys(string json) =>
        Assert.NotEmpty(SecretLikeContent.FindPaths(json));

    /// <summary>Key choices that must NOT be flagged: look-alike words, and token LIMITS (a number or boolean value).</summary>
    [Theory]
    [InlineData("{\"author\":\"jo\"}")]
    [InlineData("{\"bypass\":true}")]
    [InlineData("{\"signal\":\"x\"}")]
    [InlineData("{\"passenger\":\"x\"}")]
    [InlineData("{\"maxTokens\":5}")]
    [InlineData("{\"tokenizerEnabled\":true}")]
    public void SecretLikeContent_LeavesLookAlikeKeysAlone(string json) =>
        Assert.Empty(SecretLikeContent.FindPaths(json));

    /// <summary>A "token" key with a text value is flagged even when it looks like a limit name.</summary>
    [Fact]
    public void SecretLikeContent_TokenKeyWithTextValue_IsFlagged() =>
        Assert.NotEmpty(SecretLikeContent.FindPaths("{\"maxTokens\":\"abc\"}"));

    /// <summary>The widened value heuristics, under an innocent key: JWT, AWS access key, connection-string passwords and sig= parameters.</summary>
    [Theory]
    [InlineData("eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.c2ln")]
    [InlineData("AKIAIOSFODNN7EXAMPLE")]
    [InlineData("ASIAIOSFODNN7EXAMPLE")]
    [InlineData("Server=db;User Id=sa;Password=hunter2;")]
    [InlineData("Server=db;Pwd=hunter2")]
    [InlineData("password=hunter2")]
    [InlineData("https://acct.blob.core.windows.net/c/b?sv=2022&sig=abc%3D&se=2030")]
    [InlineData("https://x.test/p?a=1&SIG=zzz")]
    public void SecretLikeContent_FlagsWidenedValues(string value) =>
        Assert.Equal(new[] { "$.note" }, SecretLikeContent.FindPaths(JsonSerializer.Serialize(new { note = value })));

    /// <summary>Strings that merely resemble the value patterns are left alone.</summary>
    [Theory]
    [InlineData("eyJ only one.dot")]
    [InlineData("AKIAshort")]
    [InlineData("AKIAIOSFODNN7EXAMPLEXTRA")]
    [InlineData("Please reset your password at the portal")]
    [InlineData("https://x.test/p?signal=1&design=2")]
    public void SecretLikeContent_LeavesLookAlikeValuesAlone(string value) =>
        Assert.Empty(SecretLikeContent.FindPaths(JsonSerializer.Serialize(new { note = value })));

    /// <summary>Flagged and over-long path segments are masked to their first 3 characters; innocent short ones stay readable.</summary>
    [Fact]
    public void SecretLikeContent_MasksFlaggedAndLongSegments()
    {
        var longName = new string('a', 40) + "ZZZ";
        var paths = SecretLikeContent.FindPaths("{\"headers\":{\"myprivatekey_QWERTY123\":1},\"" + longName + "\":{\"note\":\"Bearer x\"}}");

        Assert.Contains("$.headers.myp…", paths);
        Assert.Contains("$.aaa….note", paths);
        Assert.DoesNotContain(paths, p => p.Contains("QWERTY") || p.Contains("ZZZ"));
    }

    /// <summary>A secret inside a property name is never echoed by the validation message; the path is masked.</summary>
    [Fact]
    public void ToolDraft_SecretKeyName_IsMaskedInTheMessage()
    {
        var ex = Assert.Throws<AgentCatalogValidationException>(() => Validation.ValidateToolDraft(
            GoodTool() with { OperationConfigJson = "{\"client_secret_9f8e7d6c5b4a\":1}" }));

        Assert.Contains("$.cli…", ex.Message);
        Assert.DoesNotContain("9f8e7d6c5b4a", ex.Message);
        Assert.DoesNotContain("client_secret", ex.Message);
    }

    /// <summary>InputSchemaJson reaches the model, so it gets both scans too, and the message names the field.</summary>
    [Theory]
    [InlineData("{\"properties\":{\"apiKey\":{\"type\":\"string\"}}}")]
    [InlineData("{\"properties\":{\"q\":{\"default\":\"Bearer abc.def\"}}}")]
    [InlineData("{\"properties\":{\"q\":{\"examples\":[\"AKIAIOSFODNN7EXAMPLE\"]}}}")]
    public void ToolDraft_SecretInInputSchema_IsRefused(string schema)
    {
        var ex = Assert.Throws<AgentCatalogValidationException>(() => Validation.ValidateToolDraft(GoodTool() with { InputSchemaJson = schema }));

        Assert.Contains("InputSchemaJson must not contain secrets", ex.Message);
        Assert.DoesNotContain("OperationConfigJson must not contain", ex.Message);
    }

    /// <summary>More than the cap of tool version ids is refused before any lookup; a lookup of none returns nothing.</summary>
    [Fact]
    public async Task ToolCatalogReader_CapsTheNumberOfIds()
    {
        var reader = new ToolCatalogReader(null!);
        var tooMany = Enumerable.Range(0, ToolCatalogReader.MaxVersionIdsPerLookup + 1).Select(_ => Guid.NewGuid()).ToArray();

        await Assert.ThrowsAsync<ArgumentException>(() => reader.GetVersionsAsync(Guid.NewGuid(), tooMany, default));
        Assert.Empty(await reader.GetVersionsAsync(Guid.NewGuid(), Array.Empty<Guid>(), default));
    }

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
        Assert.Contains("$.api…", ex.Message);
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
