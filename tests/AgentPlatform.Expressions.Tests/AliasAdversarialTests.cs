// File: AliasAdversarialTests.cs
// Hostile-input tests for the alias, lambda, method and indexing syntax added on 2026-11-29 (build-calculate-step, Security review scope): nested lambdas, lambdas
// in lambda arguments, assignment in a lambda, the row variable used bare or as r.a.b or r.Field(...), ternary and bang chains thousands deep, unknown Math members,
// methods on unknown names, reflection-looking calls (GetType, Type.GetType, System.IO.File.ReadAllText, Process.Start, Invoke, typeof, new) and => outside a method
// argument. Every case must fail cleanly and quickly with a typed reason code, never throw, and never lean on the thread stack (deep inputs also run on a small-stack
// thread). The suggestion rule is checked for its bounds (long words, many candidates).

using System.Diagnostics;
using System.Text;
using AgentPlatform.Expressions.Domain;
using Xunit;

namespace AgentPlatform.Expressions.Tests;

/// <summary>Adversarial inputs for the alias and lambda syntax.</summary>
public sealed class AliasAdversarialTests
{
    private static readonly TimeSpan Bound = TimeSpan.FromSeconds(3);

    private static IReadOnlyDictionary<string, BindingValue> Rows() => new Dictionary<string, BindingValue>
    {
        ["rows"] = BindingValue.Of(ExprValue.FromList(new List<IReadOnlyDictionary<string, ExprValue>>
        {
            new Dictionary<string, ExprValue> { ["A"] = ExprValue.FromNumber(1m), ["B"] = ExprValue.FromText("x") },
            new Dictionary<string, ExprValue> { ["A"] = ExprValue.FromNumber(2m), ["B"] = ExprValue.FromText("y") }
        }))
    };

    private static ExpressionFailure Fails(string text)
    {
        var watch = Stopwatch.StartNew();
        var result = ExpressionEngine.Evaluate(text, Rows());
        watch.Stop();
        Assert.True(watch.Elapsed < Bound, "took " + watch.Elapsed);
        Assert.NotNull(result.Failure);
        Assert.StartsWith("Line 1: ", result.Failure!.Message, StringComparison.Ordinal);
        Assert.True(result.Failure.Column >= 1);
        return result.Failure;
    }

