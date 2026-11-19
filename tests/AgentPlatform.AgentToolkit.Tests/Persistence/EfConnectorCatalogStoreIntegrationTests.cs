// File: EfConnectorCatalogStoreIntegrationTests.cs
// Real-database tests against the live .\SRI/the test database instance - the same shared
// database every other Tier 1/2 chunk in this solution verifies against. Deliberately proves the
// pre-start review's key finding for real: build-data-model-migrations already seeded a fixed-GUID
// "HttpApi" row for other Tier 2 chunks' FK needs, so UpsertAsync must update that row in place
// (preserving its ConnectorId) rather than violate the UNIQUE(ConnectorType) constraint with a
// blind insert. Any throwaway connector type this suite creates for its "brand new row" case is
// deleted again in a finally block, since the test database is shared, live infrastructure other
// concurrently-running Tier 2 chunks may also be reading.

using AgentPlatform.AgentToolkit.Domain.Entities;
using AgentPlatform.AgentToolkit.Domain.Enums;
using AgentPlatform.AgentToolkit.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgentPlatform.AgentToolkit.Tests.Persistence;

/// <summary>Real-database tests of the connector catalog persistence layer against the live shared SQL Server instance.</summary>
public sealed class EfConnectorCatalogStoreIntegrationTests
{
    private static readonly string ConnectionString = TestDatabase.ConnectionString();

    /// <summary>Builds a fresh <see cref="AgentToolkitDbContext"/> against the real shared database.</summary>
    /// <returns>A new context instance — never reused across assertions, so each read reflects what was actually committed.</returns>
    private static AgentToolkitDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<AgentToolkitDbContext>()
            .UseSqlServer(ConnectionString)
            .Options;
        return new AgentToolkitDbContext(options);
    }

    /// <summary>Upserting a definition matching the pre-seeded "HttpApi" row updates it in place, preserving its ConnectorId — never a duplicate insert against the UNIQUE(ConnectorType) constraint.</summary>
    [Fact]
    public async Task UpsertAsync_MatchesPreSeededHttpApiRow_UpdatesInPlace_PreservingConnectorId()
    {
        await using var readContext = CreateDbContext();
        var before = await readContext.ConnectorRegistry.AsNoTracking().SingleAsync(c => c.ConnectorType == "HttpApi");

        await using var writeContext = CreateDbContext();
        var store = new EfConnectorCatalogStore(writeContext);
        // The real embedded definition (with its operations): since N3 a registration that no longer declares a Builtin operation demotes it,
        // and this test shares its database with every other HttpApi test, so it must not register HttpApi with no operations.
        var definition = Assert.Single(new AgentPlatform.AgentToolkit.Infrastructure.Manifests.EmbeddedConnectorDefinitionSource().GetDefinitions(), d => d.ConnectorType == "HttpApi");

        await store.UpsertAsync(definition, CancellationToken.None);

        await using var verifyContext = CreateDbContext();
        var after = await verifyContext.ConnectorRegistry.AsNoTracking().SingleAsync(c => c.ConnectorType == "HttpApi");

        Assert.Equal(before.ConnectorId, after.ConnectorId); // never a duplicate row / new identity
        Assert.Equal("Generic HTTP/REST API", after.DisplayName);
        Assert.Equal("1.0.0", after.Version);
    }

    /// <summary>Upserting a brand-new connector type inserts a fresh row. Cleaned up afterward since the database is shared.</summary>
    [Fact]
    public async Task UpsertAsync_NewConnectorType_InsertsFreshRow()
    {
        var throwawayType = $"Test.Throwaway.{Guid.NewGuid():N}";
        try
        {
            await using var writeContext = CreateDbContext();
            var store = new EfConnectorCatalogStore(writeContext);
            var definition = new ConnectorDefinition(throwawayType, "Throwaway Test Connector", "0.0.1", Array.Empty<ConnectorCapabilityKind>());

            await store.UpsertAsync(definition, CancellationToken.None);

            await using var verifyContext = CreateDbContext();
            var inserted = await verifyContext.ConnectorRegistry.AsNoTracking().SingleOrDefaultAsync(c => c.ConnectorType == throwawayType);
            Assert.NotNull(inserted);
            Assert.Equal("Throwaway Test Connector", inserted!.DisplayName);
        }
        finally
        {
            await using var cleanupContext = CreateDbContext();
            var row = await cleanupContext.ConnectorRegistry.SingleOrDefaultAsync(c => c.ConnectorType == throwawayType);
            if (row is not null)
            {
                cleanupContext.ConnectorRegistry.Remove(row);
                await cleanupContext.SaveChangesAsync();
            }
        }
    }

    /// <summary>Re-registering a connector with a smaller capability set removes the now-undeclared capability row rather than leaving it behind.</summary>
    [Fact]
    public async Task UpsertAsync_CapabilitiesAreReplaced_NotAccumulated()
    {
        var throwawayType = $"Test.Throwaway.{Guid.NewGuid():N}";
        try
        {
            await using (var context1 = CreateDbContext())
            {
                var store1 = new EfConnectorCatalogStore(context1);
                await store1.UpsertAsync(
                    new ConnectorDefinition(throwawayType, "Throwaway", "1.0.0", new[] { ConnectorCapabilityKind.Screenshot, ConnectorCapabilityKind.FileUpload }),
                    CancellationToken.None);
            }

            await using (var context2 = CreateDbContext())
            {
                var store2 = new EfConnectorCatalogStore(context2);
                // Re-register with a smaller capability set - the old "FileUpload" row must be removed, not left behind.
                await store2.UpsertAsync(
                    new ConnectorDefinition(throwawayType, "Throwaway", "1.0.1", new[] { ConnectorCapabilityKind.Screenshot }),
                    CancellationToken.None);
            }

            await using var verifyContext = CreateDbContext();
            var fetched = await new EfConnectorCatalogStore(verifyContext).GetByTypeAsync(throwawayType, CancellationToken.None);

            Assert.NotNull(fetched);
            Assert.Single(fetched!.Capabilities);
            Assert.Equal(ConnectorCapabilityKind.Screenshot, fetched.Capabilities.Single());
        }
        finally
        {
            try
            {
                await using var cleanupContext = CreateDbContext();
                var row = await cleanupContext.ConnectorRegistry.Include(c => c.Capabilities).SingleOrDefaultAsync(c => c.ConnectorType == throwawayType);
                if (row is not null)
                {
                    cleanupContext.ConnectorRegistry.Remove(row);
                    await cleanupContext.SaveChangesAsync();
                }
            }
            catch
            {
                // Never let cleanup-phase failure mask the real test failure from the try block above.
            }
        }
    }

    /// <summary>GetAllAsync's real-database read includes the pre-seeded "HttpApi" row.</summary>
    [Fact]
    public async Task GetAllAsync_IncludesThePreSeededHttpApiRow()
    {
        await using var context = CreateDbContext();
        var store = new EfConnectorCatalogStore(context);

        var all = await store.GetAllAsync(CancellationToken.None);

        Assert.Contains(all, c => c.ConnectorType == "HttpApi");
    }

    /// <summary>Looking up a connector type that was never registered returns null, not an exception.</summary>
    [Fact]
    public async Task GetByTypeAsync_UnknownType_ReturnsNull()
    {
        await using var context = CreateDbContext();
        var store = new EfConnectorCatalogStore(context);

        var result = await store.GetByTypeAsync($"Unknown.{Guid.NewGuid():N}", CancellationToken.None);

        Assert.Null(result);
    }
}
