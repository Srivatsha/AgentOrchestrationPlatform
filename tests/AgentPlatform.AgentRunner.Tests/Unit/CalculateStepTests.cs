// File: CalculateStepTests.cs
// Unit tests of the Calculate step (build-calculate-step), independent of DTF: how NodeBindings finds and resolves a Calculate step's bindings into typed values (never
// substituted into the expressions), the CalculateNodeExecutor (outputs, every failure as a Validation failure naming line and reason, bindings that look like expressions,
// the output cap, determinism), and the Decision step's two-value mode (numbers compare numerically, both Yes and No, incomparable values fail, fixed-value decisions unchanged).

namespace AgentPlatform.AgentRunner.Tests.Unit;

using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Domain.Enums;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.Expressions.Application;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

/// <summary>Calculate step and two-value decision.</summary>
public sealed class CalculateStepTests
{
    private static BindingScope Scope(params (string Id, string Json)[] outputs) => new(
        null,
        outputs.ToDictionary(o => o.Id, o => BindingResolver.Retain(o.Json), StringComparer.Ordinal),
        new Dictionary<string, AssetBindingValue> { ["Key"] = new(AssetBindingKind.Credential, null) },
        null);

    private static CalculateNodeExecutor Executor() => new(new ExpressionCalculator(NullLogger<ExpressionCalculator>.Instance));

