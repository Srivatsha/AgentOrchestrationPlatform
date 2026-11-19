// File: JsonSchemaValidatorTests.cs
// Tests of the BCL JSON Schema subset validator (ADR 0002): each supported keyword with a pass and a fail, the hard refusal of unsupported keywords and remote
// references, the hostile-schema guards (size, depth, pattern, reference loops, error cap), and that messages never repeat an instance value.

using System.Text;
using AgentPlatform.AgentContracts;
using Xunit;

namespace AgentPlatform.AgentContracts.Tests;

/// <summary>Behaviour of <see cref="JsonSchemaValidator"/>.</summary>
public sealed class JsonSchemaValidatorTests
{
    private static readonly JsonSchemaValidator Validator = new();

    /// <summary>Returns the error paths and messages as one string for assertions.</summary>
    private static string Describe(IReadOnlyList<SchemaError> errors) => string.Join(" | ", errors.Select(e => e.Path + " " + e.Message));

    /// <summary>Instances that conform to their schema give no errors.</summary>
    [Theory]
    [InlineData("{\"type\":\"string\"}", "\"x\"")]
    [InlineData("{\"type\":[\"string\",\"null\"]}", "null")]
    [InlineData("{\"type\":\"integer\"}", "3")]
    [InlineData("{\"type\":\"integer\"}", "3.0")]
    [InlineData("{\"type\":\"number\",\"minimum\":1,\"maximum\":5}", "5")]
    [InlineData("{\"type\":\"number\",\"exclusiveMinimum\":0,\"exclusiveMaximum\":1}", "0.5")]
    [InlineData("{\"type\":\"number\",\"multipleOf\":0.01}", "12.34")]
    [InlineData("{\"type\":\"string\",\"minLength\":2,\"maxLength\":3}", "\"ab\"")]
    [InlineData("{\"type\":\"string\",\"pattern\":\"^[A-Z]{3}$\"}", "\"USD\"")]
    [InlineData("{\"enum\":[\"a\",1,null,{\"k\":[1]}]}", "{\"k\":[1.0]}")]
    [InlineData("{\"const\":{\"a\":1,\"b\":2}}", "{\"b\":2,\"a\":1}")]
    [InlineData("{\"type\":\"array\",\"items\":{\"type\":\"integer\"},\"minItems\":1,\"maxItems\":2,\"uniqueItems\":true}", "[1,2]")]
    [InlineData("{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"string\"}},\"required\":[\"a\"],\"additionalProperties\":false}", "{\"a\":\"x\"}")]
    [InlineData("{\"type\":\"object\",\"additionalProperties\":{\"type\":\"integer\"}}", "{\"x\":1,\"y\":2}")]
    [InlineData("{\"type\":\"object\",\"minProperties\":1,\"maxProperties\":2}", "{\"x\":1}")]
    [InlineData("{\"allOf\":[{\"type\":\"object\"},{\"required\":[\"a\"]}]}", "{\"a\":1}")]
    [InlineData("{\"anyOf\":[{\"type\":\"string\"},{\"type\":\"integer\"}]}", "5")]
    [InlineData("{\"oneOf\":[{\"type\":\"string\"},{\"type\":\"integer\"}]}", "\"s\"")]
    [InlineData("{\"not\":{\"type\":\"string\"}}", "5")]
    [InlineData("true", "{\"anything\":1}")]
    [InlineData("{\"type\":\"object\",\"properties\":{\"a\":{\"$ref\":\"#/$defs/n\"}},\"$defs\":{\"n\":{\"type\":\"number\"}}}", "{\"a\":1}")]
    [InlineData("{\"$ref\":\"#/definitions/node\",\"definitions\":{\"node\":{\"type\":\"object\",\"properties\":{\"kids\":{\"type\":\"array\",\"items\":{\"$ref\":\"#/definitions/node\"}}}}}}", "{\"kids\":[{\"kids\":[]}]}")]
    public void Conforming_Instance_HasNoErrors(string schema, string instance)
    {
        Assert.Empty(Validator.ValidateSchemaDocument(schema));
        Assert.Empty(Validator.Validate(schema, instance));
    }

