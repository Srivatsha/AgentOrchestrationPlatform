// File: ContentHashTests.cs
// Unit tests for ContentHash's value-equality semantics - what
// IWorkflowDefinitionStore.SaveDraftAsync's no-op check depends on. No database, no I/O.

using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Domain;

/// <summary>Unit tests for <see cref="ContentHash"/>'s value-equality semantics.</summary>
public class ContentHashTests
{
    /// <summary>Hashing the same string twice produces value-equal <see cref="ContentHash"/> instances.</summary>
    [Fact]
    public void Compute_SameInput_ProducesEqualHashes()
    {
        var a = ContentHash.Compute("{\"same\":\"json\"}");
        var b = ContentHash.Compute("{\"same\":\"json\"}");

        Assert.True(a.Equals(b));
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
    }

    /// <summary>Hashing two different strings produces unequal <see cref="ContentHash"/> instances.</summary>
    [Fact]
    public void Compute_DifferentInput_ProducesDifferentHashes()
    {
        var a = ContentHash.Compute("{\"a\":1}");
        var b = ContentHash.Compute("{\"a\":2}");

        Assert.False(a.Equals(b));
    }

    /// <summary>A byte array that isn't exactly 32 bytes long is rejected.</summary>
    [Fact]
    public void Constructor_RejectsWrongLength()
    {
        Assert.Throws<ArgumentException>(() => new ContentHash(new byte[16]));
    }
}
