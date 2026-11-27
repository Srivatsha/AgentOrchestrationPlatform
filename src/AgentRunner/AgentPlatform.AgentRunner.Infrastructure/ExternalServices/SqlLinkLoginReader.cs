// File: SqlLinkLoginReader.cs
// The real ILinkLoginReader and IVaultEntryNamer (build-project-connections R3-B5, SE-R05, SE-R06): read-only, parameterised SQL over connectors.ProjectConnectionLinks,
// connectors.ProjectConnectionLinkRevisions and assets.Assets (the Runner's database principal reads these tables; it never writes them). The read is FRESH on every call. The project is the run's
// (IRunAttributionReader); a null project matches ONLY the link whose ProjectId IS NULL. Any failure is null: the message then carries no login detail. Nothing here logs a login name, a pair or an
// entry name; the entry name exists only in the plain message of the node's error.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using System.Data;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.Secrets.Domain;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

/// <summary>Reads the login of the run's project link to a connection.</summary>
public sealed class SqlLinkLoginReader : ILinkLoginReader
{
    private readonly string _connectionString;
    private readonly IRunAttributionReader _runs;
    private readonly ILogger<SqlLinkLoginReader> _logger;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="runs">Reads the run's project (cached per run: it cannot change).</param>
    /// <param name="logger">Logs ids and exception types only.</param>
    public SqlLinkLoginReader(string connectionString, IRunAttributionReader runs, ILogger<SqlLinkLoginReader> logger)
    {
        _connectionString = connectionString;
        _runs = runs;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the run's project (unknown run or a failure: null).
    /// 2. One query: the live link of (tenant, connection, project) with its Approved revision's frozen pair and the Credential asset's name (same tenant). No link, no login or no asset name: null.
    /// 3. Any exception is logged by type only and answered with null.
    /// </remarks>
    public async Task<LinkLoginFacts?> FindAsync(Guid tenantId, Guid runId, Guid connectionId, CancellationToken cancellationToken)
    {
        try
        {
            var projectId = (await _runs.GetAsync(tenantId, runId, cancellationToken).ConfigureAwait(false)).ProjectId;
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = @"
SELECT a.Name, lr.CredentialTargetType, lr.CredentialScopeName
FROM connectors.ProjectConnectionLinks l
JOIN connectors.ProjectConnectionLinkRevisions lr ON lr.TenantId = l.TenantId AND lr.LinkId = l.LinkId AND lr.RevisionId = l.ApprovedRevisionId AND lr.Status = N'Approved'
LEFT JOIN assets.Assets a ON a.AssetId = lr.CredentialAssetId AND a.TenantId = l.TenantId
WHERE l.TenantId = @TenantId AND l.ConnectionId = @ConnectionId AND l.RemovedAt IS NULL AND " + (projectId is null ? "l.ProjectId IS NULL;" : "l.ProjectId = @ProjectId;");
            command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
            command.Parameters.Add(new SqlParameter("@ConnectionId", SqlDbType.UniqueIdentifier) { Value = connectionId });
            if (projectId is { } project)
            {
                command.Parameters.Add(new SqlParameter("@ProjectId", SqlDbType.UniqueIdentifier) { Value = project });
            }

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) || reader.IsDBNull(0) || reader.IsDBNull(1) || reader.IsDBNull(2))
            {
                return null;
            }

            return new LinkLoginFacts(reader.GetString(0), reader.GetString(1), reader.GetString(2));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("The login of the project link for run {RunId} could not be read ({FailureType}); the message carries no login detail.", runId, ex.GetType().Name);
            return null;
        }
    }
}

/// <summary>Builds the logical vault entry name with the shared naming rule, in the form the Broker's backend reads.</summary>
public sealed class SharedNamingVaultEntryNamer : IVaultEntryNamer
{
    private readonly VaultEntryForm _form;

    /// <summary>Creates the namer.</summary>
    /// <param name="form">The form from the non-secret setting CredentialLogins:VaultEntryForm (it must match the Credential Broker's backend).</param>
    public SharedNamingVaultEntryNamer(VaultEntryForm form)
    {
        _form = form;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: CredentialSecretNaming.EntryName with the run's own tenant id and the frozen pair; a pair that is not a valid name is null (the message then shows no entry name); never a mount, prefix or physical name.</remarks>
    public string? EntryName(Guid tenantId, string targetType, string scopeName)
    {
        try
        {
            return CredentialSecretNaming.EntryName(_form, tenantId, targetType, scopeName);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