    /// <summary>The lambda rules: each broken form is InvalidLambda (or a typed character or syntax failure for assignment).</summary>
    [Theory]
    [InlineData("a = {{rows}}.Sum(r => {{rows}}.Sum(q => q.A))", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => {{rows}}.Count() + {{rows}}.Any(q => true))", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => abs({{rows}}.Sum(q => q.A)))", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => Math.Abs({{rows}}.Average(q => q.A)))", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => r.A = 1)", ReasonCodes.InvalidCharacter)]
    [InlineData("a = {{rows}}.Sum(r => r.A == 1 ? r.A = 2 : 3)", ReasonCodes.InvalidCharacter)]
    [InlineData("a = {{rows}}.Sum(r => r)", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => r + 1)", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => r.A.B)", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => r.A.B.C.D)", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => r.A(1))", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => r.GetType())", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => r[0])", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => r.A[0].B)", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => r.)", ReasonCodes.Syntax)]
    [InlineData("a = {{rows}}.Sum(r => r.1)", ReasonCodes.Syntax)]
    [InlineData("a = {{rows}}.Sum(r =>)", ReasonCodes.Syntax)]
    [InlineData("a = {{rows}}.Sum(r => r.A", ReasonCodes.Syntax)]
    [InlineData("a = {{rows}}.Sum(=> 1)", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum((r) => r.A)", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r, q => r.A)", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => q => 1)", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => r.A, q => 2)", ReasonCodes.Syntax)]
    [InlineData("a = {{rows}}.Sum(\"r => 1\")", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(1)", ReasonCodes.InvalidLambda)]
    [InlineData("a = {{rows}}.Sum(r => 1) => 2", ReasonCodes.Syntax)]
    [InlineData("a = r => 1", ReasonCodes.InvalidLambda)]
    [InlineData("a = abs(r => 1)", ReasonCodes.InvalidLambda)]
    [InlineData("a = true ? r => 1 : 2", ReasonCodes.InvalidLambda)]
    [InlineData("a = 1 => 2", ReasonCodes.Syntax)]
    [InlineData("a = (1) => 2", ReasonCodes.Syntax)]
    [InlineData("a = \"x\" => 2", ReasonCodes.Syntax)]
    [InlineData("a = => 2", ReasonCodes.Syntax)]
    [InlineData("a = {{rows}}.Sum(r => 1)(2)", ReasonCodes.Syntax)]
    public void LambdaMisuse_FailsCleanlyWithATypedCode(string text, string code)
    {
        Assert.Equal(code, Fails(text).Code);
    }

    /// <summary>Reflection-looking and host-access attempts are plain unknown names, functions or methods.</summary>
    [Theory]
    [InlineData("a = x.GetType()", ReasonCodes.UnknownName)]
    [InlineData("a = \"x\".GetType()", ReasonCodes.UnknownMethod)]
    [InlineData("a = (1).GetType().FullName", ReasonCodes.UnknownMethod)]
    [InlineData("a = Type.GetType(\"System.IO.File\")", ReasonCodes.UnknownName)]
    [InlineData("a = System.IO.File.ReadAllText(\"c:/secret.txt\")", ReasonCodes.UnknownName)]
    [InlineData("a = Process.Start(\"cmd\")", ReasonCodes.UnknownName)]
    [InlineData("a = System.Diagnostics.Process.Start(\"cmd\")", ReasonCodes.UnknownName)]
    [InlineData("a = x.Invoke(1)", ReasonCodes.UnknownName)]
    [InlineData("a = \"x\".Invoke(1)", ReasonCodes.UnknownMethod)]
    [InlineData("a = \"x\".GetType().GetMethod(\"y\").Invoke(null, null)", ReasonCodes.UnknownMethod)]
    [InlineData("a = typeof(string)", ReasonCodes.UnknownFunction)]
    [InlineData("a = typeof(x).Assembly", ReasonCodes.UnknownFunction)]
    [InlineData("a = new Object()", ReasonCodes.UnknownName)]
    [InlineData("a = new System.Net.WebClient().DownloadString(\"http://x\")", ReasonCodes.UnknownName)]
    [InlineData("a = Activator.CreateInstance(\"x\")", ReasonCodes.UnknownName)]
    [InlineData("a = Assembly.Load(\"x\")", ReasonCodes.UnknownName)]
    [InlineData("a = Environment.GetEnvironmentVariable(\"PATH\")", ReasonCodes.UnknownName)]
    [InlineData("a = Math.GetType()", ReasonCodes.UnknownFunction)]
    [InlineData("a = Math.Floor(1.5)", ReasonCodes.UnknownFunction)]
    [InlineData("a = Math.Abs.GetType()", ReasonCodes.Syntax)]
    [InlineData("a = Math.PI", ReasonCodes.UnknownFunction)]
    [InlineData("a = Math.", ReasonCodes.Syntax)]
    [InlineData("a = Math..Abs(1)", ReasonCodes.Syntax)]
    [InlineData("a = Math[0]", ReasonCodes.Syntax)]
    [InlineData("a = string.Format(\"{0}\", 1)", ReasonCodes.UnknownFunction)]
    [InlineData("a = string.Empty", ReasonCodes.UnknownFunction)]
    [InlineData("a = String.Join(\",\", \"a\")", ReasonCodes.UnknownName)]
    [InlineData("a = {{rows}}.Select(r => r.A)", ReasonCodes.UnknownMethod)]
    [InlineData("a = {{rows}}.Where(r => true).Count()", ReasonCodes.UnknownMethod)]
    [InlineData("a = {{rows}}.ToList()", ReasonCodes.UnknownMethod)]
    [InlineData("a = {{rows}}.First()", ReasonCodes.UnknownMethod)]
    [InlineData("a = {{rows}}.Length", ReasonCodes.Syntax)]
    [InlineData("a = {{rows}}.Count", ReasonCodes.Syntax)]
    [InlineData("a = \"x\".Length", ReasonCodes.Syntax)]
    [InlineData("a = \"x\".Replace(\"x\", \"y\")", ReasonCodes.UnknownMethod)]
    [InlineData("a = \"x\".Substring(1)", ReasonCodes.UnknownMethod)]
    [InlineData("a = \"x\".Split(\",\")", ReasonCodes.UnknownMethod)]
    [InlineData("a = \"x\".ToString(\"{0}\")", ReasonCodes.InvalidFormat)]
    [InlineData("a = (1).ToString(\"C\")", ReasonCodes.InvalidFormat)]
    [InlineData("a = (1).ToString(\"X8\")", ReasonCodes.InvalidFormat)]
    [InlineData("a = (1).ToString(1)", ReasonCodes.WrongArguments)]
    [InlineData("a = ().ToString()", ReasonCodes.Syntax)]
    [InlineData("a = .ToString()", ReasonCodes.Syntax)]
    [InlineData("a = ToString()", ReasonCodes.UnknownFunction)]
    [InlineData("a = Sum(1)", ReasonCodes.WrongArguments)]
    [InlineData("a = Count()", ReasonCodes.UnknownFunction)]
    public void ReflectionAndHostAccessAttempts_FailCleanly(string text, string code)
    {
        Assert.Equal(code, Fails(text).Code);
    }

    /// <summary>Chains thousands deep (ternary, bang, methods, indexing, brackets in a lambda) are TooDeep, quickly, and the parser never recurses past its counter.</summary>
    /// <param name="shape">Which deep shape to build.</param>
    [Theory]
    [InlineData("ternary-chain")]
    [InlineData("ternary-nest-then")]
    [InlineData("bang")]
    [InlineData("not-word")]
    [InlineData("minus")]
    [InlineData("method-chain")]
    [InlineData("index-chain")]
    [InlineData("lambda-brackets")]
    [InlineData("if-nest")]
    [InlineData("math-nest")]
    public void DeepShapes_AreTooDeep(string shape)
    {
        var text = shape switch
        {
            "ternary-chain" => "a = " + string.Concat(Enumerable.Repeat("true ? 1 : ", 180)) + "0",
            "ternary-nest-then" => "a = " + string.Concat(Enumerable.Repeat("true ? ", 150)) + "1" + string.Concat(Enumerable.Repeat(" : 0", 150)),
            "bang" => "a = " + new string('!', 1900) + "true",
            "not-word" => "a = " + string.Concat(Enumerable.Repeat("not ", 450)) + "true",
            "minus" => "a = " + new string('-', 1900) + "1",
            "method-chain" => "a = \"x\"" + string.Concat(Enumerable.Repeat(".Trim()", 280)),
            "index-chain" => "a = {{rows}}" + string.Concat(Enumerable.Repeat("[0].A", 380)),
            "lambda-brackets" => "a = {{rows}}.Sum(r => " + new string('(', 900) + "r.A" + new string(')', 900) + ")",
            "if-nest" => "a = " + string.Concat(Enumerable.Repeat("IF(true, ", 120)) + "1" + string.Concat(Enumerable.Repeat(", 0)", 120)),
            _ => "a = " + string.Concat(Enumerable.Repeat("Math.Abs(", 180)) + "1" + new string(')', 180)
        };
        Assert.True(text.Length < 2000 + 4, "test input must fit the expression limit: " + text.Length);
        var failure = Fails(text);
        Assert.Equal(ReasonCodes.TooDeep, failure.Code);
    }

    /// <summary>The same deep inputs on a thread with a 256 KB stack: still a typed failure, no stack overflow.</summary>
    [Fact]
    public void DeepShapes_RunOnASmallStack()
    {
        var texts = new[]
        {
            "a = " + string.Concat(Enumerable.Repeat("true ? 1 : ", 180)) + "0",
            "a = " + new string('!', 1900) + "true",
            "a = " + string.Concat(Enumerable.Repeat("IF(true, ", 120)) + "1" + string.Concat(Enumerable.Repeat(", 0)", 120)),
            "a = {{rows}}.Sum(r => " + new string('(', 900) + "r.A" + new string(')', 900) + ")"
        };
        var codes = new List<string>();
        var worker = new Thread(
            () =>
            {
                foreach (var text in texts)
                {
                    codes.Add(ExpressionEngine.Evaluate(text, Rows()).Failure?.Code ?? "none");
                }
            },
            256 * 1024);
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(10)));
        Assert.All(codes, c => Assert.Equal(ReasonCodes.TooDeep, c));
        Assert.Equal(texts.Length, codes.Count);
    }

    /// <summary>The maximum allowed depth (32) of each new construct still evaluates on a small stack.</summary>
    [Fact]
    public void MaximumLegalDepth_EvaluatesOnASmallStack()
    {
        var ternary = "a = " + string.Concat(Enumerable.Repeat("true ? 1 : ", 32)) + "0";
        var bang = "a = " + new string('!', 32) + "true";
        var methods = "a = \"x\"" + string.Concat(Enumerable.Repeat(".Trim()", 31));
        var results = new List<ExpressionFailure?>();
        var worker = new Thread(
            () =>
            {
                results.Add(ExpressionEngine.Evaluate(ternary, Rows()).Failure);
                results.Add(ExpressionEngine.Evaluate(bang, Rows()).Failure);
                results.Add(ExpressionEngine.Evaluate(methods, Rows()).Failure);
            },
            256 * 1024);
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(10)));
        Assert.All(results, f => Assert.Null(f));
        Assert.Equal(3, results.Count);
    }

    /// <summary>A lambda over the largest list, with the row-read limit counting every row, finishes quickly.</summary>
    [Fact]
    public void LambdaOverTheLargestList_IsBoundedAndFast()
    {
        var rows = new List<IReadOnlyDictionary<string, ExprValue>>();
        var row = new Dictionary<string, ExprValue> { ["A"] = ExprValue.FromNumber(1m) };
        for (var i = 0; i < ExpressionLimits.MaxListRows; i++)
        {
            rows.Add(row);
        }

        var bindings = new Dictionary<string, BindingValue> { ["big"] = BindingValue.Of(ExprValue.FromList(rows)) };
        var line = "a = " + string.Concat(Enumerable.Repeat("{{big}}.Sum(r => r.A) + ", 49)) + "{{big}}.Sum(r => r.A)";
        var watch = Stopwatch.StartNew();
        var ok = ExpressionEngine.Evaluate(line + "\nb = " + line[4..], bindings);
        Assert.True(ok.Succeeded, ok.Failure?.Message);
        var over = ExpressionEngine.Evaluate(line + "\nb = " + line[4..] + "\nc = " + line[4..], bindings);
        watch.Stop();
        Assert.Equal(ReasonCodes.TooMuchWork, over.Failure!.Code);
        Assert.Equal(3, over.Failure.Line);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "took " + watch.Elapsed);
    }

    /// <summary>The suggestion rule is bounded: very long words get none, and many near-identical candidates are capped without slowing the check.</summary>
    [Fact]
    public void Suggestions_AreBounded()
    {
        var longName = new string('a', 65);
        var lines = new List<string> { new string('a', 64) + " = 1", "b = " + longName };
        var result = ExpressionEngine.Parse(lines);
        Assert.Equal(ReasonCodes.UnknownName, result.FirstError!.Code);
        Assert.Null(result.FirstError.Suggestion);

        // 49 names + 11 functions + 50 references = 110 candidates; only the first 100 are considered (the last 10 references are ignored).
        string Build(int closeReferenceIndex)
        {
            var references = Enumerable.Range(0, 50).Select(i => i == closeReferenceIndex ? "{{a.target}}" : $"{{{{a.far{i:D2}}}}}");
            return "n00 = " + string.Join(" + ", references);
        }

        List<string> Lines(int closeReferenceIndex)
        {
            var all = new List<string> { Build(closeReferenceIndex) };
            all.AddRange(Enumerable.Range(1, 48).Select(i => $"n{i:D2} = 1"));
            all.Add("z = targetx");
            return all;
        }

        var watch = Stopwatch.StartNew();
        var seen = ExpressionEngine.Parse(Lines(5));
        var capped = ExpressionEngine.Parse(Lines(45));
        watch.Stop();
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Equal("Did you mean '{{a.target}}'?", seen.FirstError!.Suggestion);
        Assert.Null(capped.FirstError!.Suggestion);
    }

    /// <summary>A suggestion only ever quotes authored text: a name written in the expression, never a bound value.</summary>
    [Fact]
    public void Messages_NeverContainBoundValues()
    {
        var bindings = new Dictionary<string, BindingValue>
        {
            ["secret"] = BindingValue.Of(ExprValue.FromText("hunter2-secret-token")),
            ["rows"] = Rows()["rows"]
        };
        foreach (var text in new[]
        {
            "a = {{secret}} + 1",
            "a = {{secret}}.Sum(r => r.A)",
            "a = {{secret}}[0].A",
            "a = {{secret}}.ToString(\"0.00\")",
            "a = {{secret}} < 1",
            "a = days({{secret}}, {{secret}})",
            "a = {{secret}}.ToUpper().Foo()",
            "a = {{rows}}.Any(r => r.B == 1)",
            "a = {{rows}}.Sum(r => r.B)",
            "a = IF({{secret}}, 1, 2)",
            "a = string.Join({{secret}}, {{rows}})",
            "a = {{secret}} ? 1 : 2"
        })
        {
            var result = ExpressionEngine.Evaluate(text, bindings);
            Assert.NotNull(result.Failure);
            Assert.DoesNotContain("hunter2", result.Failure!.Message);
            Assert.DoesNotContain("secret-token", result.Failure.Message);
        }
    }

    /// <summary>Random token soup built from the new syntax never throws and always ends in a typed result.</summary>
    [Fact]
    public void RandomNewSyntaxSoup_NeverThrows()
    {
        var pieces = new[] { "r", "=>", ".", "[", "]", "?", ":", "&&", "||", "!", "Math", "string", "Join", "Sum", "Any", "(", ")", ",", "x", "1", "\"s\"", "{{rows}}", "IF", "ToString", "0.00", "==", "!=", "-" };
        var random = new Random(20261129);
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 4000; i++)
        {
            var builder = new StringBuilder("a = ");
            var count = random.Next(1, 14);
            for (var j = 0; j < count; j++)
            {
                builder.Append(pieces[random.Next(pieces.Length)]);
                if (random.Next(3) == 0)
                {
                    builder.Append(' ');
                }
            }

            var result = ExpressionEngine.Evaluate(builder.ToString(), Rows());
            Assert.True(result.Failure is null || (!string.IsNullOrEmpty(result.Failure.Code) && result.Failure.Column >= 1), builder.ToString());
        }

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), "took " + watch.Elapsed);
    }
}
