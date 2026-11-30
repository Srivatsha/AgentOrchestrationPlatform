// File: ComponentTests.cs
// Unit tests of the engine's building blocks: ValueComparer (including the Decision step's options), DecimalMath against System.Decimal where System.Decimal is exact,
// IsoDates, JsonValues and the engine's API surface (FindBindings, Parse diagnostics, Names, determinism).

using System.Numerics;
using AgentPlatform.Expressions.Domain;
using Xunit;

namespace AgentPlatform.Expressions.Tests;

/// <summary>Building-block tests.</summary>
public sealed class ComponentTests
{
    private static ExprValue N(string text)
    {
        Assert.True(DecimalMath.TryParse(text, true, out var value));
        return ExprValue.FromNumber(value);
    }

    /// <summary>Numbers compare numerically, text ordinally and case-sensitively by default.</summary>
    [Fact]
    public void ValueComparer_DefaultRules()
    {
        Assert.True(ValueComparer.Compare(N("10"), N("9"), CompareOp.Gt).Value);
        Assert.True(ValueComparer.Compare(N("1.0"), N("1"), CompareOp.Eq).Value);
        Assert.False(ValueComparer.Compare(ExprValue.FromText("A"), ExprValue.FromText("a"), CompareOp.Eq).Value);
        Assert.True(ValueComparer.Compare(ExprValue.FromText("10"), ExprValue.FromText("9"), CompareOp.Lt).Value);
        var mismatch = ValueComparer.Compare(N("1"), ExprValue.FromText("1"), CompareOp.Eq);
        Assert.False(mismatch.Ok);
        Assert.Equal(ReasonCodes.TypeMismatch, mismatch.ErrorCode);
        Assert.False(ValueComparer.Compare(ExprValue.FromBool(true), ExprValue.FromBool(false), CompareOp.Gt).Ok);
        Assert.False(ValueComparer.Compare(ExprValue.FromList(new List<IReadOnlyDictionary<string, ExprValue>>()), N("1"), CompareOp.Eq).Ok);
    }

    /// <summary>The Decision step's options: ignore case, and numeric text against a number.</summary>
    [Fact]
    public void ValueComparer_DecisionOptions()
    {
        var ignoreCase = new CompareOptions(IgnoreCase: true);
        Assert.True(ValueComparer.Compare(ExprValue.FromText("Approved"), ExprValue.FromText("APPROVED"), CompareOp.Eq, ignoreCase).Value);
        var coerce = new CompareOptions(CoerceNumericText: true);
        Assert.True(ValueComparer.Compare(N("12.5"), ExprValue.FromText(" 12.50 "), CompareOp.Eq, coerce).Value);
        Assert.True(ValueComparer.Compare(ExprValue.FromText("100"), N("99"), CompareOp.Gt, coerce).Value);
        Assert.False(ValueComparer.Compare(N("1"), ExprValue.FromText("abc"), CompareOp.Eq, coerce).Ok);
    }

    /// <summary>The exact arithmetic agrees with System.Decimal wherever System.Decimal is exact.</summary>
    [Fact]
    public void DecimalMath_AgreesWithSystemDecimal_WhenExact()
    {
        var random = new Random(11);
        for (var i = 0; i < 5000; i++)
        {
            var a = Random(random);
            var b = Random(random);
            Assert.True(DecimalMath.TryAdd(a, b, out var sum));
            Assert.Equal(a + b, sum);
            Assert.True(DecimalMath.TrySubtract(a, b, out var difference));
            Assert.Equal(a - b, difference);
            Assert.True(DecimalMath.TryMultiply(a, b, out var product));
            Assert.Equal(a * b, product);
            Assert.Equal(DecimalMath.ToCanonical(a + b), DecimalMath.ToCanonical(sum));
            var digits = random.Next(0, 4);
            Assert.Equal(Math.Round(a, digits, MidpointRounding.AwayFromZero), DecimalMath.Round(a, digits));
        }
    }

    private static decimal Random(Random random)
    {
        var magnitude = random.Next(0, 1_000_000_000);
        return new decimal(magnitude, 0, 0, random.Next(2) == 0, (byte)random.Next(0, 6));
    }

    /// <summary>Canonical text has no trailing zeros, no exponent and no negative zero.</summary>
    [Theory]
    [InlineData("1.500", "1.5")]
    [InlineData("100", "100")]
    [InlineData("0.000", "0")]
    [InlineData("-0.0", "0")]
    [InlineData("-12.340", "-12.34")]
    [InlineData("0.0000000001", "0.0000000001")]
    [InlineData("1E3", "1000")]
    [InlineData("12e-2", "0.12")]
    public void DecimalMath_Canonical(string input, string expected)
    {
        Assert.True(DecimalMath.TryParse(input, true, out var value));
        Assert.Equal(expected, DecimalMath.ToCanonical(value));
    }

    /// <summary>Division rounds half away from zero at 10 places.</summary>
    [Fact]
    public void DecimalMath_Division()
    {
        Assert.True(DecimalMath.TryDivide(1m, 3m, out var third));
        Assert.Equal("0.3333333333", DecimalMath.ToCanonical(third));
        Assert.True(DecimalMath.TryDivide(-2m, 3m, out var minus));
        Assert.Equal("-0.6666666667", DecimalMath.ToCanonical(minus));
        Assert.True(DecimalMath.TryDivide(7.5m, 2.5m, out var exact));
        Assert.Equal("3", DecimalMath.ToCanonical(exact));
    }