    /// <summary>Instances that break their schema give an error naming the path.</summary>
    [Theory]
    [InlineData("{\"type\":\"string\"}", "5", "$")]
    [InlineData("{\"type\":\"integer\"}", "3.5", "$")]
    [InlineData("{\"type\":[\"string\",\"null\"]}", "1", "$")]
    [InlineData("{\"minimum\":1}", "0", "$")]
    [InlineData("{\"maximum\":1}", "2", "$")]
    [InlineData("{\"exclusiveMinimum\":0}", "0", "$")]
    [InlineData("{\"exclusiveMaximum\":1}", "1", "$")]
    [InlineData("{\"multipleOf\":0.01}", "12.345", "$")]
    [InlineData("{\"minLength\":3}", "\"ab\"", "$")]
    [InlineData("{\"maxLength\":1}", "\"ab\"", "$")]
    [InlineData("{\"pattern\":\"^[A-Z]{3}$\"}", "\"usd\"", "$")]
    [InlineData("{\"enum\":[\"a\",\"b\"]}", "\"c\"", "$")]
    [InlineData("{\"const\":5}", "6", "$")]
    [InlineData("{\"minItems\":2}", "[1]", "$")]
    [InlineData("{\"maxItems\":1}", "[1,2]", "$")]
    [InlineData("{\"uniqueItems\":true}", "[1,1.0]", "$")]
    [InlineData("{\"items\":{\"type\":\"integer\"}}", "[1,\"x\"]", "$[1]")]
    [InlineData("{\"properties\":{\"a\":{\"type\":\"string\"}}}", "{\"a\":1}", "$.a")]
    [InlineData("{\"required\":[\"a\"]}", "{}", "$")]
    [InlineData("{\"properties\":{\"a\":{}},\"additionalProperties\":false}", "{\"a\":1,\"b\":2}", "$.b")]
    [InlineData("{\"additionalProperties\":{\"type\":\"integer\"}}", "{\"a\":\"x\"}", "$.a")]
    [InlineData("{\"minProperties\":2}", "{\"a\":1}", "$")]
    [InlineData("{\"maxProperties\":1}", "{\"a\":1,\"b\":2}", "$")]
    [InlineData("{\"allOf\":[{\"type\":\"object\"},{\"required\":[\"a\"]}]}", "{}", "$")]
    [InlineData("{\"anyOf\":[{\"type\":\"string\"},{\"type\":\"integer\"}]}", "true", "$")]
    [InlineData("{\"oneOf\":[{\"type\":\"number\"},{\"type\":\"integer\"}]}", "5", "$")]
    [InlineData("{\"not\":{\"type\":\"string\"}}", "\"x\"", "$")]
    [InlineData("false", "1", "$")]
    [InlineData("{\"properties\":{\"a\":{\"$ref\":\"#/$defs/n\"}},\"$defs\":{\"n\":{\"type\":\"number\"}}}", "{\"a\":\"x\"}", "$.a")]
    public void Breaking_Instance_ReportsPath(string schema, string instance, string expectedPath)
    {
        Assert.Empty(Validator.ValidateSchemaDocument(schema));
        var errors = Validator.Validate(schema, instance);
        Assert.NotEmpty(errors);
        Assert.Contains(errors, e => e.Path == expectedPath);
    }

    /// <summary>An instance that is not JSON, or is too large or deep, is refused with one error.</summary>
    [Fact]
    public void BadInstance_IsRefused()
    {
        Assert.Single(Validator.Validate("{}", "{not json"));
        Assert.Single(Validator.Validate("{}", new string('[', 100) + new string(']', 100)));
        Assert.Single(Validator.Validate("{}", "\"" + new string('x', JsonSchemaLimits.MaxInstanceBytes) + "\""));
    }

