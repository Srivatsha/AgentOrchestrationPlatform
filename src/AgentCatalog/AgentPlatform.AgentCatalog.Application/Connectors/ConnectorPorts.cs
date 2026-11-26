// File: ConnectorPorts.cs
// The ports of the connector authoring services (build-connector-framework, part 1) that Infrastructure implements:
//   * IConnectorDefinitionStore and IConnectionStore: SQL persistence. Every method takes the tenant explicitly and filters by it in
//     SQL, so a foreign row is indistinguishable from a missing one (same 404, C2). Writes lock parent before child in the order
//     the migration documents (definition, version, connection, revision, tests).
//   * IRegisteredEngineSource: which engines and providers the Runner registered (C7).
// Publish and activate take a validate callback that the store runs INSIDE its transaction, on the row it just locked, so the content
// that was validated is exactly the content that gets published (C5).

namespace AgentPlatform.AgentCatalog.Application.Connectors;

/// <summary>Persistence for connector definitions and versions.</summary>
public interface IConnectorDefinitionStore
{
    /// <summary>Inserts a definition and its first Draft version in one transaction. A taken key throws conflict.</summary>
    Task<DefinitionCreated> InsertAsync(Guid tenantId, Guid userId, NewDefinition definition, string manifestJson, CancellationToken cancellationToken);

    /// <summary>Lists the tenant's definitions; archived ones only when asked.</summary>
    Task<IReadOnlyList<DefinitionSummary>> ListAsync(Guid tenantId, bool includeArchived, CancellationToken cancellationToken);

    /// <summary>Finds one definition with its versions, or null.</summary>
    Task<DefinitionDetail?> FindAsync(Guid tenantId, Guid definitionId, CancellationToken cancellationToken);

    /// <summary>Finds one version with its manifest, or null.</summary>
    Task<DefinitionVersionRecord?> FindVersionAsync(Guid tenantId, Guid definitionVersionId, CancellationToken cancellationToken);

    /// <summary>Under the definition lock: updates the one Draft (author becomes the caller), or inserts the next version as a Draft.
    /// Throws not-found, or conflict when the definition is archived.</summary>
    Task<Guid> SaveDraftAsync(Guid tenantId, Guid definitionId, Guid userId, string manifestJson, CancellationToken cancellationToken);

    /// <summary>Locks the version (UPDLOCK), compares the row version, runs validate, sets Published with the manifest hash.
    /// Throws not-found, or conflict (not a draft, stale token).</summary>
    Task PublishAsync(Guid tenantId, Guid definitionVersionId, Guid userId, byte[] expectedRowVersion, Action<DefinitionVersionRecord> validate, CancellationToken cancellationToken);

