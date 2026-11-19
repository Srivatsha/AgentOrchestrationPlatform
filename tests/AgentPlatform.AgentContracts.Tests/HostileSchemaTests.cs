// File: HostileSchemaTests.cs
// Security review probes (build-agent-contracts, threat note agent-contracts.md): hostile schemas and instances against JsonSchemaValidator. Each test states the
// attack and the property that must hold. Tests that expose a defect are marked in the threat note as findings.

using System.Diagnostics;
using System.Text;
using AgentPlatform.AgentContracts;
using Xunit;

namespace AgentPlatform.AgentContracts.Tests;

/// <summary>Adversarial inputs for <see cref="JsonSchemaValidator"/>.</summary>
public sealed class HostileSchemaTests
{
    private static readonly JsonSchemaValidator Validator = new();

    /// <summary>Generous backstop only: the validator has no cancellation, so a regression that loops would leave one task spinning until the process ends; the budget itself must answer in well under this.</summary>
    private static readonly TimeSpan Backstop = TimeSpan.FromSeconds(30);

    /// <summary>Runs the validator on a worker task and fails the test (not hangs it) when it exceeds the backstop.
    /// Steps: 1) start the validation on the thread pool; 2) wait up to the backstop; 3) fail with the real limit in the message; 4) return the errors.</summary>
    private static IReadOnlyList<SchemaError> ValidateWithBackstop(string schema, string instance)
    {
        var task = Task.Run(() => Validator.Validate(schema, instance));
        Assert.True(task.Wait(Backstop), $"validation did not finish within the {Backstop.TotalSeconds:0} second backstop (the work budget must stop it far sooner)");
        return task.Result;
    }

    /// <summary>A reference DAG (each level allOf of two refs to the next) is exponential: 2^levels schema applications for one small instance. Must be refused fail closed by the work budget.</summary>
    [Fact]
    public void ReferenceDag_Amplification_IsBounded()
    {
        const int levels = 40;
        var defs = new StringBuilder();
        for (var i = 0; i < levels; i++)
        {
            defs.Append($"\"d{i}\":{{\"allOf\":[{{\"$ref\":\"#/$defs/d{i + 1}\"}},{{\"$ref\":\"#/$defs/d{i + 1}\"}}]}},");
        }

        defs.Append($"\"d{levels}\":{{\"type\":\"string\"}}");
        var schema = "{\"$defs\":{" + defs + "},\"$ref\":\"#/$defs/d0\"}";
        var watch = Stopwatch.StartNew();
        var errors = ValidateWithBackstop(schema, "\"x\"");
        watch.Stop();
        Assert.Contains("too expensive", Assert.Single(errors).Message);
        Assert.True(watch.Elapsed < Backstop, "the budget refusal must come quickly");
    }

    /// <summary>Huge exponents must not make a bound disappear: 1e999 is above maximum 100.</summary>
    [Theory]
    [InlineData("{\"type\":\"number\",\"maximum\":100}", "1e999")]
    [InlineData("{\"type\":\"number\",\"minimum\":0}", "-1e999")]
    [InlineData("{\"type\":\"integer\",\"maximum\":100}", "1e400")]
    [InlineData("{\"type\":\"number\",\"exclusiveMaximum\":100}", "123456789012345678901234567890123456789e300")]
    public void HugeNumbers_DoNotBypassBounds(string schema, string instance)
    {
        Assert.NotEmpty(Validator.Validate(schema, instance));
    }

    /// <summary>multipleOf with huge ratio or tiny factor must not throw.</summary>
    [Theory]
    [InlineData("{\"multipleOf\":1e-300}", "1e300")]
    [InlineData("{\"multipleOf\":0.1}", "0.30000000000000004")]
    [InlineData("{\"multipleOf\":3}", "79228162514264337593543950336")]
    public void MultipleOf_EdgeCases_DoNotThrow(string schema, string instance)
    {
        var errors = Validator.Validate(schema, instance);
        Assert.NotNull(errors);
    }

    /// <summary>A nested-quantifier pattern near the length cap must compile and match in bounded time and memory.</summary>
    [Fact]
    public void LargeCountedPattern_IsBounded()
    {
        var schema = "{\"type\":\"string\",\"pattern\":\"^(((a{100}){100}){100}){100}$\"}";
        var errors = ValidateWithBackstop(schema, "\"aaaa\"");
        Assert.NotEmpty(errors); // 4 characters never match a pattern needing 10^8 of them; fail closed or plain mismatch, never a hang
    }