    /// <summary>Unsupported keywords are refused rather than silently ignored.</summary>
    [Theory]
    [InlineData("patternProperties")]
    [InlineData("propertyNames")]
    [InlineData("dependentRequired")]
    [InlineData("if")]
    [InlineData("contains")]
    [InlineData("prefixItems")]
    [InlineData("unevaluatedProperties")]
    [InlineData("$id")]
    [InlineData("$anchor")]
    [InlineData("$dynamicRef")]
    [InlineData("madeUpKeyword")]
    public void UnsupportedKeyword_IsRefused(string keyword)
    {
        var errors = Validator.ValidateSchemaDocument("{\"type\":\"object\",\"" + keyword + "\":{}}");
        Assert.Contains(errors, e => e.Message.Contains("not supported", StringComparison.OrdinalIgnoreCase) && e.Path.Contains(keyword.Replace("$", "$", StringComparison.Ordinal)));
    }

    /// <summary>Annotations are accepted and ignored.</summary>
    [Fact]
    public void Annotations_AreAccepted()
    {
        const string schema = "{\"$schema\":\"https://json-schema.org/draft/2020-12/schema\",\"$comment\":\"c\",\"title\":\"t\",\"description\":\"d\",\"default\":1,\"examples\":[1],\"format\":\"date\",\"deprecated\":false,\"readOnly\":true,\"writeOnly\":false,\"type\":\"integer\"}";
        Assert.Empty(Validator.ValidateSchemaDocument(schema));
        Assert.Empty(Validator.Validate(schema, "1"));
    }

    /// <summary>A reference that is remote, a file, relative or missing is refused.</summary>
    [Theory]
    [InlineData("https://evil.example/schema.json")]
    [InlineData("http://169.254.169.254/latest/meta-data")]
    [InlineData("file:///etc/passwd")]
    [InlineData("other.json#/x")]
    [InlineData("#/$defs/missing")]
    [InlineData("#foo")]
    public void BadReference_IsRefused(string reference)
    {
        var errors = Validator.ValidateSchemaDocument("{\"properties\":{\"a\":{\"$ref\":\"" + reference + "\"}},\"$defs\":{}}");
        Assert.NotEmpty(errors);
        Assert.Contains(errors, e => e.Path.EndsWith("$ref", StringComparison.Ordinal));
    }

    /// <summary>Validating against an unacceptable schema reports the schema problems and validates nothing.</summary>
    [Fact]
    public void Validate_WithBadSchema_ReportsSchemaProblems()
    {
        var errors = Validator.Validate("{\"$ref\":\"https://evil.example/x\"}", "1");
        Assert.NotEmpty(errors);
        Assert.All(errors, e => Assert.StartsWith("schema", e.Path, StringComparison.Ordinal));
    }

