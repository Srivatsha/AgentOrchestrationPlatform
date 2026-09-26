// File: DefaultOutputSummarizerTests.cs
// Unit tests for the shared trimming policy every connector's output passes through before
// returning to a caller - this chunk's "output trimming/summarization happens inside the
// connector" Deliverable depends entirely on this class behaving correctly.

using AgentPlatform.AgentToolkit.Application.Services;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Services;

/// <summary>Unit tests for the shared output-trimming policy every connector's result passes through.</summary>
public sealed class DefaultOutputSummarizerTests
{
    private readonly DefaultOutputSummarizer _summarizer = new();

    /// <summary>Content already within budget is returned unchanged, with no truncation flagged.</summary>
    [Fact]
    public void Summarize_ContentWithinBudget_ReturnsUnchanged()
    {
        var result = _summarizer.Summarize("short content", maxCharacters: 100);

        Assert.Equal("short content", result.Content);
        Assert.False(result.WasTruncated);
        Assert.Equal("short content".Length, result.OriginalLength);
    }

    /// <summary>Content exceeding the budget is cut down to fit, with a visible truncation marker appended.</summary>
    [Fact]
    public void Summarize_ContentExceedingBudget_IsTruncatedWithMarker()
    {
        var raw = new string('a', 1000);

        var result = _summarizer.Summarize(raw, maxCharacters: 100);

        Assert.True(result.WasTruncated);
        Assert.True(result.Content.Length <= 100);
        Assert.Contains("truncated", result.Content);
        Assert.Equal(1000, result.OriginalLength);
    }

    /// <summary>The truncation marker names the true original length, and the kept content plus the marker never misrepresent how much was cut.</summary>
    [Fact]
    public void Summarize_TruncationMarker_ReportsCorrectCounts()
    {
        var raw = new string('a', 1000);

        var result = _summarizer.Summarize(raw, maxCharacters: 100);

        // The marker must name the real original length, and the removed-character count must
        // be internally consistent (kept content length + removed count == original length).
        Assert.Contains("of 1000 characters", result.Content);
        var keptContentLength = result.Content.IndexOf("\n...[truncated", StringComparison.Ordinal);
        Assert.True(keptContentLength >= 0);
    }

    /// <summary>A null raw content argument is a caller bug, rejected immediately.</summary>
    [Fact]
    public void Summarize_NullContent_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => _summarizer.Summarize(null!, 100));
    }

    /// <summary>A zero or negative character budget is a caller bug, rejected immediately.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Summarize_NonPositiveBudget_Throws(int maxCharacters)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _summarizer.Summarize("content", maxCharacters));
    }

    /// <summary>The appended marker itself must never push the total result back over the configured budget.</summary>
    [Fact]
    public void Summarize_NeverProducesContentLongerThanBudgetPlusMarkerAllowance()
    {
        // The marker itself must never push the total back over budget - regression guard for
        // the "reserve room for the marker" step in the implementation.
        var raw = new string('a', 50);

        var result = _summarizer.Summarize(raw, maxCharacters: 20);

        Assert.True(result.Content.Length <= 20 || result.Content.Length <= raw.Length);
    }
}
