// File: tests for the Domain TokenBudget value object - the fit-check both AgentHarnessService's
// pre-call budget check and SlidingWindowContextCompactor's post-compaction check both rely on.

using AgentPlatform.AgentHarness.Domain.ValueObjects;
using Xunit;

namespace AgentPlatform.AgentHarness.Tests;

/// <summary>Tests for <see cref="TokenBudget"/>.</summary>
public class TokenBudgetTests
{
    /// <summary>Proves MaxPromptTokens is exactly the context window minus the completion reservation.</summary>
    [Fact]
    public void Create_ComputesMaxPromptTokens_AsContextMinusReservation()
    {
        var budget = TokenBudget.Create(1000, 200);

        Assert.Equal(800, budget.MaxPromptTokens);
    }

    /// <summary>Proves Fits is a boundary-correct (inclusive) comparison against MaxPromptTokens, both just under, exactly at, and just over the limit.</summary>
    /// <param name="estimatedTokens">The candidate prompt size to check.</param>
    /// <param name="expected">Whether it should be reported as fitting.</param>
    [Theory]
    [InlineData(799, true)]
    [InlineData(800, true)]
    [InlineData(801, false)]
    public void Fits_ComparesAgainstMaxPromptTokens(int estimatedTokens, bool expected)
    {
        var budget = TokenBudget.Create(1000, 200);

        Assert.Equal(expected, budget.Fits(estimatedTokens));
    }

    /// <summary>Proves a non-positive context window is rejected at construction rather than producing a budget nothing can ever fit.</summary>
    [Fact]
    public void Create_WithNonPositiveContextWindow_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TokenBudget.Create(0, 10));
    }

    /// <summary>Proves a reservation that leaves zero room for a prompt is rejected at construction rather than failing silently on every later call.</summary>
    [Fact]
    public void Create_WithReservationConsumingTheWholeWindow_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TokenBudget.Create(500, 500));
    }
}
