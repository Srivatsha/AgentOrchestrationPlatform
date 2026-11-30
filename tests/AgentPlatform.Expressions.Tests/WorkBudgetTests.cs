// File: WorkBudgetTests.cs
// Security review S1, S2, S3 and QA Q3 to Q5 for the expression engine (build-calculate-step): the per-evaluation work budget (CPU-heavy shapes finish fast or fail with
// TooMuchWork), the linear-time number parser (huge numbers are refused before any big-integer work), and lone UTF-16 surrogates in bound JSON (a typed failure, never an
// exception). Time bounds are deliberately generous (several times the measured time) so the tests are not flaky; the numbers are about 10x below the asserted bounds.

using System.Diagnostics;
using System.Text;
using AgentPlatform.Expressions.Application;
using AgentPlatform.Expressions.Domain;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace AgentPlatform.Expressions.Tests;

/// <summary>The work budget, the number parser limits and the lone-surrogate handling.</summary>
public sealed class WorkBudgetTests
{
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(5);
    private readonly ITestOutputHelper _output;

    /// <summary>Creates the test class.</summary>
    /// <param name="output">The test output.</param>
    public WorkBudgetTests(ITestOutputHelper output) => _output = output;

    /// <summary>Builds a list binding of identical rows through the JSON bridge.</summary>
    /// <param name="count">The number of rows.</param>
    /// <param name="json">One row's JSON.</param>
    /// <returns>The list binding.</returns>
    private static BindingValue Rows(int count, string json = "{\"a\":1,\"b\":1}")
    {
        var builder = new StringBuilder("[");
        for (var i = 0; i < count; i++)
        {
            builder.Append(i == 0 ? string.Empty : ",").Append(json);
        }

        return JsonValues.FromJson(builder.Append(']').ToString());
    }

    /// <summary>Builds <paramref name="count"/> lines named x1 to xN, each with the expression the function returns for its number.</summary>
    /// <param name="count">The number of lines.</param>
    /// <param name="line">The expression for line i.</param>
    /// <returns>The step text.</returns>
    private static string Lines(int count, Func<int, string> line) => string.Join("\n", Enumerable.Range(1, count).Select(i => "x" + i + " = " + line(i)));

    /// <summary>Evaluates a step text, timing it and writing the outcome to the test output.</summary>
    /// <param name="text">The step text.</param>
    /// <param name="bindings">The bindings.</param>
    /// <returns>The result and the elapsed time.</returns>
    private (EvaluationResult Result, TimeSpan Elapsed) Run(string text, Dictionary<string, BindingValue> bindings)
    {
        var watch = Stopwatch.StartNew();
        var result = ExpressionEngine.Evaluate(text, bindings);
        watch.Stop();
        _output.WriteLine($"{watch.ElapsedMilliseconds} ms, {(result.Failure is null ? "ok" : result.Failure.Code + " line " + result.Failure.Line)}");
        return (result, watch.Elapsed);
    }

    /// <summary>The reported worst case (10,000 rows, 50 lines of 490 multiplications each inside Sum) is stopped by the work budget, fast.</summary>
    [Fact]
    public void WorstCase_RepeatedMultiplication_FailsWithTooMuchWork_Quickly()
    {
        var term = string.Join("*", Enumerable.Repeat("r.a", 490));
        var bindings = new Dictionary<string, BindingValue> { ["L"] = Rows(10_000) };
        var (result, elapsed) = Run(Lines(50, _ => "{{L}}.Sum(r => " + term + ")"), bindings);
        Assert.Equal(ReasonCodes.TooMuchWork, result.Failure!.Code);
        Assert.Equal(1, result.Failure.Line);
        Assert.True(elapsed < Generous, "took " + elapsed);
    }

    /// <summary>The same shape with divisions (the slowest operation) is stopped just as fast.</summary>
    [Fact]
    public void WorstCase_RepeatedDivision_FailsWithTooMuchWork_Quickly()
    {
        var term = "r.b" + string.Concat(Enumerable.Repeat("/r.a", 400));
        var bindings = new Dictionary<string, BindingValue> { ["L"] = Rows(10_000) };
        var (result, elapsed) = Run(Lines(50, _ => "{{L}}.Sum(r => " + term + ")"), bindings);
        Assert.Equal(ReasonCodes.TooMuchWork, result.Failure!.Code);
        Assert.True(elapsed < Generous, "took " + elapsed);
    }