    /// <summary>Dates parse strictly and format canonically.</summary>
    [Theory]
    [InlineData("2026-01-31", "2026-01-31T00:00:00Z")]
    [InlineData("2026-01-31T10:20:30Z", "2026-01-31T10:20:30Z")]
    [InlineData("2026-01-31T10:20:30.100Z", "2026-01-31T10:20:30.1Z")]
    [InlineData("2026-01-31T23:30:00-02:00", "2026-02-01T01:30:00Z")]
    [InlineData("2024-02-29", "2024-02-29T00:00:00Z")]
    public void IsoDates_Accepts(string input, string canonical)
    {
        Assert.True(IsoDates.TryParse(input, out var utc));
        Assert.Equal(DateTimeKind.Utc, utc.Kind);
        Assert.Equal(canonical, IsoDates.Format(utc));
    }

    /// <summary>Anything outside the accepted ISO forms is refused.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("2026-1-31")]
    [InlineData("2026/01/31")]
    [InlineData("20260131")]
    [InlineData("2026-01-31T10:20")]
    [InlineData("2026-01-31T10:20:30")]
    [InlineData("2026-01-31 10:20:30Z")]
    [InlineData("2026-01-31T10:20:30z")]
    [InlineData("2026-02-29")]
    [InlineData("2026-01-31T10:20:30.1234Z")]
    [InlineData("2026-01-31T10:20:30+2:00")]
    [InlineData("2026-01-31T10:20:30Z ")]
    [InlineData("٢٠٢٦-01-31")]
    public void IsoDates_Refuses(string input) => Assert.False(IsoDates.TryParse(input, out _));

    /// <summary>JSON conversion rules: numbers exact, strings text, null missing, arrays of objects as lists.</summary>
    [Fact]
    public void JsonValues_Conversion()
    {
        Assert.Equal("12.5", JsonValues.FromJson("12.50").Value!.ToCanonicalString());
        Assert.Equal(ExprType.Text, JsonValues.FromJson("\"2026-01-01\"").Value!.Type);
        Assert.Equal(ExprType.Text, JsonValues.FromJson("\"5\"").Value!.Type);
        Assert.Equal(ExprType.Bool, JsonValues.FromJson("true").Value!.Type);
        Assert.Equal(ReasonCodes.MissingValue, JsonValues.FromJson("null").ErrorCode);
        var list = JsonValues.FromJson("[{\"A\":1,\"B\":null,\"C\":{\"x\":1},\"D\":\"t\"},{\"A\":2}]").Value!;
        Assert.Equal(2, list.Rows!.Count);
        Assert.Equal(new[] { "A", "D" }, list.Rows[0].Keys.OrderBy(k => k));
    }

    /// <summary>The output JSON keeps numbers exact and line order.</summary>
    [Fact]
    public void JsonValues_Output()
    {
        var result = ExpressionEngine.Evaluate("z = 0.1 + 0.2\na = \"x\\\"y\"\nb = 1 < 2\nd = date(\"2026-01-01\")", new Dictionary<string, BindingValue>());
        Assert.Equal("{\"z\":0.3,\"a\":\"x\\u0022y\",\"b\":true,\"d\":\"2026-01-01T00:00:00Z\"}", JsonValues.ToJson(result.Values));
    }

    /// <summary>Bindings in text literals are not bindings; found in order with their lines.</summary>
    [Fact]
    public void FindBindings_SkipsTextLiterals()
    {
        var uses = ExpressionEngine.FindBindings("a = {{ nodes.a.output.x }} + 1\n\nb = \"{{not.a.binding}}\" == {{nodes.b.output.y}}\nc = 1 +");
        Assert.Equal(new[] { (1, "nodes.a.output.x"), (3, "nodes.b.output.y") }, uses.Select(u => (u.Line, u.Reference)));
    }

    /// <summary>A parsed program evaluates deterministically, repeatedly, and exposes its names.</summary>
    [Fact]
    public void Program_IsReusableAndDeterministic()
    {
        var parsed = ExpressionEngine.Parse("a = {{x}} * 2\nb = a / 3");
        Assert.True(parsed.IsValid);
        Assert.Equal(new[] { "a", "b" }, parsed.Program!.Names);
        var bindings = new Dictionary<string, BindingValue> { ["x"] = BindingValue.Of(N("5")) };
        var first = JsonValues.ToJson(ExpressionEngine.Evaluate(parsed.Program, bindings).Values);
        var second = JsonValues.ToJson(ExpressionEngine.Evaluate(parsed.Program, bindings).Values);
        Assert.Equal(first, second);
        Assert.Equal("{\"a\":10,\"b\":3.3333333333}", first);
    }

    /// <summary>Failure messages name the line and the reason but never a value.</summary>
    [Fact]
    public void FailureMessages_NameLineAndReason_NotValues()
    {
        var result = ExpressionEngine.Evaluate("total = {{x}} / 0", new Dictionary<string, BindingValue> { ["x"] = BindingValue.Of(N("987654.321")) });
        Assert.Equal(1, result.Failure!.Line);
        Assert.Equal("total", result.Failure.Name);
        Assert.StartsWith("Line 1: ", result.Failure.Message);
        Assert.Equal(15, result.Failure.Column);
        Assert.DoesNotContain("987654", result.Failure.Message);
        Assert.False(BigInteger.Zero > 1);
    }
}