    /// <summary>Moves a Published version to Deprecated (idempotent for Deprecated). Throws not-found, or conflict for any other status.</summary>
    Task DeprecateAsync(Guid tenantId, Guid definitionVersionId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Kill switch: sets ArchivedAt on the definition and moves every non-archived version to Archived (idempotent). Throws not-found.</summary>
    Task ArchiveDefinitionAsync(Guid tenantId, Guid definitionId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Kill switch for one version: moves it to Archived (idempotent). Throws not-found.</summary>
    Task ArchiveVersionAsync(Guid tenantId, Guid definitionVersionId, Guid userId, CancellationToken cancellationToken);
}

/// <summary>Persistence for connections, revisions and connection tests.</summary>
public interface IConnectionStore
{
    /// <summary>Lists the tenant's connections; archived ones only when asked; optionally of one definition.</summary>
    Task<IReadOnlyList<ConnectionSummary>> ListAsync(Guid tenantId, Guid? definitionId, bool includeArchived, CancellationToken cancellationToken);

    /// <summary>Finds one connection with its revisions, or null.</summary>
    Task<ConnectionDetail?> FindAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Finds one revision of a connection in the tenant, or null.</summary>
    Task<ConnectionRevisionRecord?> FindRevisionAsync(Guid tenantId, Guid revisionId, CancellationToken cancellationToken);

    /// <summary>The newest non-archived version of the definition (its connection-parameters schema is the one parameters are checked
    /// against), or null when the definition is missing, foreign or archived.</summary>
    Task<DefinitionVersionRecord?> FindSchemaVersionAsync(Guid tenantId, Guid definitionId, CancellationToken cancellationToken);

    /// <summary>True when (target type, scope name) is on the platform list (registry.AllowedCredentialScopes, operator curated) OR is a scope this tenant registered by adding a login (security.TenantCredentialScopes; build-browser-connection-wizard A3). Another tenant's row never counts.</summary>
    /// <param name="tenantId">The caller's tenant (from the validated token).</param>
    /// <param name="targetType">The target type.</param>
    /// <param name="scopeName">The scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<bool> IsScopeAllowedAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken);

    /// <summary>Inserts a connection and its first Draft revision in one transaction. A taken name throws conflict; a foreign or archived definition throws not-found.</summary>
    Task<ConnectionCreated> InsertAsync(Guid tenantId, Guid userId, Guid definitionId, string name, string description, ConnectionRevisionContent content, CancellationToken cancellationToken);

    /// <summary>Updates the name and description of a non-archived connection. A taken name throws conflict.</summary>
    Task UpdateDetailsAsync(Guid tenantId, Guid connectionId, string name, string description, CancellationToken cancellationToken);

    /// <summary>Under the connection lock: updates the one Draft revision (author becomes the caller) or inserts the next revision as a Draft.
    /// Throws not-found, or conflict when the connection is archived.</summary>
    Task<Guid> SaveDraftRevisionAsync(Guid tenantId, Guid connectionId, Guid userId, ConnectionRevisionContent content, CancellationToken cancellationToken);

    /// <summary>Under UPDLOCK on the connection: compares the row version, runs validate over the locked draft, then in one transaction
    /// supersedes the old Active revision, activates this one and moves ActiveRevisionId.</summary>
    Task ActivateRevisionAsync(Guid tenantId, Guid revisionId, Guid userId, byte[] expectedRowVersion, Action<ConnectionRevisionRecord> validate, CancellationToken cancellationToken);

    /// <summary>Moves the Draft revision of the connection to Discarded. Throws not-found when the connection is missing or has no draft.</summary>
    Task DiscardDraftAsync(Guid tenantId, Guid connectionId, CancellationToken cancellationToken);

    /// <summary>Kill switch: sets ArchivedAt on the connection (idempotent). Throws not-found.</summary>
    Task ArchiveAsync(Guid tenantId, Guid connectionId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Inserts a Pending test for a Draft or Active revision of a non-archived connection. At most 10 per tenant in the last minute
    /// (rate-limited exception), one open test per connection (conflict). Throws not-found for a missing or foreign connection or revision.</summary>
    Task<ConnectionTestRecord> InsertTestAsync(Guid tenantId, Guid userId, Guid connectionId, Guid? revisionId, CancellationToken cancellationToken);

    /// <summary>
    /// build-connection-wizard: as the method above, for a test of a given kind, method and path. Adds the per-user (10 per rolling 10 minutes) and per-connection (20 per rolling hour)
    /// limits (429 with code TEST_RATE_LIMITED) to the tenant and open-test limits. The default implementation serves only the plain reachability test.
    /// </summary>
    Task<ConnectionTestRecord> InsertTestAsync(Guid tenantId, Guid userId, Guid connectionId, Guid? revisionId, ConnectionTestSpec spec, CancellationToken cancellationToken) =>
        spec.Kind == "Reachability" ? InsertTestAsync(tenantId, userId, connectionId, revisionId, cancellationToken) : throw new NotSupportedException("This store cannot insert a test request.");

    /// <summary>Removes a Pending test row the service could not audit (so nothing was applied). Best effort; a row the Runner already claimed is left alone.</summary>
    Task DeletePendingTestAsync(Guid tenantId, Guid testId, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>Finds one test of the tenant, or null.</summary>
    Task<ConnectionTestRecord?> FindTestAsync(Guid tenantId, Guid connectionId, Guid testId, CancellationToken cancellationToken);
}

/// <summary>Which engines and providers are registered (C7). Implemented over the Runner-written catalog.</summary>
public interface IRegisteredEngineSource
{
    /// <summary>Reads the registered engines.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The engines and their providers.</returns>
    Task<AgentPlatform.AgentToolkit.Application.Manifests.RegisteredEngines> GetAsync(CancellationToken cancellationToken);
}
