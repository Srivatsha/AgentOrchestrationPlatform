// File: ConnectorServiceSupport.cs
// Arrange helpers for the connector SERVICE tests (build-connector-framework part 1): the real definition and connection services over the
// real SQL stores in the test database, a caller per test (tenant, user, permission codes held), and small manifest builders. Everything
// is real except the ambient caller seams a host normally supplies. Every test makes its own tenant and users, so the suite re-runs without
// cleanup. Distinct from ConnectorFrameworkSupport, which proves rules in SQL with plain statements that bypass every service.

using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Connectors;
using AgentPlatform.AgentCatalog.Infrastructure.Persistence;
using AgentPlatform.AgentToolkit.Application.Manifests;
using AgentPlatform.AgentToolkit.Infrastructure.Import;
using Microsoft.Extensions.Logging.Abstractions;
using static AgentPlatform.AgentCatalog.Tests.Integration.CatalogTestSupport;

namespace AgentPlatform.AgentCatalog.Tests.Integration;

/// <summary>One caller with the real connector services.</summary>
/// <param name="TenantId">The caller's tenant.</param>
/// <param name="UserId">The caller's user.</param>
/// <param name="Definitions">The definition service.</param>
/// <param name="Connections">The connection service.</param>
internal sealed record ConnectorActor(Guid TenantId, Guid UserId, IConnectorDefinitionService Definitions, IConnectionService Connections);

/// <summary>Builders and constants for the connector service tests.</summary>
internal static class ConnectorServiceSupport
{
    /// <summary>The host the tests' base URL policy allows.</summary>
    public const string AllowedHost = "api.example.test";

    /// <summary>Permission codes of a person who can author but not publish.</summary>
    public static readonly string[] MakerCodes = { "agents.view", "connectors.manage" };

    /// <summary>Permission codes of a tenant Admin (migration 0045 seeds both connector codes to Admin).</summary>
    public static readonly string[] ConnectorAdminCodes = { "agents.view", "connectors.manage", "connectors.publish", "tools.manage", "tools.publish" };

    /// <summary>Permission codes of a reader.</summary>
    public static readonly string[] ViewerCodes = { "agents.view" };

    /// <summary>The base URL policy of the tests: https, no host or port list (retired), not Development, no platform endpoints.</summary>
    public static readonly BaseUrlPolicy Policy = new(false, false, AgentPlatform.CredentialHosts.Domain.PlatformEndpointSet.Empty);

    /// <summary>Builds the real services for a caller holding the codes.</summary>
    /// <param name="tenantId">Tenant.</param>
    /// <param name="userId">User.</param>
    /// <param name="codes">Permission codes held.</param>
    /// <returns>The actor.</returns>
    public static ConnectorActor ActAsConnector(Guid tenantId, Guid userId, IEnumerable<string> codes)
    {
        var guard = GuardFor(tenantId, userId, codes);
        var definitions = new ConnectorDefinitionService(
            new SqlConnectorDefinitionStore(ConnectionString), new SqlRegisteredEngineSource(ConnectionString), new ConnectorManifestValidator(),
            new ConnectorImporter(), guard, NullLogger<ConnectorDefinitionService>.Instance);
        var connections = new ConnectionService(new SqlConnectionStore(ConnectionString), Policy, guard, NullLogger<ConnectionService>.Instance);
        return new ConnectorActor(tenantId, userId, definitions, connections);
    }

    /// <summary>A fixed tenant (Test Main by default) with an Admin pair: a maker and a checker, both fixed users.</summary>
    /// <param name="inTenant">The fixed tenant to use: null for Test Main, <see cref="FixedTestData.AcmeCorp"/> for a foreign tenant that only probes, or <see cref="FixedTestData.TestSettings"/> when the caller holds its lock and the tenant keeps durable rows.</param>
    /// <returns>The tenant id and the two actors (maker holds manage only, checker holds everything).</returns>
    public static async Task<(Guid TenantId, ConnectorActor Maker, ConnectorActor Checker)> NewTenantAsync(Guid? inTenant = null)
    {
        var tenant = await TenantAsync(inTenant);
        return (tenant, ActAsConnector(tenant, UserFor(tenant, 0), MakerCodes), ActAsConnector(tenant, UserFor(tenant, 1), ConnectorAdminCodes));
    }

