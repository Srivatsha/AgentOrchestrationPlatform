// File: ConnectorOperationRuleDocumentsTests.cs
// Unit tests for the "has a runtime" rule after build-pdf-document-reading: HasRuntime is true for exactly the ordinal pairs HttpApi+request,
// HttpApi+definition and Documents+read_document, and the new IsReadDocument helper uses the same ordinal, untrimmed discipline (so "documents",
// "Read_Document" and " read_document " never run or promote, although the case-insensitive SQL catalog lookup would call them Available).

using AgentPlatform.AgentCatalog.Domain.Rules;
using Xunit;

namespace AgentPlatform.AgentCatalog.Tests.Unit;

/// <summary>Rule tests for the Documents connector; see the file header.</summary>
public sealed class ConnectorOperationRuleDocumentsTests
{
    /// <summary>Exactly the exact pair Documents + read_document is a read_document runtime, and it counts as having a runtime.</summary>
    [Theory]
    [InlineData("Documents", "read_document", true)]
    [InlineData("documents", "read_document", false)]
    [InlineData("DOCUMENTS", "read_document", false)]
    [InlineData("Documents", "Read_Document", false)]
    [InlineData("Documents", " read_document ", false)]
    [InlineData(" Documents", "read_document", false)]
    [InlineData("Documents", "request", false)]
    [InlineData("Documents", null, false)]
    [InlineData(null, "read_document", false)]
    [InlineData("HttpApi", "read_document", false)]
    public void IsReadDocument_IsExactAndOrdinal(string? connectorType, string? operationKey, bool expected)
    {
        Assert.Equal(expected, ConnectorOperationRule.IsReadDocument(connectorType, operationKey));
        Assert.Equal(expected, ConnectorOperationRule.HasRuntime(connectorType, operationKey));
    }

    /// <summary>The earlier runtimes are unchanged, and Documents has no default operation (a Documents tool must name its operation).</summary>
    [Fact]
    public void ExistingRuntimes_AreUnchanged_AndDocumentsHasNoDefaultOperation()
    {
        Assert.True(ConnectorOperationRule.HasRuntime("HttpApi", "request"));
        Assert.True(ConnectorOperationRule.HasRuntime("HttpApi", "definition"));
        Assert.False(ConnectorOperationRule.HasRuntime("HttpApi", "other"));
        Assert.False(ConnectorOperationRule.IsLegacyRequest("Documents", "read_document"));
        Assert.False(ConnectorOperationRule.IsDefinition("Documents", "read_document"));
        Assert.Null(ConnectorOperationRule.DefaultOperationKey("Documents"));
        Assert.Null(ConnectorOperationRule.EffectiveOperationKey("Documents", null));
        Assert.False(ConnectorOperationRule.HasRuntime("Documents", ConnectorOperationRule.EffectiveOperationKey("Documents", null)));
    }
}