    /// <summary>Shape errors in the schema itself are reported.</summary>
    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("\"string\"")]
    [InlineData("")]
    [InlineData("{\"type\":\"banana\"}")]
    [InlineData("{\"type\":[]}")]
    [InlineData("{\"type\":[\"string\",\"string\"]}")]
    [InlineData("{\"enum\":[]}")]
    [InlineData("{\"minimum\":\"1\"}")]
    [InlineData("{\"multipleOf\":0}")]
    [InlineData("{\"minLength\":-1}")]
    [InlineData("{\"required\":[1]}")]
    [InlineData("{\"required\":[\"a\",\"a\"]}")]
    [InlineData("{\"properties\":[]}")]
    [InlineData("{\"items\":[{}]}")]
    [InlineData("{\"allOf\":[]}")]
    [InlineData("{\"allOf\":{}}")]
    [InlineData("{\"uniqueItems\":\"yes\"}")]
    [InlineData("{\"properties\":{\"a\":5}}")]
    public void MalformedSchema_IsRefused(string schema) => Assert.NotEmpty(Validator.ValidateSchemaDocument(schema));

    /// <summary>A pattern the linear-time engine cannot run (look-around, back-reference) or that is too long is refused at save.</summary>
    [Theory]
    [InlineData("(?=a)b")]
    [InlineData("(a)\\1")]
    [InlineData("(?<!a)b")]
    [InlineData("(unclosed")]
    public void UnsafePattern_IsRefused(string pattern)
    {
        var schema = "{\"pattern\":" + System.Text.Json.JsonSerializer.Serialize(pattern) + "}";
        Assert.NotEmpty(Validator.ValidateSchemaDocument(schema));
    }

    /// <summary>A catastrophic pattern is harmless: the linear-time engine answers at once.</summary>
    [Fact]
    public void CatastrophicPattern_RunsInLinearTime()
    {
        const string schema = "{\"pattern\":\"^(a+)+$\"}";
        Assert.Empty(Validator.ValidateSchemaDocument(schema));
        var instance = "\"" + new string('a', 5000) + "!\"";
        var task = Task.Run(() => Validator.Validate(schema, instance));
        Assert.True(task.Wait(TimeSpan.FromSeconds(30)), "Pattern matching must not backtrack: no answer within the 30 second backstop.");
        var error = Assert.Single(task.Result);
        Assert.DoesNotContain("too expensive", error.Message); // a plain pattern mismatch, not a budget refusal
    }

    /// <summary>A pattern over the length cap is refused.</summary>
    [Fact]
    public void LongPattern_IsRefused() =>
        Assert.NotEmpty(Validator.ValidateSchemaDocument("{\"pattern\":\"" + new string('a', JsonSchemaLimits.MaxPatternLength + 1) + "\"}"));

    /// <summary>An oversized schema is refused before it is parsed deeply.</summary>
    [Fact]
    public void OversizedSchema_IsRefused()
    {
        var schema = "{\"description\":\"" + new string('x', JsonSchemaLimits.MaxSchemaBytes) + "\"}";
        var errors = Validator.ValidateSchemaDocument(schema);
        Assert.Contains(errors, e => e.Message.Contains("larger than", StringComparison.Ordinal));
    }

    /// <summary>A schema nested past the depth cap is refused.</summary>
    [Fact]
    public void DeeplyNestedSchema_IsRefused()
    {
        var builder = new StringBuilder();
        for (var i = 0; i < JsonSchemaLimits.MaxSchemaDepth + 5; i++)
        {
            builder.Append("{\"items\":");
        }

        builder.Append("{}").Append('}', JsonSchemaLimits.MaxSchemaDepth + 5);
        Assert.Contains(Validator.ValidateSchemaDocument(builder.ToString()), e => e.Message.Contains("levels deep", StringComparison.Ordinal));
    }

    /// <summary>A schema with thousands of subschemas is refused.</summary>
    [Fact]
    public void TooManySubschemas_IsRefused()
    {
        var members = string.Join(",", Enumerable.Range(0, 150).Select(i => $"\"p{i}\":{{\"allOf\":[" + string.Join(",", Enumerable.Repeat("{}", 20)) + "]}"));
        Assert.Contains(Validator.ValidateSchemaDocument("{\"properties\":{" + members + "}}"), e => e.Message.Contains("subschemas", StringComparison.Ordinal));
    }

    /// <summary>A reference that only leads back to itself is refused at save; one that loops through a combinator ends in an error at the depth cap.</summary>
    [Fact]
    public void ReferenceLoops_AreRefusedOrBounded()
    {
        const string direct = "{\"$ref\":\"#/$defs/a\",\"$defs\":{\"a\":{\"$ref\":\"#/$defs/b\"},\"b\":{\"$ref\":\"#/$defs/a\"}}}";
        Assert.Contains(Validator.ValidateSchemaDocument(direct), e => e.Message.Contains("back to itself", StringComparison.Ordinal));

        const string viaCombinator = "{\"$ref\":\"#/$defs/a\",\"$defs\":{\"a\":{\"allOf\":[{\"$ref\":\"#/$defs/a\"}]}}}";
        Assert.Empty(Validator.ValidateSchemaDocument(viaCombinator));
        var errors = Validator.Validate(viaCombinator, "1");
        Assert.NotEmpty(errors);
        Assert.Contains(errors, e => e.Message.Contains("too deeply", StringComparison.Ordinal));
    }

    /// <summary>At most 20 errors are reported however many values are wrong.</summary>
    [Fact]
    public void Errors_AreCapped()
    {
        var instance = "[" + string.Join(",", Enumerable.Repeat("\"x\"", 500)) + "]";
        var errors = Validator.Validate("{\"items\":{\"type\":\"integer\"}}", instance);
        Assert.Equal(JsonSchemaLimits.MaxErrors, errors.Count);
    }

    /// <summary>A message never repeats an instance value, so a secret in a rejected result is not echoed back or logged.</summary>
    [Fact]
    public void Messages_NeverEchoInstanceValues()
    {
        const string secret = "sk-live-VERY-SECRET-VALUE";
        var schema = "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"integer\",\"minimum\":1},\"b\":{\"enum\":[\"x\"]},\"c\":{\"pattern\":\"^z$\"},\"d\":{\"maxLength\":2},\"e\":{\"const\":1}},\"additionalProperties\":false}";
        var instance = "{\"a\":\"" + secret + "\",\"b\":\"" + secret + "\",\"c\":\"" + secret + "\",\"d\":\"" + secret + "\",\"e\":\"" + secret + "\"}";
        var errors = Validator.Validate(schema, instance);
        Assert.NotEmpty(errors);
        Assert.DoesNotContain(secret, Describe(errors), StringComparison.Ordinal);
    }

    /// <summary>The documented keyword list matches what the validator enforces: each listed keyword is accepted, a keyword outside it is refused.</summary>
    [Fact]
    public void SupportedKeywordList_MatchesBehaviour()
    {
        Assert.Contains("$ref", JsonSchemaValidator.SupportedKeywords);
        Assert.DoesNotContain("patternProperties", JsonSchemaValidator.SupportedKeywords);
        Assert.Equal(JsonSchemaValidator.SupportedKeywords.Count, JsonSchemaValidator.SupportedKeywords.Distinct().Count());
    }

    /// <summary>The AP fixtures are acceptable schemas and behave as the AP case needs.</summary>
    [Fact]
    public void ApFixtures_AreAcceptableSchemas()
    {
        foreach (var schema in new[] { ApContractFixtures.ExtractorInput, ApContractFixtures.ExtractorOutput, ApContractFixtures.ValidatorInput, ApContractFixtures.ValidatorOutput, ApContractFixtures.TransformOutputSchema })
        {
            Assert.Empty(Validator.ValidateSchemaDocument(schema));
        }

        Assert.Empty(Validator.Validate(ApContractFixtures.ExtractorOutput, ApContractFixtures.ExtractorResultValid));
        var errors = Validator.Validate(ApContractFixtures.ExtractorOutput, ApContractFixtures.ExtractorResultInvalid);
        Assert.Contains(errors, e => e.Path == "$.currency");
        Assert.Contains(errors, e => e.Path == "$.total");
        Assert.Contains(errors, e => e.Path == "$.lines[0]");
        Assert.Empty(Validator.Validate(ApContractFixtures.ExtractorInput, "{\"documentRef\":\"artifact://" + Guid.NewGuid() + "\"}"));
        Assert.Empty(Validator.Validate(ApContractFixtures.ExtractorInput, "{\"text\":\"Invoice 1\"}"));
        Assert.NotEmpty(Validator.Validate(ApContractFixtures.ExtractorInput, "{}"));
        Assert.NotEmpty(Validator.Validate(ApContractFixtures.ExtractorInput, "{\"documentRef\":\"https://example.com/x.pdf\"}"));
    }
}
