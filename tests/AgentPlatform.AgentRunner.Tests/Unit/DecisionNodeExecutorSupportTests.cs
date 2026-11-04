// File: DecisionNodeExecutorSupportTests.cs
// Unit tests for the pure evaluation logic shared by every decision node in a graph (both of the
// sample workflow's "Data valid?" and "Approved?" nodes share this one class - see that file's
// own header). No DTF, no I/O - a plain static method under test.

namespace AgentPlatform.AgentRunner.Tests.Unit;

using AgentPlatform.AgentRunner.Application.Services;

using Xunit;

/// <summary>Exercises <see cref="DecisionNodeExecutorSupport.Evaluate"/> directly.</summary>
public sealed class DecisionNodeExecutorSupportTests
{
    /// <summary>The GreaterThanOrEqual comparison used by the sample workflow's "Data valid?" node against the Harness's own visitCount field.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void Evaluate_GreaterThanOrEqual_ComparesNumerically(int visitCount, bool expected)
    {
        var json = $"{{\"visitCount\":{visitCount}}}";

        var result = DecisionNodeExecutorSupport.Evaluate(json, "visitCount", DecisionComparisonOperator.GreaterThanOrEqual, "2");

        Assert.Equal(expected, result);
    }

    /// <summary>The case-insensitive string-equality comparison used by the sample workflow's "Approved?" node against the Human Approval node's own decision field.</summary>
    [Theory]
    [InlineData("Approved", true)]
    [InlineData("approved", true)]
    [InlineData("Rejected", false)]
    public void Evaluate_Equals_ComparesCaseInsensitively(string decision, bool expected)
    {
        var json = $"{{\"decision\":\"{decision}\"}}";

        var result = DecisionNodeExecutorSupport.Evaluate(json, "decision", DecisionComparisonOperator.Equals, "Approved");

        Assert.Equal(expected, result);
    }

    /// <summary>Every operator Studio's decision node offers evaluates, including at the boundary. The operator names are parsed from authored text, so they are written out here rather than taken from the enum.</summary>
    [Theory]
    [InlineData("NotEquals", 7, true)]
    [InlineData("NotEquals", 5, false)]
    [InlineData("GreaterThan", 7, true)]
    [InlineData("GreaterThan", 5, false)]
    [InlineData("GreaterThanOrEqual", 5, true)]
    [InlineData("GreaterThanOrEqual", 4, false)]
    [InlineData("LessThan", 4, true)]
    [InlineData("LessThan", 5, false)]
    [InlineData("LessThanOrEqual", 5, true)]
    [InlineData("LessThanOrEqual", 7, false)]
    public void Evaluate_EveryStudioOperator_ComparesAgainstFive(string operatorName, int value, bool expected)
    {
        var comparison = Enum.Parse<DecisionComparisonOperator>(operatorName);

        Assert.Equal(expected, DecisionNodeExecutorSupport.Evaluate($"{{\"v\":{value}}}", "v", comparison, "5"));
    }

    /// <summary>A non-numeric expected value is an authoring mistake, reported as one rather than as a bare format error.</summary>
    [Fact]
    public void Evaluate_OrderingWithNonNumericExpectedValue_NamesTheMistake()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => DecisionNodeExecutorSupport.Evaluate("{\"v\":1}", "v", DecisionComparisonOperator.LessThan, "soon"));

        Assert.Contains("'soon'", ex.Message);
    }

    /// <summary>A decision node with nothing upstream to evaluate is a graph-authoring error, surfaced loudly rather than defaulting to a branch.</summary>
    [Fact]
    public void Evaluate_NullPreviousOutput_Throws()
    {
        Assert.Throws<InvalidOperationException>(
            () => DecisionNodeExecutorSupport.Evaluate(null, "decision", DecisionComparisonOperator.Equals, "Approved"));
    }

    /// <summary>A missing configured field is also a graph-authoring error, never silently treated as "no".</summary>
    [Fact]
    public void Evaluate_MissingField_Throws()
    {
        Assert.Throws<InvalidOperationException>(
            () => DecisionNodeExecutorSupport.Evaluate("{\"other\":1}", "decision", DecisionComparisonOperator.Equals, "Approved"));
    }
}