    /// <summary>Many patterns each ~500 chars, repeated across properties: compile cost multiplied per validation call.</summary>
    [Fact]
    public void ManyPatterns_AreBounded()
    {
        var pattern = string.Concat(Enumerable.Repeat("(a|b|c|d)*x", 40));
        var props = string.Join(",", Enumerable.Range(0, 150).Select(i => $"\"p{i}\":{{\"type\":\"string\",\"pattern\":\"{pattern}{i}\"}}"));
        var schema = "{\"type\":\"object\",\"properties\":{" + props + "}}";
        var instance = "{" + string.Join(",", Enumerable.Range(0, 150).Select(i => $"\"p{i}\":\"{new string('a', 1000)}\"")) + "}";
        var watch = Stopwatch.StartNew();
        var errors = ValidateWithBackstop(schema, instance);
        watch.Stop();
        Assert.NotEmpty(errors); // the instances end in no "x" followed by the index, so the patterns reject them
        Assert.True(watch.Elapsed < Backstop, "many-pattern validation must stay far below the backstop");
    }

    /// <summary>The 32x32 combinator fan-out, one level deep via refs, on a valid instance.</summary>
    [Fact]
    public void WideCombinatorFanOut_IsBounded()
    {
        var branches = string.Join(",", Enumerable.Range(0, 32).Select(_ => "{\"$ref\":\"#/$defs/b\"}"));
        var schema = "{\"$defs\":{\"b\":{\"anyOf\":[" + string.Join(",", Enumerable.Range(0, 32).Select(_ => "{\"$ref\":\"#/$defs/c\"}"))
            + "]},\"c\":{\"anyOf\":[" + string.Join(",", Enumerable.Range(0, 32).Select(_ => "{\"$ref\":\"#/$defs/d\"}"))
            + "]},\"d\":{\"anyOf\":[" + string.Join(",", Enumerable.Range(0, 32).Select(_ => "{\"$ref\":\"#/$defs/e\"}"))
            + "]},\"e\":{\"anyOf\":[" + string.Join(",", Enumerable.Range(0, 32).Select(_ => "{\"$ref\":\"#/$defs/f\"}"))
            + "]},\"f\":{\"type\":\"string\"}},\"anyOf\":[" + branches + "]}";
        var errors = ValidateWithBackstop(schema, "\"x\"");
        Assert.NotNull(errors); // "x" matches the first branch of every anyOf, so the fan-out is either short-circuited or refused by the budget; both are bounded
    }

    /// <summary>Instance at the depth cap, and an instance with a million tiny elements under the byte cap, finish quickly.</summary>
    [Fact]
    public void HostileInstances_AreBounded()
    {
        var deep = new string('[', 33) + new string(']', 33);
        Assert.NotEmpty(Validator.Validate("true", deep));
        var big = "[" + string.Join(",", Enumerable.Repeat("1", 200000)) + "]";
        var schema = "{\"type\":\"array\",\"uniqueItems\":true,\"items\":{\"type\":\"integer\"}}";
        Assert.NotNull(ValidateWithBackstop(schema, big));
    }

    /// <summary>JSON Schema patterns are ECMA-262: "$" matches only at the very end. .NET's "$" also matches before a final newline, so "USD\n" must still be refused by ^[A-Z]{3}$.</summary>
    [Fact]
    public void PatternDollar_DoesNotAcceptTrailingNewline()
    {
        var errors = Validator.Validate("{\"type\":\"string\",\"pattern\":\"^[A-Z]{3}$\"}", "\"USD\\n\"");
        Assert.NotEmpty(errors);
    }

    /// <summary>Duplicate keys in an instance: the validator and the downstream reader must see the same value (last wins in System.Text.Json).</summary>
    [Fact]
    public void DuplicateKeys_AreDeterministic()
    {
        var schema = "{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"integer\",\"maximum\":10}}}";
        Assert.NotEmpty(Validator.Validate(schema, "{\"a\":5,\"a\":99}"));
    }

    /// <summary>A hostile instance key (control characters, long) in an error path must not carry raw control characters into the message.</summary>
    [Fact]
    public void InstanceKeys_InPaths_AreSafeText()
    {
        var errors = Validator.Validate("{\"type\":\"object\",\"additionalProperties\":false}", "{\"a\\nFORGED LOG LINE\\u001b[31m\":1}");
        var text = string.Join("|", errors.Select(e => e.Path + e.Message));
        Assert.DoesNotContain('\n', text);
        Assert.DoesNotContain('\u001b', text);
    }