    /// <summary>
    /// The unit rules are exact: a shape that costs exactly 5,000,000 units succeeds and one more unit (a single literal line) fails TooMuchWork. The cost is one unit per
    /// node evaluated, one per list row read, one per + - * step. Nine lines of Sum over 1,000 rows with a 270-term product cost 2 + 1000 * (2*270 + 1) = 541,002 each; one
    /// line over 132 rows with 489 terms costs 129,230; a chain of 875 additions of 1 costs 2 * 875 + 2 = 1,752; together exactly 5,000,000.
    /// </summary>
    [Fact]
    public void WorkUnits_AreCountedExactly_AtAndOverTheBound()
    {
        var bindings = new Dictionary<string, BindingValue> { ["L"] = Rows(1_000, "{\"a\":1}"), ["M"] = Rows(132, "{\"a\":1}") };
        var lines = new List<string>();
        for (var i = 1; i <= 9; i++)
        {
            lines.Add($"x{i} = {{{{L}}}}.Sum(r => " + string.Join("*", Enumerable.Repeat("r.a", 270)) + ")");
        }

        lines.Add("y = {{M}}.Sum(r => " + string.Join("*", Enumerable.Repeat("r.a", 489)) + ")");
        lines.Add("f = " + string.Join("+", Enumerable.Repeat("1", 876)));
        var at = Run(string.Join("\n", lines), bindings);
        Assert.Null(at.Result.Failure);
        Assert.Equal(11, at.Result.Values.Count);
        Assert.Equal("1000", at.Result.Values[0].Value.ToCanonicalString());
        Assert.Equal("132", at.Result.Values[9].Value.ToCanonicalString());
        Assert.Equal("876", at.Result.Values[10].Value.ToCanonicalString());

        lines.Add("g = 1");
        var over = Run(string.Join("\n", lines), bindings);
        Assert.Equal(ReasonCodes.TooMuchWork, over.Result.Failure!.Code);
        Assert.Equal(12, over.Result.Failure.Line);
    }

    /// <summary>Many lines of long text work (nested joins, ToString, upper-casing 64K text) finish fast or fail TooMuchWork.</summary>
    [Fact]
    public void WorstCase_LongTextWork_FinishesFast_OrFailsTooMuchWork()
    {
        var big = new string('x', 65_000);
        var bindings = new Dictionary<string, BindingValue> { ["T"] = BindingValue.Of(ExprValue.FromText(big)) };
        var line = "{{T}}.ToUpper().ToLower().ToUpper().ToLower().ToUpper().ToLower().ToUpper().ToLower().Trim().ToUpper().ToLower().ToUpper().ToLower().ToUpper().ToLower()";
        var (result, elapsed) = Run(Lines(50, _ => "join(" + line + ", 1).ToString()"), bindings);
        Assert.True(elapsed < Generous, "took " + elapsed);
        Assert.True(result.Failure is null || result.Failure.Code == ReasonCodes.TooMuchWork || result.Failure.Code == ReasonCodes.TextTooLong, result.Failure?.Code);
    }

    /// <summary>Comparing two long texts many times and date arithmetic over rows also finish fast or fail TooMuchWork.</summary>
    [Fact]
    public void WorstCase_TextComparisonsAndDays_FinishFast()
    {
        var big = new string('x', 60_000);
        var bindings = new Dictionary<string, BindingValue> { ["T"] = BindingValue.Of(ExprValue.FromText(big)), ["U"] = BindingValue.Of(ExprValue.FromText(big)), ["L"] = Rows(10_000, "{\"d\":\"2024-01-01\"}") };
        var compare = string.Join(" && ", Enumerable.Repeat("{{T}} == {{U}}", 30));
        var (result, elapsed) = Run(Lines(50, i => i % 2 == 0 ? "(" + compare + ") ? 1 : 0" : "{{L}}.Sum(r => days(r.d, \"2025-01-01\"))"), bindings);
        Assert.True(elapsed < Generous, "took " + elapsed);
        Assert.True(result.Failure is null || result.Failure.Code == ReasonCodes.TooMuchWork, result.Failure?.Code);
    }

