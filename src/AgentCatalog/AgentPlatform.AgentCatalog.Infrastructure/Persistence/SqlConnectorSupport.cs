// File: SqlConnectorSupport.cs
// Shared helpers of the connector SQL stores (build-connector-framework): a transaction runner that retries only a deadlock victim, and
// the translation of the migration 0045 trigger errors (50351 to 50373) and of SQL constraint violations into the Domain exceptions the
// services speak. CHECK and unique violations (547, 2601, 2627, 2628) fire BEFORE the triggers and must map to 400 and 409, never 500.
// Error texts are fixed: no SQL message (which may quote a value) is ever passed on.

using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Transaction and error-translation helpers for the connector stores.</summary>
internal static class SqlConnectorSupport
{
    /// <summary>Runs work in a transaction, retrying up to three times on a deadlock, translating known SQL errors on failure.</summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="connectionString">The database.</param>
    /// <param name="work">The unit of work; safe to run again from the start.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The work's result.</returns>
    public static async Task<T> InTransactionAsync<T>(string connectionString, Func<SqlConnection, SqlTransaction, Task<T>> work, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var connection = await SqlCatalogSupport.OpenAsync(connectionString, cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var result = await work(connection, transaction).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return result;
            }
            catch (SqlException ex) when (attempt < 3 && ex.Number == 1205)
            {
                continue;
            }
            catch (SqlException ex) when (Translate(ex) is { } translated)
            {
                throw translated;
            }
        }
    }

    /// <summary>Reads the manifests of every version of a definition that was ever published (PublishedAt set: Published, Deprecated and Archived-after-publish), oldest first (SE-B10).</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The open transaction (the caller holds the definition row lock).</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="definitionId">The definition.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The manifest texts in version order.</returns>
    public static async Task<IReadOnlyList<string>> ReadPublishedManifestsAsync(
        SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid definitionId, CancellationToken cancellationToken)
    {
        var list = new List<string>();
        await using var command = SqlCatalogSupport.Command(
            connection, transaction,
            "SELECT ManifestJson FROM connectors.ConnectorDefinitionVersions WHERE DefinitionId = @D AND TenantId = @T AND PublishedAt IS NOT NULL ORDER BY VersionNumber;",
            ("@D", definitionId), ("@T", tenantId));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            list.Add(reader.GetString(0));
        }

        return list;
    }

    /// <summary>Applies the SE-B10 key rule inside a transaction that already holds the definition row lock (UPDLOCK, HOLDLOCK).</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The open transaction.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="definitionId">The definition.</param>
    /// <param name="candidateManifestJson">The manifest about to be saved or published.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <exception cref="AgentCatalogValidationException">400 OPERATION_KEY_REUSED when a published key would change meaning.</exception>
    /// <remarks>Steps: read every ever-published manifest of the definition (oldest first); hand them with the candidate to <see cref="AgentPlatform.AgentCatalog.Application.Connectors.OperationKeyGuard"/>, which skips non-Relational manifests.</remarks>
    public static async Task EnforceOperationKeyRuleAsync(
        SqlConnection connection, SqlTransaction transaction, Guid tenantId, Guid definitionId, string candidateManifestJson, CancellationToken cancellationToken)
    {
        var published = await ReadPublishedManifestsAsync(connection, transaction, tenantId, definitionId, cancellationToken).ConfigureAwait(false);
        AgentPlatform.AgentCatalog.Application.Connectors.OperationKeyGuard.ThrowIfReused(published, candidateManifestJson);
    }

    /// <summary>Maps a trigger error or constraint violation to a Domain exception, or null for anything else.</summary>
    /// <param name="ex">The SQL error.</param>
    /// <returns>The Domain exception, or null.</returns>
    public static Exception? Translate(SqlException ex) => ex.Number switch
    {
        50354 => new ConnectorMakerCheckerException("The author of this version cannot publish it: a different person with connectors.publish must review and publish it."),
        50365 => new ConnectorMakerCheckerException("The author of this revision cannot activate it: a different person with connectors.publish must review and activate it."),
        50351 or 50352 or 50353 or 50355 or 50356 or 50357 or 50358 or 50361 or 50362 or 50363 or 50364 or 50366 or 50367 or 50368 or 50369 =>
            new AgentCatalogConflictException("A published or activated record cannot be changed."),
        // build-connection-wizard (migration 0054), reworded by build-simple-approvals (migration 0085): the person who submitted the connection cannot approve it while the tenant requires a second person.
        // 50526 is the same rule for a project link request (its requester cannot decide it).
        50494 or 50495 or 50526 => new ConnectorMakerCheckerException("The person who submitted this connection cannot approve it: a different person with connectors.publish must review and approve it."),
        // build-data-engine-relational (migration 0052): details are written only while the revision is a Draft and never deleted afterwards.
        50470 or 50471 or 50472 or 50473 => new AgentCatalogConflictException("DETAILS_FROZEN", "The details of an activated revision cannot be changed: save a new revision."),
        50490 or 50491 or 50492 or 50493 or 50496 => new AgentCatalogConflictException("A record of the connection wizard cannot be changed that way."),
        50371 or 50372 => new AgentCatalogValidationException("TOOL_PIN_INVALID", "The definition version, connection and operation must belong to your tenant and match each other."),
        50373 => new AgentCatalogValidationException("DEFINITION_VERSION_NOT_PUBLISHED", "A tool can only pin a Published definition version."),
        2601 or 2627 => new AgentCatalogConflictException("A record with the same key or name already exists, or a draft or open test already exists."),
        547 => new AgentCatalogValidationException("VALUE_OUT_OF_RANGE", "A value is out of range or breaks a rule of the data model."),
        2628 or 8152 => new AgentCatalogValidationException("VALUE_TOO_LONG", "A value is longer than allowed."),
        _ => null,
    };

    /// <summary>Formats a RowVersion column as the 16-hex-character token.</summary>
    /// <param name="reader">The reader.</param>
    /// <param name="ordinal">The column ordinal.</param>
    /// <returns>The token.</returns>
    public static string Token(SqlDataReader reader, int ordinal) => RowVersionToken.Format((byte[])reader.GetValue(ordinal));
}
