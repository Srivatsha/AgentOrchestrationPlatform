// File: ConnectorRegistrationServiceTests.cs
// Unit tests for the use-case layer's one real invariant: a catalog entry is never persisted for
// a connector type nothing in this process can actually construct (see
// ConnectorRegistrationService.cs's own header for why this check exists).

using AgentPlatform.AgentToolkit.Application.Interfaces;
using AgentPlatform.AgentToolkit.Application.Services;
using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Domain.Enums;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Services;

/// <summary>Unit tests for the use-case layer's cross-check between the SQL catalog and the in-process runtime registry.</summary>
public sealed class ConnectorRegistrationServiceTests
{
    /// <summary>A minimal, real <see cref="IConnectorCatalogStore"/> that counts upsert calls instead of touching a database.</summary>
    private sealed class FakeConnectorCatalogStore : IConnectorCatalogStore
    {
        /// <summary>How many times <see cref="UpsertAsync"/> was called.</summary>
        public int UpsertCallCount { get; private set; }
        /// <inheritdoc />
        public Task<AgentPlatform.AgentToolkit.Application.Dtos.ConnectorRegistrationResult> UpsertAsync(ConnectorDefinition definition, CancellationToken ct) { UpsertCallCount++; return Task.FromResult(new AgentPlatform.AgentToolkit.Application.Dtos.ConnectorRegistrationResult(AgentPlatform.AgentToolkit.Application.Dtos.ConnectorRegistrationOutcome.Inserted)); }
        /// <inheritdoc />
        public Task<IReadOnlyCollection<ConnectorDefinition>> GetAllAsync(CancellationToken ct) => Task.FromResult<IReadOnlyCollection<ConnectorDefinition>>(Array.Empty<ConnectorDefinition>());
        /// <inheritdoc />
        public Task<ConnectorDefinition?> GetByTypeAsync(string connectorType, CancellationToken ct) => Task.FromResult<ConnectorDefinition?>(null);
        /// <inheritdoc />
        public Task<IReadOnlyList<AgentPlatform.AgentToolkit.Application.Dtos.ConnectorCatalogSummary>> ListSummariesAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<AgentPlatform.AgentToolkit.Application.Dtos.ConnectorCatalogSummary>>(Array.Empty<AgentPlatform.AgentToolkit.Application.Dtos.ConnectorCatalogSummary>());
        /// <inheritdoc />
        public Task<IReadOnlyList<ConnectorOperation>?> GetOperationsAsync(string connectorType, AgentPlatform.AgentToolkit.Application.Dtos.ConnectorOperationFilter filter, CancellationToken ct) => Task.FromResult<IReadOnlyList<ConnectorOperation>?>(null);
    }

    /// <summary>A minimal, real <see cref="IConnectorRegistry"/> reporting a fixed set of known connector types, for testing the registration service's cross-check in isolation.</summary>
    private sealed class FakeConnectorRegistry : IConnectorRegistry
    {
        private readonly HashSet<string> _knownTypes;
        /// <summary>Constructs the fake with the given known connector types.</summary>
        /// <param name="knownTypes">The connector types this fake reports as resolvable.</param>
        public FakeConnectorRegistry(params string[] knownTypes) => _knownTypes = new HashSet<string>(knownTypes, StringComparer.Ordinal);
        /// <inheritdoc />
        public IToolConnector CreateConnector(string connectorType) => throw new NotSupportedException("Not needed for these tests.");
        /// <inheritdoc />
        public IReadOnlyCollection<string> GetRegisteredConnectorTypes() => _knownTypes.ToArray();
    }

    /// <summary>Registering a connector type the runtime registry knows about upserts the catalog entry.</summary>
    [Fact]
    public async Task RegisterAsync_ConnectorTypeIsResolvable_UpsertsSuccessfully()
    {
        var catalogStore = new FakeConnectorCatalogStore();
        var service = new ConnectorRegistrationService(catalogStore, new FakeConnectorRegistry("HttpApi"), NullLogger<ConnectorRegistrationService>.Instance);
        var definition = new ConnectorDefinition("HttpApi", "Generic HTTP/REST API", "1.0.0", Array.Empty<ConnectorCapabilityKind>());

        await service.RegisterAsync(definition, CancellationToken.None);

        Assert.Equal(1, catalogStore.UpsertCallCount);
    }

    /// <summary>Registering a connector type the runtime registry does NOT know about throws and never touches the catalog store.</summary>
    [Fact]
    public async Task RegisterAsync_ConnectorTypeNotResolvable_ThrowsAndNeverUpserts()
    {
        var catalogStore = new FakeConnectorCatalogStore();
        var service = new ConnectorRegistrationService(catalogStore, new FakeConnectorRegistry("SomeOtherType"), NullLogger<ConnectorRegistrationService>.Instance);
        var definition = new ConnectorDefinition("HttpApi", "Generic HTTP/REST API", "1.0.0", Array.Empty<ConnectorCapabilityKind>());

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterAsync(definition, CancellationToken.None));

        Assert.Equal(0, catalogStore.UpsertCallCount);
    }
}