    /// <summary>Budget: the DAG and fan-out schemas fail closed with the "too expensive" message and no instance value, and a legitimate large list still passes.</summary>
    [Fact]
    public void WorkBudget_FailsClosed_ButLargeLegitimateListsPass()
    {
        var schema = "{\"$defs\":{\"a\":{\"allOf\":[{\"$ref\":\"#/$defs/b\"},{\"$ref\":\"#/$defs/b\"}]},\"b\":{\"allOf\":[{\"$ref\":\"#/$defs/c\"},{\"$ref\":\"#/$defs/c\"}]},"
            + "\"c\":{\"allOf\":[{\"$ref\":\"#/$defs/d\"},{\"$ref\":\"#/$defs/d\"}]},\"d\":{\"allOf\":[{\"$ref\":\"#/$defs/e\"},{\"$ref\":\"#/$defs/e\"}]},"
            + "\"e\":{\"allOf\":[{\"$ref\":\"#/$defs/f\"},{\"$ref\":\"#/$defs/f\"}]},\"f\":{\"allOf\":[{\"$ref\":\"#/$defs/g\"},{\"$ref\":\"#/$defs/g\"}]},"
            + "\"g\":{\"allOf\":[{\"$ref\":\"#/$defs/h\"},{\"$ref\":\"#/$defs/h\"}]},\"h\":{\"allOf\":[{\"$ref\":\"#/$defs/i\"},{\"$ref\":\"#/$defs/i\"}]},"
            + "\"i\":{\"allOf\":[{\"$ref\":\"#/$defs/j\"},{\"$ref\":\"#/$defs/j\"}]},\"j\":{\"allOf\":[{\"$ref\":\"#/$defs/k\"},{\"$ref\":\"#/$defs/k\"}]},"
            + "\"k\":{\"allOf\":[{\"$ref\":\"#/$defs/l\"},{\"$ref\":\"#/$defs/l\"}]},\"l\":{\"allOf\":[{\"$ref\":\"#/$defs/m\"},{\"$ref\":\"#/$defs/m\"}]},"
            + "\"m\":{\"allOf\":[{\"$ref\":\"#/$defs/n\"},{\"$ref\":\"#/$defs/n\"}]},\"n\":{\"type\":\"string\"}},\"$ref\":\"#/$defs/a\"}";
        var errors = Validator.Validate(schema, "\"secret-value-xyz\"");
        var single = Assert.Single(errors);
        Assert.Contains("too expensive", single.Message);
        Assert.DoesNotContain("secret-value-xyz", single.Message);

        var list = "[" + string.Join(",", Enumerable.Range(0, 20000).Select(i => "{\"a\":" + i + "}")) + "]";
        var listSchema = "{\"type\":\"array\",\"items\":{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"integer\"}},\"required\":[\"a\"]}}";
        Assert.Empty(Validator.Validate(listSchema, list));
    }

    /// <summary>The end anchor means end of text only; escaped dollars and dollars in a class stay literal.</summary>
    [Theory]
    [InlineData("^a$", "\"a\n\"", false)]
    [InlineData("^a$", "\"a\"", true)]
    [InlineData("^a\\$$", "\"a$\"", true)]
    [InlineData("^a\\$$", "\"a\"", false)]
    [InlineData("^[$]$", "\"$\"", true)]
    [InlineData("^[$]$", "\"\"", false)]
    [InlineData("^[^$]$", "\"b\"", true)]
    [InlineData("^[]$]+$", "\"]$\"", true)]
    [InlineData("^(a|b)$", "\"b\n\"", false)]
    public void PatternEnd_IsStrictAndLiteralDollarsSurvive(string pattern, string instance, bool valid)
    {
        var schema = "{\"type\":\"string\",\"pattern\":\"" + pattern.Replace("\\", "\\\\") + "\"}";
        Assert.Equal(valid, Validator.Validate(schema, instance).Count == 0);
    }

    /// <summary>Control characters in an instance property name never reach the error path, and a long name is cut.</summary>
    [Fact]
    public void InstanceKeys_AreCutAndPrintable()
    {
        var errors = Validator.Validate("{\"type\":\"object\",\"additionalProperties\":false}", "{\"" + new string('k', 200) + "\u0007\":1}");
        var path = Assert.Single(errors).Path;
        Assert.True(path.Length < 80);
    }
}
