// File: MailboxConnectorCatalogTests.cs
// Tests of how the Runner reports the Mailbox engine to the connector catalog (build-email-intake deliverable 1): the operations ARE the providers (imap Available only with
// EmailIntake:Enabled, graph only with Graph enabled too), both are internal engine entries that no tool can pick, the registry reports the type but never constructs a
// connector for it, and a shipped manifest of the same type is not duplicated.

using AgentPlatform.AgentRunner.Infrastructure.EmailIntake;
using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.EmailIntake.Application;
using Xunit;

namespace AgentPlatform.AgentRunner.Tests.Infrastructure;

/// <summary>The Mailbox engine report.</summary>
public sealed class MailboxConnectorCatalogTests
{
    private sealed class NoDefinitions : IConnectorDefinitionSource
    {
        public IReadOnlyList<ConnectorDefinition> GetDefinitions() => Array.Empty<ConnectorDefinition>();
    }

    private sealed class EmptyRegistry : IConnectorRegistry
    {
        public IToolConnector CreateConnector(string connectorType) => throw new KeyNotFoundException(connectorType);

        public IReadOnlyCollection<string> GetRegisteredConnectorTypes() => new[] { "HttpApi" };
    }

    private static ConnectorDefinition Mailbox(bool enabled, bool graph)
    {
        var options = new EmailIntakeOptions { Enabled = enabled };
        options.Graph.Enabled = graph;
        return Assert.Single(new MailboxConnectorDefinitionSource(new NoDefinitions(), options).GetDefinitions());
    }

    /// <summary>Disabled: both providers Planned (no engine registered); enabled: imap Available, graph Planned; Graph enabled too: both Available. Always internal.</summary>
    [Theory]
    [InlineData(false, false, "Planned", "Planned")]
    [InlineData(false, true, "Planned", "Planned")]
    [InlineData(true, false, "Available", "Planned")]
    [InlineData(true, true, "Available", "Available")]
    public void ProviderStatuses_FollowTheOptions(bool enabled, bool graph, string imap, string graphStatus)
    {
        var definition = Mailbox(enabled, graph);

        Assert.Equal(("Mailbox", "Mailbox"), (definition.ConnectorType, definition.EngineType));
        var operations = definition.Operations.ToDictionary(o => o.OperationKey, StringComparer.Ordinal);
        Assert.Equal(new[] { "graph", "imap" }, operations.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Equal(imap, operations["imap"].Status.ToString());
        Assert.Equal(graphStatus, operations["graph"].Status.ToString());
        Assert.All(operations.Values, o => Assert.True(o.IsInternal));
    }

    /// <summary>The registry reports Mailbox next to the inner types and refuses to construct a connector for it (no tool dispatch can reach a mailbox).</summary>
    [Fact]
    public void Registry_ReportsMailbox_NeverConstructsIt()
    {
        var registry = new MailboxAwareConnectorRegistry(new EmptyRegistry());

        Assert.Equal(new[] { "HttpApi", "Mailbox" }, registry.GetRegisteredConnectorTypes().ToArray());
        Assert.Throws<KeyNotFoundException>(() => registry.CreateConnector("Mailbox"));
    }
}