    private static NodeContext Context(IReadOnlyDictionary<string, string> properties) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "calc", CalculateNodeExecutor.NodeType, properties, 1, null, null);

    /// <summary>Resolves the properties the way the orchestrator does, then runs the executor on the resolved copy.</summary>
    private static async Task<NodeResult> RunAsync(string values, BindingScope scope)
    {
        var properties = new Dictionary<string, string> { ["Values"] = values };
        Assert.True(NodeBindings.TryResolveForNode(CalculateNodeExecutor.NodeType, properties, scope, out var resolved, out _, out var error), error);
        return await Executor().ExecuteAsync(Context(resolved), default);
    }

    // ------------------------------------------------------------------ NodeBindings

    /// <summary>Calculate's Values is bindable; its references are found by the engine (text literals skipped) and retained.</summary>
    [Fact]
    public void NodeBindings_FindsTheReferences_AndSkipsTextLiterals()
    {
        Assert.Equal(new[] { "Values" }, NodeBindings.BindableKeys(CalculateNodeExecutor.NodeType));
        NodeBindings.CollectReferences(
            new (string, IReadOnlyDictionary<string, string>)[]
            {
                (CalculateNodeExecutor.NodeType, new Dictionary<string, string> { ["Values"] = "a = {{nodes.po.output.price}} + 1\nb = \"{{nodes.ignored.output.x}}\"\nc = sum({{nodes.rows.output.items}}, \"A\") + {{assets.Rate}} + {{input.q}}" }),
            },
            out var nodeIds, out var assets);
        Assert.Equal(new[] { "po", "rows" }, nodeIds.OrderBy(i => i, StringComparer.Ordinal));
        Assert.Equal(new[] { "Rate" }, assets);
    }

    /// <summary>The resolved copy holds each reference's typed value beside the untouched authored text; expressions are never rewritten.</summary>
    [Fact]
    public void NodeBindings_ResolvesTypedValues_BesideTheAuthoredText()
    {
        var scope = Scope(("po", "{\"price\":10.50,\"name\":\"1 + 2\"}"));
        var properties = new Dictionary<string, string> { ["Values"] = "a = {{nodes.po.output.price}} * 2\nb = {{nodes.po.output.name}}\nc = {{nodes.po.output.missing}}" };
        Assert.True(NodeBindings.TryResolveForNode(CalculateNodeExecutor.NodeType, properties, scope, out var resolved, out _, out var error), error);

        Assert.Equal(properties["Values"], resolved["Values"]);
        using var document = JsonDocument.Parse(resolved["ValuesResolved"]);
        Assert.Equal(10.50m, document.RootElement.GetProperty("nodes.po.output.price").GetProperty("v").GetDecimal());
        Assert.Equal("1 + 2", document.RootElement.GetProperty("nodes.po.output.name").GetProperty("v").GetString());
        Assert.Contains("missing", document.RootElement.GetProperty("nodes.po.output.missing").GetProperty("e").GetString(), StringComparison.Ordinal);
    }

    /// <summary>A step with no references (even braces inside text) gets no resolved copy, and a credential asset is never resolved to a value.</summary>
    [Fact]
    public void NodeBindings_NoReferences_NoResolvedCopy_AndCredentialsAreRefused()
    {
        var literal = new Dictionary<string, string> { ["Values"] = "a = \"{{x}}\"" };
        Assert.True(NodeBindings.TryResolveForNode(CalculateNodeExecutor.NodeType, literal, Scope(), out var untouched, out _, out _));
        Assert.Same(literal, untouched);

        var credential = new Dictionary<string, string> { ["Values"] = "a = {{assets.Key}}" };
        Assert.True(NodeBindings.TryResolveForNode(CalculateNodeExecutor.NodeType, credential, Scope(), out var resolved, out _, out _));
        using var document = JsonDocument.Parse(resolved["ValuesResolved"]);
        Assert.Contains("credential", document.RootElement.GetProperty("assets.Key").GetProperty("e").GetString(), StringComparison.Ordinal);
    }

    /// <summary>A list far above the ordinary 64 KB property cap (10,000 rows) still resolves.</summary>
    [Fact]
    public async Task LargeLists_Resolve_AndSum()
    {
        var rows = "[" + string.Join(",", Enumerable.Range(0, 5000).Select(i => "{\"Qty\":2,\"Description\":\"line " + i + "\"}")) + "]";
        Assert.True(rows.Length > BindingResolver.MaxResolvedValueBytes);
        var result = await RunAsync("n = count({{nodes.read.output.rows}})\nq = sum({{nodes.read.output.rows}}, \"Qty\")", Scope(("read", "{\"rows\":" + rows + "}")));
        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal("{\"n\":5000,\"q\":10000}", result.OutputPayloadJson);
    }

    // ------------------------------------------------------------------ executor

    /// <summary>The price-variance case: values from two earlier steps, exact decimal results, names in line order, count-only summary.</summary>
    [Fact]
    public async Task Executor_ComputesNamedValues_Exactly()
    {
        var scope = Scope(("po", "{\"unitPrice\":10.50}"), ("inv", "{\"unitPrice\":11.25,\"qty\":3}"));
        var result = await RunAsync(
            "variance = round({{nodes.inv.output.unitPrice}} - {{nodes.po.output.unitPrice}}, 2)\ntotal = {{nodes.inv.output.unitPrice}} * {{nodes.inv.output.qty}}\nok = abs(variance) <= 0.5\nsubtotal = 0.1 + 0.2",
            scope);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        Assert.Equal("{\"variance\":0.75,\"total\":33.75,\"ok\":false,\"subtotal\":0.3}", result.OutputPayloadJson);
        Assert.Equal("Calculated 4 value(s).", result.OutputSummary);
        Assert.Null(result.ErrorCategory);
    }

    /// <summary>A step with no bindings runs without a resolved copy, and the same input always gives the same output.</summary>
    [Fact]
    public async Task Executor_NoBindings_IsDeterministic()
    {
        var context = Context(new Dictionary<string, string> { ["Values"] = "a = 7 / 3\nb = days(\"2026-01-01\", \"2026-02-01\")" });
        var first = await Executor().ExecuteAsync(context, default);
        var second = await Executor().ExecuteAsync(context, default);
        Assert.Equal("{\"a\":2.3333333333,\"b\":31}", first.OutputPayloadJson);
        Assert.Equal(first.OutputPayloadJson, second.OutputPayloadJson);
    }

    /// <summary>A bound value that looks like an expression or a binding is plain text in the output, never evaluated or resolved.</summary>
    [Fact]
    public async Task Executor_BindingValuesThatLookLikeExpressions_StayText()
    {
        var scope = Scope(("a", "{\"note\":\"1 + 2\",\"ref\":\"{{nodes.b.output.secret}}\"}"), ("b", "{\"secret\":\"SECRET\"}"));
        var result = await RunAsync("n = {{nodes.a.output.note}}\nr = {{nodes.a.output.ref}}", scope);

        Assert.Equal(NodeExecutionStatus.Succeeded, result.Status);
        using var output = JsonDocument.Parse(result.OutputPayloadJson!);
        Assert.Equal("1 + 2", output.RootElement.GetProperty("n").GetString());
        Assert.Equal("{{nodes.b.output.secret}}", output.RootElement.GetProperty("r").GetString());
        Assert.DoesNotContain("SECRET", result.OutputPayloadJson);
    }

    /// <summary>Every failure is a Validation failure (never retried) naming the line and the reason, and never a value.</summary>
    [Theory]
    [InlineData("a = 1\nb = a / 0", "Line 2: cannot divide by zero.")]
    [InlineData("a = 1 +", "Line 1: expected a value but found the end of the expression.")]
    [InlineData("a = nope + 1", "Line 1: unknown name 'nope'.")]
    [InlineData("a = foo(1)", "Line 1: unknown function 'foo'.")]
    [InlineData("\n\nz = \"x\" + 1", "Line 3: expected a number but found text.")]
    [InlineData("a = {{nodes.po.output.nothing}} + 1", "Line 1: '{{nodes.po.output.nothing}}' has no value.")]
    [InlineData("a = {{nodes.po.output.name}} * 2", "Line 1: expected a number but found text.")]
    public async Task Executor_Failures_AreValidation_NamingLineAndReason(string values, string expected)
    {
        var result = await RunAsync(values, Scope(("po", "{\"name\":\"SECRETTEXT\",\"price\":4321.98}")));

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains(expected, result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETTEXT", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("4321", result.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>A missing reference reports the reason the resolver gave (a path, never a value).</summary>
    [Fact]
    public async Task Executor_MissingValue_AddsTheResolverReason()
    {
        var result = await RunAsync("a = {{nodes.po.output.nothing}}", Scope(("po", "{\"price\":1}")));
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("has no property 'nothing'", result.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>Configuration problems fail cleanly: no Values, malformed resolved copy, bindings that were never resolved.</summary>
    [Fact]
    public async Task Executor_ConfigurationProblems_AreValidationFailures()
    {
        var none = await Executor().ExecuteAsync(Context(new Dictionary<string, string> { ["Values"] = "  " }), default);
        Assert.Equal(NodeErrorCategory.Validation, none.ErrorCategory);

        var malformed = await Executor().ExecuteAsync(Context(new Dictionary<string, string> { ["Values"] = "a = {{x}}", ["ValuesResolved"] = "[1]" }), default);
        Assert.Equal(NodeErrorCategory.Validation, malformed.ErrorCategory);

        var unresolved = await Executor().ExecuteAsync(Context(new Dictionary<string, string> { ["Values"] = "a = {{nodes.x.output.y}}" }), default);
        Assert.Equal(NodeErrorCategory.Validation, unresolved.ErrorCategory);
        Assert.Contains("not resolved", unresolved.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>An output above the step cap is refused.</summary>
    [Fact]
    public async Task Executor_OutputAboveTheCap_IsRefused()
    {
        var lines = new System.Text.StringBuilder();
        lines.Append("l1 = \"").Append('a', 1000).Append("\"\nl2 = join(").Append(string.Join(", ", Enumerable.Repeat("l1", 50))).Append(")\n");
        for (var i = 0; i < 4; i++)
        {
            lines.Append("t").Append(i).Append(" = l2\n");
        }

        var result = await Executor().ExecuteAsync(Context(new Dictionary<string, string> { ["Values"] = lines.ToString() }), default);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("larger than", result.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>The executor handles only its own node type.</summary>
    [Fact]
    public void Executor_CanHandle_OnlyCalculate()
    {
        Assert.True(Executor().CanHandle("transform.calculate"));
        Assert.False(Executor().CanHandle("data.transform"));
    }

    // ------------------------------------------------------------------ decision, two values

    private static NodeContext DecisionContext(string previousJson, params (string Key, string Value)[] properties) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "decide", DecisionNodeExecutor.NodeType, properties.ToDictionary(p => p.Key, p => p.Value), 1, previousJson, null);

    /// <summary>Resolves a decision's properties as the orchestrator does (the bound compare-with into "CompareWithResolved"), then runs it.</summary>
    private static async Task<NodeResult> DecideAsync(string previousJson, string op, string compareWithBinding, BindingScope scope, string field = "variance")
    {
        var properties = new Dictionary<string, string> { ["Field"] = field, ["Operator"] = op, ["CompareWithBinding"] = compareWithBinding };
        Assert.True(NodeBindings.TryResolveForNode("decision", properties, scope, out var resolved, out var previousOverride, out var error), error);
        return await new DecisionNodeExecutor().ExecuteAsync(DecisionContext(previousOverride ?? previousJson, resolved.Select(p => (p.Key, p.Value)).ToArray()), default);
    }

    /// <summary>Both sides are values from the run: yes when the answer holds, no (a normal business branch, no error category) when it does not.</summary>
    [Theory]
    [InlineData("GreaterThan", 0.75, 0.5, true)]
    [InlineData("GreaterThan", 0.25, 0.5, false)]
    [InlineData("LessThanOrEqual", 0.5, 0.5, true)]
    [InlineData("LessThan", 0.5, 0.5, false)]
    [InlineData("Equals", 0.5, 0.50, true)]
    [InlineData("NotEquals", 0.5, 0.75, true)]
    [InlineData("GreaterThanOrEqual", 10, 9, true)]
    public async Task Decision_TwoValues_YesAndNo(string op, double left, double right, bool yes)
    {
        var scope = Scope(("calc", "{\"tolerance\":" + right.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}"));
        var result = await DecideAsync("{\"variance\":" + left.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}", op, "{{nodes.calc.output.tolerance}}", scope);

        Assert.Equal(yes ? NodeExecutionStatus.Succeeded : NodeExecutionStatus.Failed, result.Status);
        Assert.Null(result.ErrorCategory);
    }

    /// <summary>Numbers compare numerically even when one side arrives as text (a CSV cell), and 9 is below 10 (not text order).</summary>
    [Fact]
    public async Task Decision_TwoValues_NumbersCompareNumerically()
    {
        var scope = Scope(("csv", "{\"limit\":\"10\"}"), ("calc", "{\"nine\":9}"));
        var below = await DecideAsync("{}", "LessThan", "{{nodes.csv.output.limit}}", scope, field: "{{nodes.calc.output.nine}}");
        Assert.Equal(NodeExecutionStatus.Succeeded, below.Status);

        var equalDecimals = await DecideAsync("{}", "Equals", "{{nodes.csv.output.limit}}", Scope(("csv", "{\"limit\":\"12.50\"}"), ("calc", "{\"v\":12.5}")), field: "{{nodes.calc.output.v}}");
        Assert.Equal(NodeExecutionStatus.Succeeded, equalDecimals.Status);
    }

    /// <summary>Text equality ignores case (the Decision's own rule), and a boolean equals the text "true" as it always did.</summary>
    [Fact]
    public async Task Decision_TwoValues_KeepsTheDecisionsEqualityRules()
    {
        var text = await DecideAsync("{\"status\":\"Approved\"}", "Equals", "{{nodes.x.output.s}}", Scope(("x", "{\"s\":\"APPROVED\"}")), field: "status");
        Assert.Equal(NodeExecutionStatus.Succeeded, text.Status);

        var boolean = await DecideAsync("{\"flag\":true}", "Equals", "{{nodes.x.output.s}}", Scope(("x", "{\"s\":\"true\"}")), field: "flag");
        Assert.Equal(NodeExecutionStatus.Succeeded, boolean.Status);
    }

    /// <summary>Values that cannot be ordered are a Validation failure naming the reason (never a value, never a silent yes or no).</summary>
    [Fact]
    public async Task Decision_TwoValues_Incomparable_FailsWithValidation()
    {
        var result = await DecideAsync("{\"variance\":\"SECRETWORD\"}", "GreaterThan", "{{nodes.x.output.limit}}", Scope(("x", "{\"limit\":5}")), field: "variance");

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("cannot be compared", result.ErrorMessage, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRETWORD", result.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>A compare-with that is not exactly one binding, or that does not resolve, fails resolution (the node never runs with a blank).</summary>
    [Fact]
    public void Decision_CompareWith_MustBeExactlyOneResolvableBinding()
    {
        var scope = Scope(("x", "{\"limit\":5}"));
        var mixed = new Dictionary<string, string> { ["Field"] = "v", ["Operator"] = "Equals", ["CompareWithBinding"] = "limit {{nodes.x.output.limit}}" };
        Assert.False(NodeBindings.TryResolveForNode("decision", mixed, scope, out _, out _, out var error));
        Assert.Contains("exactly one binding", error, StringComparison.Ordinal);

        var missing = new Dictionary<string, string> { ["Field"] = "v", ["Operator"] = "Equals", ["CompareWithBinding"] = "{{nodes.x.output.nothing}}" };
        Assert.False(NodeBindings.TryResolveForNode("decision", missing, scope, out _, out _, out error));
        Assert.Contains("CompareWithBinding", error, StringComparison.Ordinal);
    }

    /// <summary>The compare-with binding's node is retained for the run, and a decision with no such property is untouched.</summary>
    [Fact]
    public void Decision_CompareWith_IsCollected_AndFixedDecisionsAreUnchanged()
    {
        Assert.Contains("CompareWithBinding", NodeBindings.BindableKeys("decision"));
        NodeBindings.CollectReferences(
            new (string, IReadOnlyDictionary<string, string>)[]
            {
                ("decision", new Dictionary<string, string> { ["Field"] = "v", ["CompareWithBinding"] = "{{nodes.calc.output.tolerance}}" }),
            },
            out var nodeIds, out _);
        Assert.Equal(new[] { "calc" }, nodeIds);

        var fixedDecision = new Dictionary<string, string> { ["Field"] = "score", ["Operator"] = "GreaterThanOrEqual", ["ExpectedValue"] = "80" };
        Assert.True(NodeBindings.TryResolveForNode("decision", fixedDecision, Scope(), out var untouched, out var previous, out _));
        Assert.Same(fixedDecision, untouched);
        Assert.Null(previous);
    }

    /// <summary>A fixed-value decision behaves exactly as before: same JSON shape, case-insensitive equality, no CompareWith needed.</summary>
    [Fact]
    public async Task Decision_FixedValue_IsUnchanged()
    {
        var yes = await new DecisionNodeExecutor().ExecuteAsync(
            DecisionContext("{\"score\":85,\"status\":\"Ok\"}", ("Field", "score"), ("Operator", "GreaterThanOrEqual"), ("ExpectedValue", "80")), default);
        Assert.Equal(NodeExecutionStatus.Succeeded, yes.Status);

        var no = await new DecisionNodeExecutor().ExecuteAsync(
            DecisionContext("{\"score\":85,\"status\":\"Ok\"}", ("Field", "status"), ("Operator", "Equals"), ("ExpectedValue", "nope")), default);
        Assert.Equal(NodeExecutionStatus.Failed, no.Status);
        Assert.Null(no.ErrorCategory);
        Assert.Equal("{\"decisionField\":\"status\",\"matched\":false}", no.OutputPayloadJson);

        Assert.Throws<InvalidOperationException>(() => Infrastructure_Options_Parse(("Field", "score"), ("Operator", "Equals")));
    }

    private static void Infrastructure_Options_Parse(params (string Key, string Value)[] properties) =>
        AgentPlatform.AgentRunner.Infrastructure.Options.DecisionNodeOptions.FromProperties(properties.ToDictionary(p => p.Key, p => p.Value));

    // ------------------------------------------------------------------ revision cycle 1: security review S1, S3, S5, S6 and QA Q9

    /// <summary>S1: the reported worst case (10,000 rows, 50 lines of 490 products) is a Validation failure (TooMuchWork) well inside a generous bound, not a long CPU burn.</summary>
    [Fact]
    public async Task Executor_WorstCaseCpuShape_FailsQuickly_WithTooMuchWork()
    {
        var rows = "[" + string.Join(",", Enumerable.Repeat("{\"a\":1}", 10_000)) + "]";
        var product = string.Join("*", Enumerable.Repeat("r.a", 490));
        var values = string.Join("\n", Enumerable.Range(1, 50).Select(i => $"x{i} = {{{{nodes.src.output.rows}}}}.Sum(r => {product})"));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = await RunAsync(values, Scope(("src", "{\"rows\":" + rows + "}")));
        watch.Stop();

        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("units of work", result.ErrorMessage, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "took " + watch.Elapsed);
    }

    /// <summary>A calculator that never finishes on its own: it waits for the token, then reports TimedOut like the engine does.</summary>
    private sealed class WaitsForTheToken : IExpressionCalculator
    {
        public CalculationOutcome Calculate(string? expressions, IReadOnlyDictionary<string, string> bindingJsonByReference, CancellationToken cancellationToken = default)
        {
            cancellationToken.WaitHandle.WaitOne(TimeSpan.FromSeconds(30));
            var failure = new AgentPlatform.Expressions.Domain.ExpressionFailure(1, null, AgentPlatform.Expressions.Domain.ReasonCodes.TimedOut, "Line 1: the calculation took too long and was stopped.");
            return new CalculationOutcome(false, null, Array.Empty<AgentPlatform.Expressions.Domain.NamedValue>(), failure);
        }
    }

    /// <summary>S1 backstop: past the wall-clock deadline the step is a Validation failure naming the reason; a real cancellation of the activity propagates instead.</summary>
    [Fact]
    public async Task Executor_Deadline_IsAValidationFailure_AndRealCancellationPropagates()
    {
        var executor = new CalculateNodeExecutor(new WaitsForTheToken()) { Deadline = TimeSpan.FromMilliseconds(100) };
        var properties = new Dictionary<string, string> { ["Values"] = "a = 1" };
        var timedOut = await executor.ExecuteAsync(Context(properties), default);
        Assert.Equal(NodeErrorCategory.Validation, timedOut.ErrorCategory);
        Assert.Contains("took too long", timedOut.ErrorMessage, StringComparison.Ordinal);

        using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new CalculateNodeExecutor(new WaitsForTheToken()) { Deadline = TimeSpan.FromSeconds(30) }.ExecuteAsync(Context(properties), cancelled.Token));
    }

    /// <summary>S3: a lone surrogate in a bound value (a string, or a field of a row) fails the line that uses it as a Validation failure; nothing is thrown from the activity.</summary>
    [Theory]
    [InlineData("{\"s\":\"\\ud800\"}", "a = {{nodes.src.output.s}}")]
    [InlineData("{\"s\":\"x\\udc00\"}", "a = 1\nb = {{nodes.src.output.s}}")]
    [InlineData("{\"rows\":[{\"a\":\"\\udc00x\"}]}", "a = count({{nodes.src.output.rows}})")]
    public async Task Executor_LoneSurrogateInABoundValue_IsAValidationFailure_NamingTheLine(string output, string values)
    {
        var result = await RunAsync(values, Scope(("src", output)));

        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains($"Line {(values.Contains("b =", StringComparison.Ordinal) ? 2 : 1)}: ", result.ErrorMessage, StringComparison.Ordinal);
        Assert.Contains("not valid Unicode", result.ErrorMessage, StringComparison.Ordinal);
    }

    /// <summary>S3: the two-value Decision refuses a lone surrogate on either side with a Validation failure, never an exception.</summary>
    [Fact]
    public async Task Decision_TwoValues_LoneSurrogate_FailsWithValidation()
    {
        var right = await DecideAsync("{\"variance\":\"abc\"}", "Equals", "{{nodes.x.output.s}}", Scope(("x", "{\"s\":\"\\ud800\"}")));
        Assert.Equal(NodeErrorCategory.Validation, right.ErrorCategory);
        Assert.Contains("not valid Unicode", right.ErrorMessage, StringComparison.Ordinal);

        var left = await DecideAsync("{\"variance\":\"\\udc00x\"}", "Equals", "{{nodes.x.output.s}}", Scope(("x", "{\"s\":\"abc\"}")));
        Assert.Equal(NodeErrorCategory.Validation, left.ErrorCategory);

        var direct = DecisionTwoValueComparison.Evaluate("{\"v\":\"\\udc00\"}", "v", DecisionComparisonOperator.Equals, "\"\\ud800\"");
        Assert.False(direct.Ok);
    }

    /// <summary>S5: an authored CompareWithResolved or ValuesResolved is never trusted; only what the orchestrator resolves reaches the executor.</summary>
    [Fact]
    public async Task ReservedResolvedKeys_AreStrippedAndOverwritten()
    {
        // A Decision whose CompareWithBinding has no binding: the authored CompareWithResolved is removed, and the options refuse it.
        var forged = new Dictionary<string, string> { ["Field"] = "v", ["Operator"] = "Equals", ["CompareWithBinding"] = "limit", ["CompareWithResolved"] = "5" };
        Assert.True(NodeBindings.TryResolveForNode("decision", forged, Scope(), out var resolvedDecision, out _, out _));
        Assert.False(resolvedDecision.ContainsKey("CompareWithResolved"));
        Assert.Throws<InvalidOperationException>(() => AgentPlatform.AgentRunner.Infrastructure.Options.DecisionNodeOptions.FromProperties(resolvedDecision));
        Assert.Throws<InvalidOperationException>(() => AgentPlatform.AgentRunner.Infrastructure.Options.DecisionNodeOptions.FromProperties(forged));

        // A Calculate step: an authored ValuesResolved is removed when there are no references, and overwritten when there are.
        var noReferences = new Dictionary<string, string> { ["Values"] = "a = 1", ["ValuesResolved"] = "{\"x\":{\"v\":999}}" };
        Assert.True(NodeBindings.TryResolveForNode(CalculateNodeExecutor.NodeType, noReferences, Scope(), out var resolvedCalculate, out _, out _));
        Assert.False(resolvedCalculate.ContainsKey("ValuesResolved"));

        var scope = Scope(("po", "{\"price\":10}"));
        var withReference = new Dictionary<string, string> { ["Values"] = "a = {{nodes.po.output.price}}", ["ValuesResolved"] = "{\"nodes.po.output.price\":{\"v\":999}}" };
        Assert.True(NodeBindings.TryResolveForNode(CalculateNodeExecutor.NodeType, withReference, scope, out var overwritten, out _, out _));
        var result = await Executor().ExecuteAsync(Context(overwritten), default);
        Assert.Equal("{\"a\":10}", result.OutputPayloadJson);
    }

    /// <summary>S6 and S7: the total of resolved values is measured in UTF-8 bytes (non-ASCII text counts double) against the 512 KB cap; the value past the cap is recorded as not resolved.</summary>
    [Fact]
    public void ResolvedValues_TotalIsMeasuredInUtf8Bytes()
    {
        Assert.Equal(512 * 1024, CalculateBindings.MaxResolvedBytes);
        var accented = "{\"s\":\"" + new string('\u00e9', 90_000) + "\"}";
        var scope = Scope(("a", accented), ("b", accented), ("c", accented));
        Assert.True(accented.Length * 3 < CalculateBindings.MaxResolvedBytes, "in characters the three values would fit");
        Assert.True(CalculateBindings.TryResolve("x = {{nodes.a.output.s}}\ny = {{nodes.b.output.s}}\nz = {{nodes.c.output.s}}", scope, out var json));

        using var document = JsonDocument.Parse(json!);
        Assert.True(document.RootElement.GetProperty("nodes.a.output.s").TryGetProperty("v", out _));
        Assert.True(document.RootElement.GetProperty("nodes.b.output.s").TryGetProperty("v", out _));
        Assert.Contains("together are larger than", document.RootElement.GetProperty("nodes.c.output.s").GetProperty("e").GetString(), StringComparison.Ordinal);
    }

    private static string DistinctReferenceLines(int references) =>
        string.Join("\n", Enumerable.Range(0, (references + 1) / 2).Select(i => $"v{i + 1} = {{{{nodes.big.output.a{i + 1}}}}}" + (i * 2 + 1 < references ? $" + {{{{nodes.big.output.b{i + 1}}}}}" : string.Empty)));

    private static BindingScope BigScope()
    {
        var fields = string.Join(",", Enumerable.Range(1, 40).SelectMany(i => new[] { $"\"a{i}\":1", $"\"b{i}\":1" }));
        return Scope(("big", "{" + fields + ",\"pad\":\"" + new string('x', 200_000) + "\"}"));
    }

    /// <summary>N1: 64 distinct references resolve (and the step runs); 65 resolve NOTHING and the step fails with a Validation failure naming TooManyReferences and the line; fast either way.</summary>
    [Fact]
    public async Task ReferenceLimit_64Resolve_65ResolveNothingAndFailWithTheLine()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var at64 = DistinctReferenceLines(64);
        Assert.True(CalculateBindings.TryResolve(at64, BigScope(), out var json64));
        using (var document = JsonDocument.Parse(json64!))
        {
            Assert.Equal(64, document.RootElement.EnumerateObject().Count());
            Assert.All(document.RootElement.EnumerateObject(), p => Assert.True(p.Value.TryGetProperty("v", out _)));
        }

        Assert.Equal(NodeExecutionStatus.Succeeded, (await RunAsync(at64, BigScope())).Status);

        var at65 = DistinctReferenceLines(65);
        Assert.True(CalculateBindings.TryResolve(at65, BigScope(), out var json65));
        Assert.Equal("{}", json65);
        var result = await RunAsync(at65, BigScope());
        Assert.Equal(NodeExecutionStatus.Failed, result.Status);
        Assert.Equal(NodeErrorCategory.Validation, result.ErrorCategory);
        Assert.Contains("Line 33: this step uses more than 64 different values from the run.", result.ErrorMessage, StringComparison.Ordinal);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    /// <summary>N1: 1,500 different references over 50 lines (the original attack shape) resolve nothing and are fast.</summary>
    [Fact]
    public void ReferenceLimit_ManyCaseVariants_ResolveNothing_Quickly()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var lines = string.Join("\n", Enumerable.Range(1, 50).Select(i => $"v{i} = " + string.Join(" + ", Enumerable.Range(0, 30).Select(j => "{{nodes.big.output.k" + (i * 30 + j) + "}}"))));
        Assert.True(CalculateBindings.TryResolve(lines, BigScope(), out var json));
        Assert.Equal("{}", json);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
    }

    /// <summary>H4: the property names and error messages count in the 512 KB total, so two near-maximal values cannot both fit once their names are counted.</summary>
    [Fact]
    public void ResolvedValues_TotalCountsNamesAndMessages()
    {
        var text = "{\"s\":\"" + new string('a', 262_134) + "\"}";
        var scope = Scope(("a", text), ("b", text));
        Assert.True(CalculateBindings.TryResolve("x = {{nodes.a.output.s}}\ny = {{nodes.b.output.s}}", scope, out var json));
        using var document = JsonDocument.Parse(json!);
        Assert.True(document.RootElement.GetProperty("nodes.a.output.s").TryGetProperty("v", out _));
        Assert.Contains("together are larger than", document.RootElement.GetProperty("nodes.b.output.s").GetProperty("e").GetString(), StringComparison.Ordinal);
    }

    /// <summary>Q9: when a Decision has both an ExpectedValue and a CompareWithBinding, the binding wins and the ExpectedValue is ignored.</summary>
    [Fact]
    public async Task Decision_BothExpectedValueAndCompareWithBinding_TheBindingWins()
    {
        var properties = new Dictionary<string, string>
        {
            ["Field"] = "variance", ["Operator"] = "Equals", ["ExpectedValue"] = "999", ["CompareWithBinding"] = "{{nodes.calc.output.tolerance}}"
        };
        Assert.True(NodeBindings.TryResolveForNode("decision", properties, Scope(("calc", "{\"tolerance\":5}")), out var resolved, out var previousOverride, out var error), error);
        var context = DecisionContext(previousOverride ?? "{\"variance\":5}", resolved.Select(p => (p.Key, p.Value)).ToArray());
        var matches = await new DecisionNodeExecutor().ExecuteAsync(context, default);
        Assert.Equal(NodeExecutionStatus.Succeeded, matches.Status);

        var differs = await new DecisionNodeExecutor().ExecuteAsync(DecisionContext("{\"variance\":999}", resolved.Select(p => (p.Key, p.Value)).ToArray()), default);
        Assert.Equal(NodeExecutionStatus.Failed, differs.Status);
    }
}
