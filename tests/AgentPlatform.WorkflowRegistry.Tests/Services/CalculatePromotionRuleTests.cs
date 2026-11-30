// File: CalculatePromotionRuleTests.cs
// The promotion gate for the Calculate step and the Decision's compare-with binding (build-calculate-step): PromotionGraphValidator knows transform.calculate, requires Values,
// parses every line with the expression engine and refuses a bad one with its LINE NUMBER and reason (an unknown name or function, a syntax error, a duplicate name, a limit),
// checks the bindings inside the lines, and, for a Decision whose CompareWithBinding is set, needs no fixed ExpectedValue but requires exactly one well-formed binding to a step
// that runs before it. A Decision with a fixed ExpectedValue is checked exactly as before. Pure code over real graph documents.

using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Enums;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Services;

/// <summary>Promotion rules for Calculate and the two-value Decision.</summary>
public sealed class CalculatePromotionRuleTests
{
    private static readonly (string, string)[] NoScopes = Array.Empty<(string, string)>();

    private static GraphNode Node(string id, string type, params (string Key, string Value)[] properties) =>
        new(id, type, id, properties.ToDictionary(p => p.Key, p => p.Value));

    private static GraphEdge Edge(string from, string to, EdgeConditionType condition = EdgeConditionType.Always) => new($"{from}-{to}-{condition}", from, to, condition);

    /// <summary>emit, calc, decide, then two ends.</summary>
    private static WorkflowGraphDocument Graph(string values, params (string Key, string Value)[] decisionProperties) => new(
        "src",
        new[]
        {
            Node("src", "transform.set", ("Fields", "a = 1")),
            Node("calc", "transform.calculate", ("Values", values)),
            Node("decide", "decision", decisionProperties),
            Node("yes", "terminal"),
            Node("no", "terminal"),
        },
        new[] { Edge("src", "calc"), Edge("calc", "decide"), Edge("decide", "yes", EdgeConditionType.OnSuccess), Edge("decide", "no", EdgeConditionType.OnFailure) });

    private static readonly (string, string)[] FixedDecision = { ("Field", "v"), ("Operator", "Equals"), ("ExpectedValue", "1") };

    private static IReadOnlyList<PromotionIssue> Issues(WorkflowGraphDocument graph) => PromotionGraphValidator.Validate(graph, NoScopes);

    /// <summary>A valid Calculate step with bindings to an earlier step passes with no issue at all.</summary>
    [Fact]
    public void ValidCalculate_Passes()
    {
        var issues = Issues(Graph("variance = {{nodes.src.output.price}} - 10\nok = abs(variance) <= 0.5\nlabel = join(\"v=\", variance)", FixedDecision));
        Assert.Empty(issues);
    }

