// File: EfProjectConnectionLinkReader.cs
// The real IProjectConnectionLinkReader (build-project-connections D4, D9): parameterised, read-only queries through EF Core's SqlQuery over the link tables, assets.Assets,
// security.TenantCredentialScopes and connectors.ConnectionRevisions. EVERY call reads the database fresh: the reader holds no cache and the DbContext is scoped per request, so a removed link, a
// replaced login or a withdrawn approval stops the very next lease (SE-P13). The tenant is a SQL parameter of every query, so a link of another tenant is indistinguishable from a missing one.
//   * FindApprovedAsync: the live link (RemovedAt IS NULL) of (tenant, connection, project) joined to its ApprovedRevisionId revision (which must be Status Approved), the asset the revision names
//     (for the existence and project facts of SE-P01) and the revision's operation keys. A null project is the filter ProjectId IS NULL, never "any link".
//   * ReadPairFactsAsync: the registry row of the pair (security.TenantCredentialScopes, case-insensitive like every pair comparison) and whether the pair is that of a Superseded or Discarded
//     revision of the same connection (SE-P07).
// The Broker never writes any of these tables (its database principal is read-only on them).

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;

using Microsoft.EntityFrameworkCore;

/// <summary>Reads project connection links for the lease decision, fresh on every call.</summary>
public sealed class EfProjectConnectionLinkReader : IProjectConnectionLinkReader
{
    private readonly CredentialBrokerDbContext _db;

    /// <summary>Creates the reader.</summary>
    /// <param name="db">The Broker's DbContext (its connection reads the platform database).</param>
    public EfProjectConnectionLinkReader(CredentialBrokerDbContext db) => _db = db;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Select the live link of the tenant and connection whose ProjectId equals the project (or IS NULL for no project) joined to its ApprovedRevisionId revision with Status Approved
    ///    and, left-joined, the asset the revision names (same tenant). None: null.
    /// 2. For a Selected revision, read its operation keys.
    /// </remarks>
    public async Task<ProjectConnectionLinkFacts?> FindApprovedAsync(Guid tenantId, Guid connectionId, Guid? projectId, CancellationToken cancellationToken = default)
    {
        var rows = projectId is { } project
            ? await _db.Database.SqlQuery<LinkRow>($@"
SELECT l.LinkId AS LinkId, lr.RevisionId AS RevisionId, lr.DataScope AS DataScope, lr.CredentialTargetType AS TargetType, lr.CredentialScopeName AS ScopeName,
       CAST(CASE WHEN a.AssetId IS NULL THEN 0 ELSE 1 END AS BIT) AS AssetExists, a.ProjectId AS AssetProjectId, lr.AllowSend AS AllowSend
FROM connectors.ProjectConnectionLinks l
JOIN connectors.ProjectConnectionLinkRevisions lr ON lr.TenantId = l.TenantId AND lr.LinkId = l.LinkId AND lr.RevisionId = l.ApprovedRevisionId AND lr.Status = N'Approved'
LEFT JOIN assets.Assets a ON a.AssetId = lr.CredentialAssetId AND a.TenantId = l.TenantId
WHERE l.TenantId = {tenantId} AND l.ConnectionId = {connectionId} AND l.RemovedAt IS NULL AND l.ProjectId = {project}").ToListAsync(cancellationToken).ConfigureAwait(false)
            : await _db.Database.SqlQuery<LinkRow>($@"
SELECT l.LinkId AS LinkId, lr.RevisionId AS RevisionId, lr.DataScope AS DataScope, lr.CredentialTargetType AS TargetType, lr.CredentialScopeName AS ScopeName,
       CAST(CASE WHEN a.AssetId IS NULL THEN 0 ELSE 1 END AS BIT) AS AssetExists, a.ProjectId AS AssetProjectId, lr.AllowSend AS AllowSend
FROM connectors.ProjectConnectionLinks l
JOIN connectors.ProjectConnectionLinkRevisions lr ON lr.TenantId = l.TenantId AND lr.LinkId = l.LinkId AND lr.RevisionId = l.ApprovedRevisionId AND lr.Status = N'Approved'
LEFT JOIN assets.Assets a ON a.AssetId = lr.CredentialAssetId AND a.TenantId = l.TenantId
WHERE l.TenantId = {tenantId} AND l.ConnectionId = {connectionId} AND l.RemovedAt IS NULL AND l.ProjectId IS NULL").ToListAsync(cancellationToken).ConfigureAwait(false);

        var row = rows.FirstOrDefault();
        if (row is null)
        {
            return null;
        }

        IReadOnlyCollection<string> keys = Array.Empty<string>();
        if (string.Equals(row.DataScope, "Selected", StringComparison.Ordinal))
        {
            var revisionId = row.RevisionId;
            keys = await _db.Database.SqlQuery<string>($@"
SELECT OperationKey AS Value FROM connectors.ProjectConnectionLinkOperations WHERE TenantId = {tenantId} AND RevisionId = {revisionId}").ToListAsync(cancellationToken).ConfigureAwait(false);
        }

        return new ProjectConnectionLinkFacts(row.LinkId, row.RevisionId, row.DataScope, row.TargetType, row.ScopeName, row.AssetExists, row.AssetProjectId, keys, row.AllowSend);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Look the pair up in security.TenantCredentialScopes for the tenant (case-insensitive): registered or not, and the project it was added for.
    /// 2. Ask whether a Superseded or Discarded revision of the same connection carries the pair (SE-P07).
    /// </remarks>
    public async Task<LinkPairFacts> ReadPairFactsAsync(Guid tenantId, Guid connectionId, string targetType, string scopeName, CancellationToken cancellationToken = default)
    {
        var registry = await _db.Database.SqlQuery<RegistryRow>($@"
SELECT TOP (1) ProjectId AS ProjectId FROM security.TenantCredentialScopes
WHERE TenantId = {tenantId} AND TargetType COLLATE Latin1_General_CI_AS = {targetType} AND ScopeName COLLATE Latin1_General_CI_AS = {scopeName}").ToListAsync(cancellationToken).ConfigureAwait(false);

        var replaced = await _db.Database.SqlQuery<int>($@"
SELECT CASE WHEN EXISTS (
    SELECT 1 FROM connectors.ConnectionRevisions r
    WHERE r.TenantId = {tenantId} AND r.ConnectionId = {connectionId} AND r.Status IN (N'Superseded', N'Discarded')
      AND r.CredentialTargetType COLLATE Latin1_General_CI_AS = {targetType} AND r.CredentialScopeName COLLATE Latin1_General_CI_AS = {scopeName}) THEN 1 ELSE 0 END AS Value").ToListAsync(cancellationToken).ConfigureAwait(false);

        return new LinkPairFacts(registry.Count > 0, registry.FirstOrDefault()?.ProjectId, replaced.FirstOrDefault() == 1);
    }

    /// <summary>The shape of the link query's one row (column aliases are the property names).</summary>
    private sealed class LinkRow
    {
        public Guid LinkId { get; set; }

        public Guid RevisionId { get; set; }

        public string DataScope { get; set; } = string.Empty;

        public string? TargetType { get; set; }

        public string? ScopeName { get; set; }

        public bool AssetExists { get; set; }

        public Guid? AssetProjectId { get; set; }

        public bool AllowSend { get; set; }
    }

    /// <summary>The shape of the registry query's row.</summary>
    private sealed class RegistryRow
    {
        public Guid? ProjectId { get; set; }
    }
}