    /// <summary>A valid manifest with one GET operation get_user (path id, query verbose) and a region connection parameter.</summary>
    /// <param name="mutate">Optional change applied before serialising.</param>
    /// <returns>The manifest text.</returns>
    public static string Manifest(Action<JsonObject>? mutate = null)
    {
        var manifest = JsonNode.Parse("""
        {
          "manifestVersion": 1, "engine": "HttpApi", "provider": "generic", "version": "1.0.0",
          "display": { "name": "Users", "description": "Reads users.", "iconKey": "http" },
          "auth": { "type": "none" },
          "connectionParameters": { "type": "object", "properties": { "region": { "type": "string", "enum": [ "eu", "us" ] } }, "additionalProperties": false },
          "operations": [
            { "key": "get_user", "displayName": "Get user", "category": "Users", "description": "One user.",
              "http": { "method": "GET", "path": "/users/{id}", "recordsPath": "" },
              "parameters": [ { "name": "id", "in": "path", "type": "string", "required": true, "maxLength": 40 },
                              { "name": "verbose", "in": "query", "type": "boolean" } ] },
            { "key": "list_users", "displayName": "List users", "category": "Users", "description": "All users.",
              "http": { "method": "GET", "path": "/users", "recordsPath": "/items" }, "limit": 500 }
          ]
        }
        """)!.AsObject();
        mutate?.Invoke(manifest);
        return manifest.ToJsonString();
    }

    /// <summary>A key unique per call.</summary>
    /// <returns>A definition key.</returns>
    public static string NewKey() => FixedTestData.UniqueName("d");

    /// <summary>Creates a definition (draft v1) as the actor.</summary>
    /// <param name="actor">The maker.</param>
    /// <param name="manifest">Manifest text, or the default one.</param>
    /// <returns>The created ids.</returns>
    public static Task<DefinitionCreated> CreateDefinitionAsync(ConnectorActor actor, string? manifest = null) =>
        actor.Definitions.CreateAsync(new NewDefinition(NewKey(), "HttpApi", "generic", "Users API", "Test", "http"), manifest ?? Manifest(), default);

    /// <summary>Reads the current row version of a definition version.</summary>
    /// <param name="actor">A caller who can read.</param>
    /// <param name="versionId">The version.</param>
    /// <returns>The 16-hex-character token.</returns>
    public static async Task<string> TokenAsync(ConnectorActor actor, Guid versionId) => (await actor.Definitions.GetVersionAsync(versionId, default)).RowVersion;

    /// <summary>Creates a definition and publishes it with the checker; returns the published version.</summary>
    /// <param name="maker">The author.</param>
    /// <param name="checker">The publisher.</param>
    /// <param name="manifest">Manifest text, or the default one.</param>
    /// <returns>The definition and the published version id.</returns>
    public static async Task<(Guid DefinitionId, Guid VersionId)> PublishedDefinitionAsync(ConnectorActor maker, ConnectorActor checker, string? manifest = null)
    {
        var created = await CreateDefinitionAsync(maker, manifest);
        await checker.Definitions.PublishAsync(created.DefinitionVersionId, await TokenAsync(checker, created.DefinitionVersionId), default);
        return (created.DefinitionId, created.DefinitionVersionId);
    }

    /// <summary>The default revision content: an allowed host, a region parameter, the invoke scope.</summary>
    /// <param name="scope">The credential scope, or null for none.</param>
    /// <returns>The content.</returns>
    public static ConnectionRevisionContent Revision(string? scope = null, string baseUrl = "https://" + AllowedHost + "/v1", int? cap = null) =>
        new(baseUrl, "{\"region\":\"eu\"}", scope is null ? null : "HttpApi", scope, cap);

    /// <summary>Creates a connection, then has the checker activate its first revision; returns the connection and revision ids.</summary>
    /// <param name="maker">The author.</param>
    /// <param name="checker">The activator.</param>
    /// <param name="definitionId">The definition to bind.</param>
    /// <param name="scope">The credential scope, or null.</param>
    /// <returns>Connection and active revision ids.</returns>
    public static async Task<(Guid ConnectionId, Guid RevisionId)> ActiveConnectionAsync(ConnectorActor maker, ConnectorActor checker, Guid definitionId, string? scope = null)
    {
        var created = await maker.Connections.CreateAsync(definitionId, FixedTestData.UniqueName("conn"), "A connection", Revision(scope), default);
        var revision = await checker.Connections.GetRevisionAsync(created.RevisionId, default);
        await checker.Connections.ActivateRevisionAsync(created.RevisionId, revision.RowVersion, default);
        return (created.ConnectionId, created.RevisionId);
    }

    /// <summary>Counts the definition versions of a definition by plain SQL (a test oracle that bypasses the services).</summary>
    /// <param name="definitionId">The definition.</param>
    /// <returns>The row count.</returns>
    public static Task<long> VersionCountAsync(Guid definitionId) =>
        ScalarAsync("SELECT COUNT(*) FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D;", ("@D", definitionId));
}