    /// <summary>The type is known (never UNKNOWN_NODE_TYPE) and Values is required: missing and blank are MISSING_REQUIRED_PROPERTY.</summary>
    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(true, "  \n ")]
    public void MissingOrBlankValues_IsRefused(bool present, string value)
    {
        var node = present ? Node("calc", "transform.calculate", ("Values", value)) : Node("calc", "transform.calculate");
        var graph = new WorkflowGraphDocument("calc", new[] { node, Node("end", "terminal") }, new[] { Edge("calc", "end") });

        var issues = Issues(graph);

        Assert.Contains(issues, i => i.Code == "MISSING_REQUIRED_PROPERTY" && i.NodeId == "calc" && i.Message.Contains("Values", StringComparison.Ordinal));
        Assert.DoesNotContain(issues, i => i.Code == "UNKNOWN_NODE_TYPE");
    }

    /// <summary>Each refused line is its own issue naming the node, the line number and the reason.</summary>
    [Theory]
    [InlineData("a = 1 +", 1, "expected a value but found the end of the expression")]
    [InlineData("a = 1\nb = nope + 1", 2, "unknown name 'nope'")]
    [InlineData("a = 1\n\nb = foo(1)", 3, "unknown function 'foo'")]
    [InlineData("a = abs(1, 2)", 1, "'abs' expects 1 argument but got 2")]
    [InlineData("a = 1\na = 2", 2, "'a' is already defined on an earlier line")]
    [InlineData("a = 5 − 3", 1, "character 'U+2212' is not allowed here")]
    [InlineData("1a = 3", 1, "the name before '=' is not valid")]
    [InlineData("a = sum({{nodes.src.output.rows}}, 5)", 1, "needs a text literal such as")]
    public void BadLines_AreRefused_WithLineNumberAndReason(string values, int line, string reason)
    {
        var issue = Assert.Single(Issues(Graph(values, FixedDecision)));

        Assert.Equal(CalculateRules.ExpressionInvalidCode, issue.Code);
        Assert.Equal("calc", issue.NodeId);
        Assert.Contains($"Line {line}: ", issue.Message, StringComparison.Ordinal);
        Assert.Contains(reason, issue.Message, StringComparison.Ordinal);
    }

    private static string DistinctReferenceLines(int references) =>
        string.Join("\n", Enumerable.Range(0, (references + 1) / 2).Select(i => $"v{i + 1} = {{{{nodes.src.output.a{i + 1}}}}}" + (i * 2 + 1 < references ? $" + {{{{nodes.src.output.b{i + 1}}}}}" : string.Empty)));

    /// <summary>N1: a step with 65 different references is refused at promotion with the line number of the first one over the limit; 64 passes.</summary>
    [Fact]
    public void MoreThan64DifferentReferences_IsRefused_WithTheLine_And64Passes()
    {
        Assert.Empty(Issues(Graph(DistinctReferenceLines(64), FixedDecision)).Where(i => i.Code == CalculateRules.ExpressionInvalidCode));

        var issue = Assert.Single(Issues(Graph(DistinctReferenceLines(65), FixedDecision)).Where(i => i.Code == CalculateRules.ExpressionInvalidCode));
        Assert.Equal("calc", issue.NodeId);
        Assert.Contains("Line 33: this step uses more than 64 different values from the run.", issue.Message, StringComparison.Ordinal);
    }

    /// <summary>The issue text carries the improved message: the line, the exact name and a "Did you mean" suggestion an assistant can act on.</summary>
    [Fact]
    public void BadName_IssueText_CarriesTheSuggestion()
    {
        var issue = Assert.Single(Issues(Graph("poPrice = 10\ntotal = poPrise * 2", FixedDecision)));

        Assert.Equal(CalculateRules.ExpressionInvalidCode, issue.Code);
        Assert.Contains("Line 2: unknown name 'poPrise'. Did you mean 'poPrice'?", issue.Message, StringComparison.Ordinal);
    }

    /// <summary>The new syntax is accepted by promotion: aliases, ternary, row lambdas, indexing and text methods.</summary>
    [Fact]
    public void AliasAndLambdaSyntax_PassesPromotion()
    {
        var values = "tol = 0.5\nsum_ok = {{nodes.src.output.rows}}.Sum(r => r.UnitPrice * r.Qty) > tol && !({{nodes.src.output.rows}}.Count() == 0)\nfirst = {{nodes.src.output.rows}}[0].Name.ToUpper()\nlabel = sum_ok ? string.Join(\"-\", \"ok\", first) : \"bad\"";
        Assert.Empty(Issues(Graph(values, FixedDecision)).Where(i => i.Code == CalculateRules.ExpressionInvalidCode));
    }

    /// <summary>Every bad line is reported, not only the first.</summary>
    [Fact]
    public void EveryBadLine_IsReported()
    {
        var issues = Issues(Graph("a = (\nb = 1\nc = zz", FixedDecision)).Where(i => i.Code == CalculateRules.ExpressionInvalidCode).ToList();
        Assert.Equal(2, issues.Count);
        Assert.Contains("Line 1: ", issues[0].Message, StringComparison.Ordinal);
        Assert.Contains("Line 3: ", issues[1].Message, StringComparison.Ordinal);
    }

    /// <summary>The limits are promotion errors too: 51 lines, a nesting of 33.</summary>
    [Fact]
    public void Limits_AreRefused()
    {
        var tooManyLines = string.Join("\n", Enumerable.Range(1, 51).Select(i => $"v{i} = {i}"));
        Assert.Contains(Issues(Graph(tooManyLines, FixedDecision)), i => i.Code == CalculateRules.ExpressionInvalidCode && i.Message.Contains("Line 51: ", StringComparison.Ordinal));
        var tooDeep = "a = " + new string('(', 33) + "1" + new string(')', 33);
        Assert.Contains(Issues(Graph(tooDeep, FixedDecision)), i => i.Code == CalculateRules.ExpressionInvalidCode && i.Message.Contains("nested more than 32 levels", StringComparison.Ordinal));
    }

    /// <summary>A runtime-only problem (divide by zero, text arithmetic) is not a promotion error, and braces inside text are not bindings.</summary>
    [Fact]
    public void RuntimeProblems_AreNotPromotionErrors_AndTextBracesAreNotBindings()
    {
        Assert.Empty(Issues(Graph("a = 1 / 0\nb = \"x\" + 1\nc = \"{{not.a.binding\"", FixedDecision)));
    }

    /// <summary>A malformed binding in a line is refused with the line number; a reference to a step that does not run before is refused too.</summary>
    [Fact]
    public void BindingsInLines_AreChecked()
    {
        var malformed = Issues(Graph("a = 1\nb = {{nodes..output}} + 1", FixedDecision));
        var issue = Assert.Single(malformed, i => i.Code == CalculateRules.BindingInvalidCode);
        Assert.Contains("line 2", issue.Message, StringComparison.Ordinal);

        var notUpstream = Issues(Graph("a = {{nodes.yes.output.x}} + 1\nb = {{nodes.calc.output.a}}", FixedDecision));
        Assert.Equal(2, notUpstream.Count(i => i.Code == "BINDING_NODE_NOT_UPSTREAM"));
        Assert.All(notUpstream.Where(i => i.Code == "BINDING_NODE_NOT_UPSTREAM"), i => Assert.Contains("line ", i.Message, StringComparison.Ordinal));

        Assert.Empty(Issues(Graph("a = {{input.x}} + {{assets.Rate}} + {{nodes.src.output.y}}", FixedDecision)));
    }

    /// <summary>A Decision that compares with another value needs no ExpectedValue; one binding to an earlier step passes.</summary>
    [Fact]
    public void Decision_CompareWithBinding_NeedsNoExpectedValue()
    {
        var issues = Issues(Graph("t = 1", ("Field", "{{nodes.calc.output.t}}"), ("Operator", "GreaterThan"), ("CompareWithBinding", "{{nodes.src.output.limit}}")));
        Assert.Empty(issues);
    }

    /// <summary>Q9: a Decision with both an ExpectedValue and a CompareWithBinding is allowed; the binding wins at run time (documented), so promotion raises no issue.</summary>
    [Fact]
    public void Decision_BothExpectedValueAndCompareWithBinding_IsAllowed_TheBindingWins()
    {
        var issues = Issues(Graph("t = 1", ("Field", "v"), ("Operator", "Equals"), ("ExpectedValue", "5"), ("CompareWithBinding", "{{nodes.src.output.limit}}")));
        Assert.Empty(issues);
    }

    /// <summary>A decision with neither a fixed value nor a compare-with is still refused (MISSING_REQUIRED_PROPERTY for ExpectedValue), as before.</summary>
    [Fact]
    public void Decision_WithNeitherValue_IsStillRefused()
    {
        var issues = Issues(Graph("t = 1", ("Field", "v"), ("Operator", "Equals")));
        Assert.Contains(issues, i => i.Code == "MISSING_REQUIRED_PROPERTY" && i.NodeId == "decide" && i.Message.Contains("ExpectedValue", StringComparison.Ordinal));

        var blankCompareWith = Issues(Graph("t = 1", ("Field", "v"), ("Operator", "Equals"), ("CompareWithBinding", "  ")));
        Assert.Contains(blankCompareWith, i => i.Code == "MISSING_REQUIRED_PROPERTY" && i.NodeId == "decide");
    }

    /// <summary>The compare-with must be exactly one well-formed binding to a step that runs before the decision.</summary>
    [Theory]
    [InlineData("limit", "exactly one value")]
    [InlineData("limit {{nodes.src.output.limit}}", "exactly one value")]
    [InlineData("{{nodes.src.output.a}}{{nodes.src.output.b}}", "exactly one value")]
    [InlineData("{{nodes..output}}", "not a valid binding")]
    [InlineData("{{nodes.yes.output.x}}", "not a step that runs before it")]
    [InlineData("{{nodes.decide.output.x}}", "not a step that runs before it")]
    public void Decision_CompareWithBinding_MustBeOneUpstreamBinding(string value, string reason)
    {
        var issues = Issues(Graph("t = 1", ("Field", "v"), ("Operator", "Equals"), ("CompareWithBinding", value)));

        var issue = Assert.Single(issues.Where(i => i.Code is CalculateRules.CompareWithInvalidCode or "BINDING_NODE_NOT_UPSTREAM"));
        Assert.Equal("decide", issue.NodeId);
        Assert.Contains(reason, issue.Message, StringComparison.Ordinal);
    }

    /// <summary>A decision with a fixed ExpectedValue is unchanged: no new issue for it, with or without a binding-looking fixed value.</summary>
    [Fact]
    public void Decision_FixedValue_IsUnchanged()
    {
        Assert.Empty(Issues(Graph("t = 1", FixedDecision)));
        Assert.Empty(Issues(Graph("t = 1", ("Field", "{{nodes.calc.output.t}}"), ("Operator", "Equals"), ("ExpectedValue", "1"))));
    }
}