    /// <summary>The wall-clock backstop: a token that is already cancelled stops the evaluation with TimedOut, at the line that was running.</summary>
    [Fact]
    public void CancelledToken_StopsTheEvaluation_WithTimedOut()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var bindings = new Dictionary<string, BindingValue> { ["L"] = Rows(10_000) };
        var parsed = ExpressionEngine.Parse("x = {{L}}.Sum(r => r.a * r.b)");
        var result = ExpressionEngine.Evaluate(parsed.Program!, bindings, cancelled.Token);
        Assert.Equal(ReasonCodes.TimedOut, result.Failure!.Code);
        Assert.Equal(1, result.Failure.Line);
    }

    /// <summary>Numbers of any hostile shape are refused with NumberOutOfRange, quickly, before any big-integer work.</summary>
    [Theory]
    [InlineData("1." + "ZEROS250000")]
    [InlineData("DIGITS250000")]
    [InlineData("0." + "ZEROS100000" + "1")]
    [InlineData("1." + "ZEROS100000" + "E-50000")]
    [InlineData("1E" + "99999")]
    [InlineData("1E-99999")]
    [InlineData("1." + "ZEROS500")]
    [InlineData("DIGITS401")]
    public void HostileNumbers_AreRefused_Quickly(string shape)
    {
        var text = shape.Replace("ZEROS250000", new string('0', 250_000)).Replace("ZEROS100000", new string('0', 100_000)).Replace("ZEROS500", new string('0', 500))
            .Replace("DIGITS250000", new string('1', 250_000)).Replace("DIGITS401", new string('1', 401));
        var watch = Stopwatch.StartNew();
        var ok = DecimalMath.TryParse(text, allowSignAndExponent: true, out _);
        var viaJson = JsonValues.FromJson(text);
        watch.Stop();
        Assert.False(ok);
        Assert.Equal(ReasonCodes.NumberOutOfRange, viaJson.ErrorCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(1), "took " + watch.Elapsed);
    }

    /// <summary>The documented number-text rules: 400 characters at most, 28 significant digits, leading and trailing zeros do not count.</summary>
    [Theory]
    [InlineData("0000000000000000000000000000000000000001", "1")]
    [InlineData("1.50000000000000000000000000000000000000", "1.5")]
    [InlineData("1234567890123456789012345678", "1234567890123456789012345678")]
    [InlineData("0.0000000000000000000000000001", "0.0000000000000000000000000001")]
    [InlineData("1E3", "1000")]
    [InlineData("10000000000000000000000000000E-1", "1000000000000000000000000000")]
    [InlineData("-0.0", "0")]
    public void NumberRules_AcceptedForms(string text, string canonical)
    {
        Assert.True(DecimalMath.TryParse(text, allowSignAndExponent: true, out var value));
        Assert.Equal(canonical, DecimalMath.ToCanonical(value));
    }

    /// <summary>Too many significant digits, too small a scale and a positive exponent past 60 are refused.</summary>
    [Theory]
    [InlineData("12345678901234567890123456789")]
    [InlineData("0.00000000000000000000000000001")]
    [InlineData("1E61")]
    [InlineData("1.5E-30")]
    public void NumberRules_RefusedForms(string text) => Assert.False(DecimalMath.TryParse(text, allowSignAndExponent: true, out _));

    /// <summary>A text of exactly 400 characters that holds a valid number parses; one more character is refused.</summary>
    [Fact]
    public void NumberText_AtAndOverTheCharacterCap()
    {
        var at = "0." + new string('0', 397) + "1" + string.Empty; // 400 characters, but too many digits after the point (scale 398)
        Assert.Equal(400, at.Length);
        Assert.False(DecimalMath.TryParse(at, allowSignAndExponent: true, out _));
        var okAt = "1" + new string('0', 0) + "." + new string('0', 398); // 400 characters, trailing zeros only: the number 1
        Assert.Equal(400, okAt.Length);
        Assert.True(DecimalMath.TryParse(okAt, allowSignAndExponent: true, out var one));
        Assert.Equal("1", DecimalMath.ToCanonical(one));
        Assert.False(DecimalMath.TryParse(okAt + "0", allowSignAndExponent: true, out _));
    }

    /// <summary>A lone surrogate in a bound JSON string or property name is a typed InvalidText failure, never an exception.</summary>
    [Theory]
    [InlineData("\"\\ud800\"")]
    [InlineData("\"\\udc00x\"")]
    [InlineData("[{\"a\":\"\\udc00x\"}]")]
    [InlineData("[{\"\\ud800\":1}]")]
    public void LoneSurrogate_InBoundJson_IsInvalidText(string json)
    {
        var value = JsonValues.FromJson(json);
        Assert.Equal(ReasonCodes.InvalidText, value.ErrorCode);
    }

    /// <summary>The calculator names the line that uses a bound lone surrogate and throws nothing.</summary>
    [Theory]
    [InlineData("\"\\ud800\"")]
    [InlineData("[{\"a\":\"\\udc00x\"}]")]
    public void Calculator_LoneSurrogate_FailsOnTheLine_WithoutThrowing(string json)
    {
        var calculator = new ExpressionCalculator(NullLogger<ExpressionCalculator>.Instance);
        var outcome = calculator.Calculate("ok = 1\nb = {{x}}.Count()\nc = {{x}}", new Dictionary<string, string> { ["x"] = json });
        Assert.False(outcome.Succeeded);
        Assert.Equal(ReasonCodes.InvalidText, outcome.Failure!.Code);
        Assert.Equal(2, outcome.Failure.Line);
        Assert.StartsWith("Line 2: ", outcome.Failure.Message, StringComparison.Ordinal);
    }

    /// <summary>A bindings dictionary that throws when read: the calculator returns the InternalError failure with a fixed message (no exception text) instead of throwing.</summary>
    private sealed class ThrowingBindings : IReadOnlyDictionary<string, string>
    {
        /// <summary>Always throws.</summary>
        /// <param name="key">Ignored.</param>
        public string this[string key] => throw new InvalidOperationException("SECRET-DETAIL");

        /// <summary>Always throws.</summary>
        public IEnumerable<string> Keys => throw new InvalidOperationException("SECRET-DETAIL");

        /// <summary>Always throws.</summary>
        public IEnumerable<string> Values => throw new InvalidOperationException("SECRET-DETAIL");

        /// <summary>Reports one entry so the calculator tries to read it.</summary>
        public int Count => 1;

        /// <summary>Always true.</summary>
        /// <param name="key">Ignored.</param>
        /// <returns>True.</returns>
        public bool ContainsKey(string key) => true;

        /// <summary>Always throws.</summary>
        /// <returns>Never returns.</returns>
        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => throw new InvalidOperationException("SECRET-DETAIL");

        /// <summary>Always throws.</summary>
        /// <param name="key">Ignored.</param>
        /// <param name="value">Never set.</param>
        /// <returns>Never returns.</returns>
        public bool TryGetValue(string key, out string value) => throw new InvalidOperationException("SECRET-DETAIL");

        /// <inheritdoc/>
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>S3: any unexpected exception inside the calculator becomes a typed InternalError failure whose message never carries the exception's text.</summary>
    [Fact]
    public void Calculator_UnexpectedException_IsInternalError_WithNoExceptionText()
    {
        var outcome = new ExpressionCalculator(NullLogger<ExpressionCalculator>.Instance).Calculate("a = 1", new ThrowingBindings());
        Assert.False(outcome.Succeeded);
        Assert.Equal(ReasonCodes.InternalError, outcome.Failure!.Code);
        Assert.DoesNotContain("SECRET-DETAIL", outcome.Failure.Message, StringComparison.Ordinal);
    }

    /// <summary>A literal lone surrogate in an expression's text is InvalidCharacter, and a valid pair is accepted.</summary>
    [Fact]
    public void TextLiteral_LoneSurrogate_IsInvalidCharacter_AndAPairIsKept()
    {
        var bad = ExpressionEngine.Evaluate("a = \"x" + '\ud800' + "y\"", new Dictionary<string, BindingValue>());
        Assert.Equal(ReasonCodes.InvalidCharacter, bad.Failure!.Code);
        Assert.Contains("U+D800", bad.Failure.Message, StringComparison.Ordinal);
        var lowFirst = ExpressionEngine.Evaluate("a = \"" + '\udc00' + "\"", new Dictionary<string, BindingValue>());
        Assert.Equal(ReasonCodes.InvalidCharacter, lowFirst.Failure!.Code);
        var good = ExpressionEngine.Evaluate("a = \"" + "\ud83d\ude00" + "\"", new Dictionary<string, BindingValue>());
        Assert.Null(good.Failure);
        Assert.Equal("\ud83d\ude00", good.Values[0].Value.TextValue);
    }
}
