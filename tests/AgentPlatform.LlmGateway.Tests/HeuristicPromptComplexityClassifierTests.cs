// File: HeuristicPromptComplexityClassifierTests.cs
// Proves each of HeuristicPromptComplexityClassifier's own documented rules independently - this
// is pure logic over plain strings, so every case here needs no fake/mock collaborator at all.

namespace AgentPlatform.LlmGateway.Tests;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Services;

using Xunit;

public sealed class HeuristicPromptComplexityClassifierTests
{
    private readonly HeuristicPromptComplexityClassifier _classifier = new();

    [Fact]
    public void Classify_ShortNarrowRequest_ReturnsSimpleHint()
    {
        var messages = new[]
        {
            new LlmMessage("system", "Current workflow graph (JSON):\n{\"nodes\":[]}"),
            new LlmMessage("user", "Rename this node to 'Validate Input'."),
        };

        Assert.Equal(HeuristicPromptComplexityClassifier.SimpleHint, _classifier.Classify(messages));
    }

    [Fact]
    public void Classify_LatestMessageContainsComplexSignalPhrase_ReturnsComplexHint()
    {
        var messages = new[]
        {
            new LlmMessage("system", "Current workflow graph (JSON):\n{\"nodes\":[]}"),
            new LlmMessage("user", "Can you redesign this workflow to add error handling for the payment step?"),
        };

        Assert.Equal(HeuristicPromptComplexityClassifier.ComplexHint, _classifier.Classify(messages));
    }

    [Fact]
    public void Classify_LongLatestMessage_ReturnsComplexHintEvenWithoutASignalPhrase()
    {
        var longMessage = string.Concat(Enumerable.Repeat("This is a detailed description of what I want. ", 10)); // > 400 chars, no signal phrase

        var messages = new[]
        {
            new LlmMessage("system", "Current workflow graph (JSON):\n{\"nodes\":[]}"),
            new LlmMessage("user", longMessage),
        };

        Assert.True(longMessage.Length > 400);
        Assert.Equal(HeuristicPromptComplexityClassifier.ComplexHint, _classifier.Classify(messages));
    }

    [Fact]
    public void Classify_LargeEmbeddedGraphInSystemMessage_ReturnsComplexHintEvenForAShortUserMessage()
    {
        var largeGraphJson = "{\"nodes\":[" + string.Concat(Enumerable.Repeat("{\"nodeId\":\"n\",\"nodeType\":\"toolkit.http\"},", 200)) + "]}";

        var messages = new[]
        {
            new LlmMessage("system", "Current workflow graph (JSON):\n" + largeGraphJson),
            new LlmMessage("user", "What does this do?"),
        };

        Assert.Equal(HeuristicPromptComplexityClassifier.ComplexHint, _classifier.Classify(messages));
    }

    [Fact]
    public void Classify_NoUserMessageYet_ReturnsSimpleHint_NeverThrows()
    {
        var messages = new[] { new LlmMessage("system", "Current workflow graph (JSON):\n{\"nodes\":[]}") };

        Assert.Equal(HeuristicPromptComplexityClassifier.SimpleHint, _classifier.Classify(messages));
    }

    [Fact]
    public void Classify_OnlyLatestUserMessageMatters_NotEarlierTurnsInTheConversation()
    {
        var messages = new[]
        {
            new LlmMessage("system", "Current workflow graph (JSON):\n{\"nodes\":[]}"),
            new LlmMessage("user", "Can you redesign this entire workflow?"),
            new LlmMessage("assistant", "Sure, here's a suggestion..."),
            new LlmMessage("user", "Thanks, rename it to 'Final'."),
        };

        Assert.Equal(HeuristicPromptComplexityClassifier.SimpleHint, _classifier.Classify(messages));
    }
}
