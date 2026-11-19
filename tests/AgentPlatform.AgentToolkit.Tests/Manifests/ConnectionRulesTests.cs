// File: ConnectionRulesTests.cs
// Tests of the pure connection rules (build-connector-framework): the base URL rule C21, the credential pointer C23 and the parameter
// evaluator C22. Revision activation, tenant isolation and the database side are tested through the real services in AgentCatalog.Tests.

using AgentPlatform.AgentToolkit.Application.Manifests;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Manifests;

/// <summary>Base URL, credential pointer and parameter rules.</summary>
public sealed class ConnectionRulesTests
{
    private static readonly BaseUrlPolicy Policy = new(false, new HashSet<int> { 443 }, host => host == "api.example.test" || host.EndsWith(".example.test", StringComparison.OrdinalIgnoreCase));

    /// <summary>C21: each unsafe base URL is refused with its own code.</summary>
    [Theory]
    [InlineData("ftp://api.example.test/", "BASE_URL_SCHEME")]
    [InlineData("https://u:p@api.example.test/", "BASE_URL_USERINFO")]
    [InlineData("https://api.example.test/?a=1", "BASE_URL_QUERY")]
    [InlineData("https://api.example.test/#x", "BASE_URL_FRAGMENT")]
    [InlineData("https://api.example.test:8080/", "BASE_URL_PORT")]
    [InlineData("https://10.0.0.1/", "BASE_URL_PRIVATE_ADDRESS")]
    [InlineData("https://[::1]/", "BASE_URL_PRIVATE_ADDRESS")]
    [InlineData("https://169.254.169.254/", "BASE_URL_PRIVATE_ADDRESS")]
    [InlineData("https://127.0.0.1/", "BASE_URL_PRIVATE_ADDRESS")]
    [InlineData("http://api.example.test/", "BASE_URL_SCHEME")]
    [InlineData("https://evil.example.org/", "BASE_URL_HOST_NOT_ALLOWED")]
    [InlineData("api.example.test", "BASE_URL_INVALID")]
    [InlineData("", "BASE_URL_INVALID")]
    public void RefusesUnsafeBaseUrls(string url, string code)
    {
        var problem = BaseUrlRule.Check(url, Policy);
        Assert.NotNull(problem);
        Assert.Equal(code, problem!.Value.Code);
    }

    /// <summary>C21: a good https URL on an allowed host and port passes; http passes only when the platform allows it and the port is listed.</summary>
    [Fact]
    public void AcceptsAllowedBaseUrls_AndHttpOnlyWhenEnabled()
    {
        Assert.Null(BaseUrlRule.Check("https://api.example.test/v1/", Policy));
        Assert.Null(BaseUrlRule.Check("https://eu.example.test", Policy));
        var insecure = new BaseUrlPolicy(true, new HashSet<int> { 443, 80 }, Policy.IsHostAllowed);
        Assert.Null(BaseUrlRule.Check("http://api.example.test/", insecure));
    }

    /// <summary>C23 and CC-F10: scope names must match the ONE shared shape, which is what the Credential Broker accepts (letters, digits, inner hyphens, at most 40; no dot or underscore).</summary>
    [Theory]
    [InlineData("invoke", true)]
    [InlineData("github-read", true)]
    [InlineData("a.b_c-1", false)]
    [InlineData("Invoke", true)]
    [InlineData("a_b", false)]
    [InlineData("a.b", false)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", false)]
    [InlineData("-x", false)]
    [InlineData("a b", false)]
    [InlineData("", false)]
    public void ScopeNameShape(string name, bool valid) => Assert.Equal(valid, CredentialPointerRule.IsValidScopeName(name));

    /// <summary>C22: parameter values are checked against the schema: type, required, enum, unknown names and secrets.</summary>
    [Fact]
    public void ParametersAreValidatedAgainstTheSchema()
    {
        const string Schema = """{"type":"object","required":["region"],"additionalProperties":false,"properties":{"region":{"type":"string","enum":["eu","us"]},"limit":{"type":"integer","maximum":10}}}""";
        Assert.Empty(ConnectionParameterEvaluator.Validate(Schema, """{"region":"eu","limit":5}"""));
        Assert.Contains(ConnectionParameterEvaluator.Validate(Schema, """{"limit":5}"""), e => e.Code == "PARAMETER_REQUIRED");
        Assert.Contains(ConnectionParameterEvaluator.Validate(Schema, """{"region":"asia"}"""), e => e.Code == "PARAMETER_ENUM");
        Assert.Contains(ConnectionParameterEvaluator.Validate(Schema, """{"region":"eu","limit":11}"""), e => e.Code == "PARAMETER_RANGE");
        Assert.Contains(ConnectionParameterEvaluator.Validate(Schema, """{"region":"eu","other":1}"""), e => e.Code == "PARAMETER_UNKNOWN");
        Assert.Contains(ConnectionParameterEvaluator.Validate(Schema, """{"region":"eu","limit":"x"}"""), e => e.Code == "PARAMETER_TYPE");
        var secret = ConnectionParameterEvaluator.Validate("""{"type":"object"}""", """{"password":"hunter2-secret"}""");
        Assert.Contains(secret, e => e.Code == "LITERAL_SECRET");
        Assert.DoesNotContain("hunter2", string.Join(" ", secret.Select(e => e.Path + e.Message)), StringComparison.Ordinal);
    }
}
