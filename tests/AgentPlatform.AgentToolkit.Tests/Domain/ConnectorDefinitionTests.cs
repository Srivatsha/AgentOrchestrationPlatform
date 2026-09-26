// File: ConnectorDefinitionTests.cs
// Unit tests for the Domain entity's own validation invariants - construction is the only way
// to get a ConnectorDefinition, so these tests are the whole contract surface.

using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Domain.Enums;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Domain;

/// <summary>Unit tests for the Domain entity's construction-time validation invariants.</summary>
public sealed class ConnectorDefinitionTests
{
    /// <summary>Valid, well-formed input constructs successfully and exposes exactly what was passed in.</summary>
    [Fact]
    public void Constructor_ValidInput_ConstructsSuccessfully()
    {
        var definition = new ConnectorDefinition("HttpApi", "Generic HTTP/REST API", "1.0.0", Array.Empty<ConnectorCapabilityKind>());

        Assert.Equal("HttpApi", definition.ConnectorType);
        Assert.Equal("Generic HTTP/REST API", definition.DisplayName);
        Assert.Equal("1.0.0", definition.Version);
        Assert.Empty(definition.Capabilities);
        Assert.False(definition.SupportsScreenshot());
    }

    /// <summary>An empty or whitespace-only ConnectorType, DisplayName, or Version is rejected.</summary>
    [Theory]
    [InlineData("", "DisplayName", "1.0.0")]
    [InlineData("Type", "", "1.0.0")]
    [InlineData("Type", "DisplayName", "")]
    [InlineData("   ", "DisplayName", "1.0.0")]
    public void Constructor_EmptyOrWhitespaceField_Throws(string connectorType, string displayName, string version)
    {
        Assert.Throws<ArgumentException>(() =>
            new ConnectorDefinition(connectorType, displayName, version, Array.Empty<ConnectorCapabilityKind>()));
    }

    /// <summary>A ConnectorType longer than the DB column's NVARCHAR(100) width is rejected in Domain, before ever reaching SQL Server.</summary>
    [Fact]
    public void Constructor_ConnectorTypeExceedsColumnWidth_Throws()
    {
        var tooLong = new string('x', 101);

        Assert.Throws<ArgumentException>(() =>
            new ConnectorDefinition(tooLong, "DisplayName", "1.0.0", Array.Empty<ConnectorCapabilityKind>()));
    }

    /// <summary>A duplicate capability in the input list is collapsed to one, matching the DB's (ConnectorId, Capability) primary key.</summary>
    [Fact]
    public void Constructor_DuplicateCapabilities_AreDeduplicated()
    {
        var definition = new ConnectorDefinition("web.playwright", "Browser Automation", "1.0.0",
            new[] { ConnectorCapabilityKind.Screenshot, ConnectorCapabilityKind.Screenshot, ConnectorCapabilityKind.FileUpload });

        Assert.Equal(2, definition.Capabilities.Count);
    }

    /// <summary>SupportsScreenshot reports true exactly when the Screenshot capability is declared.</summary>
    [Fact]
    public void SupportsScreenshot_WhenCapabilityDeclared_ReturnsTrue()
    {
        var definition = new ConnectorDefinition("web.playwright", "Browser Automation", "1.0.0",
            new[] { ConnectorCapabilityKind.Screenshot });

        Assert.True(definition.SupportsScreenshot());
    }
}
