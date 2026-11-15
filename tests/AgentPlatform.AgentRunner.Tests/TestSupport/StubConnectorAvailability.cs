// File: StubConnectorAvailability.cs
// Test doubles for IConnectorAvailabilityReader, for UNIT tests whose subject is something other than the catalog check
// (session ordering, error mapping, log content). The availability behaviour itself is proved against the real SQL reader in
// ToolkitNodeCatalogCheckRealDatabaseTests. AlwaysAvailable answers like the seeded HttpApi request row; Unreachable throws like
// a database that cannot be reached.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using AgentPlatform.AgentCatalog.Application.Interfaces;
using AgentPlatform.AgentCatalog.Domain.Rules;

/// <summary>Answers "Available" for HttpApi request and nothing else; used where the catalog is not the subject.</summary>
public sealed class AlwaysAvailableConnectorReader : IConnectorAvailabilityReader
{
    /// <inheritdoc/>
    public Task<ConnectorAvailability> GetAsync(string connectorType, string? operationKey, CancellationToken cancellationToken)
    {
        var key = ConnectorOperationRule.EffectiveOperationKey(connectorType, operationKey);
        return Task.FromResult(new ConnectorAvailability(connectorType, key, "Available", true));
    }
}

/// <summary>Always throws, like an unreachable catalog database.</summary>
public sealed class UnreachableConnectorReader : IConnectorAvailabilityReader
{
    /// <inheritdoc/>
    public Task<ConnectorAvailability> GetAsync(string connectorType, string? operationKey, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("simulated catalog outage");
}
