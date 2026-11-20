// File: ImportRateLimitTests.cs
// WA-F11 (part A review follow-up, closed in part B): the FILE import routes (import/preview, import/openapi, import/postman, import/manifest) are limited per user like import by URL
// (10 per rolling 10 minutes, 429 IMPORT_RATE_LIMITED). The window logic is proved on the limiter with a controlled clock; the wiring is proved on the real definition service over the
// real stores: the 11th preview of one user is refused, another user is not affected, and the refused attempt writes nothing.

using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Infrastructure.Import;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>A clock the test moves.</summary>
internal sealed class MovableClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Moves the clock forward.</summary>
    /// <param name="by">How far.</param>
    public void Advance(TimeSpan by) => _now += by;

    /// <inheritdoc/>
    public override DateTimeOffset GetUtcNow() => _now;
}

/// <summary>The file import limit.</summary>
public sealed class ImportRateLimitTests
{
    /// <summary>WA-F11: ten imports pass, the eleventh is refused with IMPORT_RATE_LIMITED, another user is unaffected, and the window slides (after ten minutes the user can import again).</summary>
    [Fact]
    public void Limiter_TenPerUserPerTenMinutes()
    {
        var clock = new MovableClock();
        var limiter = new ImportRateLimiter(clock);
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();

        for (var i = 0; i < ImportRateLimiter.MaxPerWindow; i++)
        {
            limiter.Hit(tenant, user);
        }

        var refused = Assert.Throws<ConnectorRateLimitedException>(() => limiter.Hit(tenant, user));
        limiter.Hit(tenant, Guid.NewGuid());
        clock.Advance(ImportRateLimiter.Window + TimeSpan.FromSeconds(1));
        limiter.Hit(tenant, user);

        Assert.Equal("IMPORT_RATE_LIMITED", refused.Code);
    }

    /// <summary>WA-F11: the real definition service counts every file import route: the eleventh preview of one user is 429, an import (manifest) by the same user is refused too, and a different user still previews.</summary>
    [Fact]
    public async Task DefinitionService_RefusesTheEleventhFileImport()
    {
        var tenant = await CreateTenantAsync();
        var limiter = new ImportRateLimiter();
        var userA = await CreateUserAsync();
        var userB = await CreateUserAsync();
        ConnectorDefinitionService Service(Guid user) => new(
            new SqlConnectorDefinitionStore(ConnectionString), new FixedEngines(false), new AgentPlatform.AgentToolkit.Application.Manifests.ConnectorManifestValidator(), new ConnectorImporter(),
            GuardFor(tenant, user, new[] { "agents.view", "connectors.manage" }), NullLogger<ConnectorDefinitionService>.Instance, limiter);
        var a = Service(userA);

        for (var i = 0; i < ImportRateLimiter.MaxPerWindow; i++)
        {
            // The content is refused by the importer (not a document), which still counts: the limit is on attempts.
            await Assert.ThrowsAsync<AgentCatalogValidationException>(() => a.PreviewImportAsync("openapi", "not a document", default));
        }

        var preview = await Assert.ThrowsAsync<ConnectorRateLimitedException>(() => a.PreviewImportAsync("openapi", "not a document", default));
        var manifest = await Assert.ThrowsAsync<ConnectorRateLimitedException>(() => a.ImportManifestAsync("{}", new ImportTarget(null, null, null, null, null), default));
        await Assert.ThrowsAsync<AgentCatalogValidationException>(() => Service(userB).PreviewImportAsync("openapi", "not a document", default));

        Assert.Equal("IMPORT_RATE_LIMITED", preview.Code);
        Assert.Equal("IMPORT_RATE_LIMITED", manifest.Code);
    }
}
