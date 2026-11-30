// File: AdversarialTests.cs
// Hostile-input tests of the expression engine and calculator (build-calculate-step, Security review scope): deeply nested brackets, very long input, many lines,
// unusual Unicode digits and operators, binding values that look like expressions, hostile JSON, and random garbage. Every case must finish quickly and fail
// cleanly with a typed reason code: never a stack overflow, never an unhandled exception, never code execution. Maximum-size valid input is also run on a thread with a
// small stack to prove the engine does not lean on the thread stack.

using System.Diagnostics;
using System.Text;
using AgentPlatform.Expressions.Application;
using AgentPlatform.Expressions.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.Expressions.Tests;

/// <summary>Adversarial inputs.</summary>
public sealed class AdversarialTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(3);
    private static readonly IReadOnlyDictionary<string, BindingValue> NoBindings = new Dictionary<string, BindingValue>();

    private static ExpressionFailure Fails(string text, IReadOnlyDictionary<string, BindingValue>? bindings = null)
    {
        var watch = Stopwatch.StartNew();
        var result = ExpressionEngine.Evaluate(text, bindings ?? NoBindings);
        watch.Stop();
        Assert.True(watch.Elapsed < Bound, "took " + watch.Elapsed);
        Assert.NotNull(result.Failure);
        return result.Failure!;
    }

    /// <summary>Bracket nesting far past the limit is TooDeep, whatever its length.</summary>
    [Theory]
    [InlineData(33)]
    [InlineData(500)]
    [InlineData(990)]
    public void DeepBrackets_FailWithTooDeep(int depth)
    {
        var text = "a = " + new string('(', depth) + "1" + new string(')', depth);
        Assert.Equal(ReasonCodes.TooDeep, Fails(text).Code);
    }

    /// <summary>Very deep prefix chains and nested calls are refused cleanly too.</summary>
    [Fact]
    public void DeepPrefixAndCalls_FailWithTooDeep()
    {
        Assert.Equal(ReasonCodes.TooDeep, Fails("a = " + new string('-', 1900) + "1").Code);
        Assert.Equal(ReasonCodes.TooDeep, Fails("a = " + string.Concat(Enumerable.Repeat("not ", 400)) + "true").Code);
        Assert.Equal(ReasonCodes.TooDeep, Fails("a = " + string.Concat(Enumerable.Repeat("abs(", 300)) + "1" + new string(')', 300)).Code);
    }

    /// <summary>Very long input of every shape fails with the matching limit code, quickly.</summary>
    [Fact]
    public void VeryLongInput_FailsCleanly()
    {
        Assert.Equal(ReasonCodes.ExpressionTooLong, Fails("a = " + new string('1', 5_000_000)).Code);
        Assert.Equal(ReasonCodes.ExpressionTooLong, Fails("a = 1" + string.Concat(Enumerable.Repeat("+1", 200_000))).Code);
        Assert.Equal(ReasonCodes.ExpressionTooLong, Fails("a = \"" + new string('x', 3_000_000) + "\"").Code);
        var many = new StringBuilder();
        for (var i = 0; i < 200_000; i++)
        {
            many.Append("v").Append(i).Append(" = 1\n");
        }

        var tooMany = Fails(many.ToString());
        Assert.Equal(ReasonCodes.TooManyLines, tooMany.Code);
        Assert.Equal(51, tooMany.Line);
        Assert.Equal(ReasonCodes.TooManyLines, Fails(new string('\n', 100_000) + string.Join("\n", Enumerable.Range(0, 60).Select(i => $"v{i} = 1"))).Code);
        Assert.Equal(ReasonCodes.Syntax, Fails(new string(' ', 3_000_000) + "x").Code);
    }

    /// <summary>A text of only blanks and newlines is valid and empty (no values), and never slow.</summary>
    [Fact]
    public void OnlyBlankLines_AreAnEmptyProgram()
    {
        var watch = Stopwatch.StartNew();
        var result = ExpressionEngine.Evaluate(new string(' ', 2_000_000) + string.Concat(Enumerable.Repeat("\n \t", 100_000)), NoBindings);
        Assert.True(watch.Elapsed < Bound);
        Assert.True(result.Succeeded);
        Assert.Empty(result.Values);
    }

    /// <summary>Unusual Unicode digits, operators, brackets and spaces outside text are InvalidCharacter.</summary>
    [Theory]
    [InlineData("\u0663")]
    [InlineData("\u06f3")]
    [InlineData("\u0969")]
    [InlineData("\uff13")]
    [InlineData("\u00b2")]
    [InlineData("\u2460")]
    [InlineData("\ud835\udfd9")]
    [InlineData("\u2212")]
    [InlineData("\u2010")]
    [InlineData("\u2013")]
    [InlineData("\u2014")]
    [InlineData("\uff0b")]
    [InlineData("\uff0d")]
    [InlineData("\uff0a")]
    [InlineData("\uff0f")]
    [InlineData("\u00d7")]
    [InlineData("\u00f7")]
    [InlineData("\uff08")]
    [InlineData("\uff09")]
    [InlineData("\uff1d")]
    [InlineData("\u2260")]
    [InlineData("\u00a0")]
    [InlineData("\u200b")]
    [InlineData("\u2028")]
    [InlineData("\u3000")]
    [InlineData("\u202e")]
    [InlineData("\u0430")]
    [InlineData("\u03bf")]
    [InlineData("\ud83d\ude00")]
    [InlineData("\u0000")]
    [InlineData("\u0007")]
    [InlineData("\u007f")]
    public void UnusualCharacters_OutsideText_AreInvalidCharacter(string character)
    {
        Assert.Equal(ReasonCodes.InvalidCharacter, Fails("a = 1 " + character + " 2").Code);
        Assert.Equal(ReasonCodes.InvalidCharacter, Fails("a = " + character + "1").Code);
        Assert.Equal(ReasonCodes.InvalidCharacter, Fails("a = abs(" + character + ")").Code);
    }

    /// <summary>The same characters are harmless data inside a text literal (control characters aside).</summary>
    [Theory]
    [InlineData("\u0663\u2212\uff0b\u202e\ud83d\ude00\u00a0")]
    public void UnusualCharacters_InsideText_AreJustText(string text)
    {
        var result = ExpressionEngine.Evaluate("a = \"" + text + "\"", NoBindings);
        Assert.True(result.Succeeded);
        Assert.Equal(text, result.Values[0].Value.TextValue);
    }

    /// <summary>A binding value that looks like an expression, a binding or a definition is plain text, never evaluated.</summary>
    [Theory]
    [InlineData("1 + 2")]
    [InlineData("{{nodes.other.output.secret}}")]
    [InlineData("b = 99")]
    [InlineData("a = 1\\nb = 2")]
    [InlineData("abs(-1)")]
    [InlineData("\\\"; DROP TABLE x; --")]
    [InlineData("1/0")]
    [InlineData("sum({{r}}, \\\"A\\\")")]
    public void BindingValuesThatLookLikeExpressions_StayText(string jsonStringBody)
    {
        var calculator = new ExpressionCalculator(NullLogger<ExpressionCalculator>.Instance);
        var bindings = new Dictionary<string, string>
        {
            ["x"] = "\"" + jsonStringBody + "\"",
            ["nodes.other.output.secret"] = "\"SECRET\""
        };

        var outcome = calculator.Calculate("a = {{x}}\nb = join({{x}}, \"!\")\nc = {{x}} == {{x}}", bindings);
        Assert.True(outcome.Succeeded, outcome.Failure?.Message);
        var raw = System.Text.Json.JsonDocument.Parse("\"" + jsonStringBody + "\"").RootElement.GetString();
        Assert.Equal(raw, outcome.Values[0].Value.TextValue);
        Assert.Equal(raw + "!", outcome.Values[1].Value.TextValue);
        Assert.DoesNotContain("SECRET", outcome.OutputJson);
        Assert.Equal(3, outcome.Values.Count);
    }

    /// <summary>A text binding is never used as a number: "3" times 2 is a type mismatch.</summary>
    [Fact]
    public void NumericLookingText_IsNotANumber()
    {
        var calculator = new ExpressionCalculator(NullLogger<ExpressionCalculator>.Instance);
        var outcome = calculator.Calculate("a = {{x}} * 2", new Dictionary<string, string> { ["x"] = "\"3\"" });
        Assert.False(outcome.Succeeded);
        Assert.Equal(ReasonCodes.TypeMismatch, outcome.Failure!.Code);
    }

    /// <summary>Hostile JSON for a binding converts to a typed failure, never an exception.</summary>
    [Theory]
    [InlineData("not json", ReasonCodes.TypeMismatch)]
    [InlineData("", ReasonCodes.TypeMismatch)]
    [InlineData("{\"a\":1}", ReasonCodes.TypeMismatch)]
    [InlineData("[1,2]", ReasonCodes.TypeMismatch)]
    [InlineData("[[1]]", ReasonCodes.TypeMismatch)]
    [InlineData("null", ReasonCodes.MissingValue)]
    [InlineData("1e999999", ReasonCodes.NumberOutOfRange)]
    [InlineData("1E400", ReasonCodes.NumberOutOfRange)]
    [InlineData("-1e-400", ReasonCodes.NumberOutOfRange)]
    [InlineData("123456789012345678901234567890", ReasonCodes.NumberOutOfRange)]
    [InlineData("0.12345678901234567890123456789", ReasonCodes.NumberOutOfRange)]
    public void HostileJson_IsATypedFailure(string json, string code)
    {
        var converted = JsonValues.FromJson(json);
        Assert.Equal(code, converted.ErrorCode);
        var calculator = new ExpressionCalculator(NullLogger<ExpressionCalculator>.Instance);
        var outcome = calculator.Calculate("a = {{x}} + 1", new Dictionary<string, string> { ["x"] = json });
        Assert.False(outcome.Succeeded);
        Assert.Equal(1, outcome.Failure!.Line);
    }

    /// <summary>Deeply nested JSON (beyond the parser's depth) and a huge row count fail cleanly.</summary>
    [Fact]
    public void NestedAndHugeJson_FailCleanly()
    {
        var nested = new string('[', 5000) + new string(']', 5000);
        Assert.Equal(ReasonCodes.TypeMismatch, JsonValues.FromJson(nested).ErrorCode);
        var rows = "[" + string.Join(",", Enumerable.Repeat("{\"A\":1}", ExpressionLimits.MaxListRows + 1)) + "]";
        Assert.Equal(ReasonCodes.ListTooLarge, JsonValues.FromJson(rows).ErrorCode);
        var fine = "[" + string.Join(",", Enumerable.Repeat("{\"A\":1}", ExpressionLimits.MaxListRows)) + "]";
        Assert.Equal(ExprType.List, JsonValues.FromJson(fine).Value!.Type);
        Assert.Equal(ReasonCodes.TextTooLong, JsonValues.FromJson("\"" + new string('a', ExpressionLimits.MaxTextLength + 1) + "\"").ErrorCode);
    }

    /// <summary>Largest valid inputs run on a thread with a 256 KB stack: the engine does not depend on stack size.</summary>
    [Fact]
    public void MaximumValidInput_RunsOnASmallStack()
    {
        ExpressionFailure? failure = null;
        string? value = null;
        var worker = new Thread(
            () =>
            {
                var deep = "a = " + new string('(', 32) + "1" + new string(')', 32);
                var chain = "b = 11" + string.Concat(Enumerable.Repeat("+1", 999));
                var calls = "c = " + string.Concat(Enumerable.Repeat("abs(", 32)) + "1" + new string(')', 32);
                var hostile = "d = " + new string('(', 900) + "1" + new string(')', 900);
                var ok = ExpressionEngine.Evaluate(deep + "\n" + chain + "\n" + calls, NoBindings);
                failure = ExpressionEngine.Evaluate(hostile, NoBindings).Failure;
                value = ok.Succeeded ? ok.Values[1].Value.ToCanonicalString() : "failed";
            },
            256 * 1024);
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(20)), "evaluation did not finish");
        Assert.Equal("1010", value);
        Assert.Equal(ReasonCodes.TooDeep, failure!.Code);
    }

    /// <summary>Random garbage never throws and always returns a result quickly (seeded, so reproducible).</summary>
    [Fact]
    public void RandomGarbage_NeverThrows()
    {
        var random = new Random(20261129);
        const string alphabet = "abcdefgxyz_0123456789 \t\n\"\\{}()+-*/<>=!,.&|%^\u0663\u2212\u00a0\uff0b\ud83d\ude00";
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 20_000; i++)
        {
            var length = random.Next(0, 80);
            var builder = new StringBuilder();
            for (var c = 0; c < length; c++)
            {
                builder.Append(alphabet[random.Next(alphabet.Length)]);
            }

            var text = builder.ToString();
            var parsed = ExpressionEngine.Parse(text);
            var evaluated = ExpressionEngine.Evaluate(text, NoBindings);
            Assert.True(parsed.IsValid || evaluated.Failure is not null);
            _ = ExpressionEngine.FindBindings(text);
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "took " + watch.Elapsed);
    }

    /// <summary>Random token soup built from real tokens (a better chance of reaching the evaluator) never throws.</summary>
    [Fact]
    public void RandomTokenSoup_NeverThrows()
    {
        var random = new Random(7);
        string[] tokens = { "1", "0", "2.5", "\"t\"", "true", "false", "a", "b", "+", "-", "*", "/", "(", ")", ",", "==", "<", "and", "or", "not", "abs", "round", "sum", "join", "days", "date", "{{x}}", "{{r}}" };
        var bindings = new Dictionary<string, BindingValue>
        {
            ["x"] = BindingValue.Of(ExprValue.FromNumber(3m)),
            ["r"] = BindingValue.Of(ExprValue.FromList(new List<IReadOnlyDictionary<string, ExprValue>> { new Dictionary<string, ExprValue> { ["A"] = ExprValue.FromNumber(1m) } }))
        };
        for (var i = 0; i < 30_000; i++)
        {
            var count = random.Next(1, 14);
            var text = "a = 1\nb = " + string.Join(" ", Enumerable.Range(0, count).Select(_ => tokens[random.Next(tokens.Length)]));
            var result = ExpressionEngine.Evaluate(text, bindings);
            Assert.True(result.Succeeded || result.Failure!.Line >= 1);
        }
    }

    /// <summary>The calculator logs the line and reason code only: never the expression, a name or a value.</summary>
    [Fact]
    public void Calculator_LogsOnlyLineAndReasonCode()
    {
        var logger = new CapturingLogger();
        var calculator = new ExpressionCalculator(logger);
        var outcome = calculator.Calculate("secretName = {{x}} / 0", new Dictionary<string, string> { ["x"] = "123456.78" });
        Assert.False(outcome.Succeeded);
        var logged = string.Join("\n", logger.Messages);
        Assert.Contains("line 1", logged);
        Assert.Contains(ReasonCodes.DivisionByZero, logged);
        Assert.DoesNotContain("secretName", logged);
        Assert.DoesNotContain("123456", logged);
        Assert.DoesNotContain("{{x}}", logged);
    }

    private sealed class CapturingLogger : ILogger<ExpressionCalculator>
    {
        public List<string> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
