// File: SqlSecureTextAssetCheck.cs
// ISecureTextAssetCheck over the platform database (build-starter-agents phase 2). It adds no credential handling of its own: it reads the credential pair (target type and scope
// name, both pointers, never a secret) of the connection's ACTIVE revision in the caller's tenant and hands them, with the fixed reference the template would pin, to the very check
// the tool store runs on save and publish (SqlToolCatalogStore.CheckSecureTextAssetAsync). A connection that is missing, foreign or has no active revision has no pair, so the
// decision is the same refusal a tool save would give. Every statement is parameterized and tenant-filtered.

using System.Text.Json.Nodes;
using AgentPlatform.AgentCatalog.Application.Templates;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Checks a Credential asset against a browser connection's credential pair with the tool store's own rule.</summary>
public sealed class SqlSecureTextAssetCheck : ISecureTextAssetCheck
{
    private readonly string _connectionString;

    /// <summary>Creates the check.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlSecureTextAssetCheck(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the credential target type and scope name of the connection's active revision in the tenant (none found means no pair).
    /// 2. Build the fixed reference the secure tool would pin, with the asset name as a JSON string (never concatenated into text).
    /// 3. Ask the tool store's asset check for its code: null when usable, else SECURE_TEXT_ASSET_NOT_FOUND or SECURE_TEXT_SCOPE_MISMATCH.
    /// </remarks>
    public async Task<string?> CheckAsync(Guid tenantId, Guid? projectId, string assetName, Guid connectionId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        string? targetType = null;
        string? scopeName = null;
        await using (var command = SqlCatalogSupport.Command(
            connection, null,
            @"SELECT r.CredentialTargetType, r.CredentialScopeName FROM connectors.Connections c
              INNER JOIN connectors.ConnectionRevisions r ON r.RevisionId = c.ActiveRevisionId AND r.TenantId = c.TenantId
              WHERE c.ConnectionId = @C AND c.TenantId = @T;",
            ("@C", connectionId), ("@T", tenantId)))
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                targetType = reader.IsDBNull(0) ? null : reader.GetString(0);
                scopeName = reader.IsDBNull(1) ? null : reader.GetString(1);
            }
        }

        var fixedJson = new JsonObject
        {
            [BrowserToolRules.SecureTextRefName] = new JsonObject { ["credentialAsset"] = assetName, ["field"] = "username" },
        }.ToJsonString();
        return await SqlToolCatalogStore.CheckSecureTextAssetAsync(connection, null, tenantId, projectId, fixedJson, targetType, scopeName, cancellationToken).ConfigureAwait(false);
    }
}
