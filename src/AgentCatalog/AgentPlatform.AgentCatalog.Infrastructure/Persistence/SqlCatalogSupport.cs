// File: SqlCatalogSupport.cs
// Small shared helpers for the two SQL stores: opening a connection, building a parameterized command
// with a bounded timeout, running a unit of work in a transaction with a short retry on the transient
// errors the per-parent locks can still produce (deadlock, a unique-key race), and translating the
// catalog's own trigger errors (50321 to 50343, including the insert-as-Published refusals 50326 and 50334) into the Domain exceptions the services speak.
// All SQL in this folder is parameterized; the only text spliced into a statement is a constant
// fragment chosen by this code or a generated parameter NAME list (@p0, @p1, ...), never a value.

using AgentPlatform.AgentCatalog.Domain.Exceptions;
using AgentPlatform.AgentCatalog.Domain.Rules;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentCatalog.Infrastructure.Persistence;

/// <summary>Connection, command and retry helpers shared by the catalog stores.</summary>
internal static class SqlCatalogSupport
{
    /// <summary>Seconds a catalog command may run; a hung database must not hold a request thread.</summary>
    private const int CommandTimeoutSeconds = 15;

    /// <summary>Opens a new connection.</summary>
    /// <param name="connectionString">The catalog database.</param>
    /// <param name="cancellationToken">Cancels the open.</param>
    /// <returns>An open connection the caller disposes.</returns>
    public static async Task<SqlConnection> OpenAsync(string connectionString, CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    /// <summary>Creates a command on the connection (and transaction, when given) with the bounded timeout.</summary>
    /// <param name="connection">The open connection.</param>
    /// <param name="transaction">The current transaction, or null.</param>
    /// <param name="sql">Parameterized SQL.</param>
    /// <param name="parameters">Named parameter values; a null value is sent as DBNull.</param>
    /// <returns>The ready command.</returns>
    public static SqlCommand Command(SqlConnection connection, SqlTransaction? transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.CommandTimeout = CommandTimeoutSeconds;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return command;
    }

    /// <summary>
    /// Runs <paramref name="work"/> in a transaction, retrying up to three times when SQL reports a
    /// deadlock or a unique-key race, and translating the catalog's trigger errors on failure.
    /// </summary>
    /// <typeparam name="T">The result type.</typeparam>
    /// <param name="connectionString">The catalog database.</param>
    /// <param name="work">The unit of work; it must be safe to run again from the start.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The work's result.</returns>
    public static async Task<T> InTransactionAsync<T>(
        string connectionString,
        Func<SqlConnection, SqlTransaction, Task<T>> work,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var connection = await OpenAsync(connectionString, cancellationToken).ConfigureAwait(false);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var result = await work(connection, transaction).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return result;
            }
            catch (SqlException ex) when (attempt < 3 && (ex.Number is 1205 or 2601 or 2627))
            {
                // Deadlock victim or a unique-key race lost to a concurrent writer: start again from the top.
                continue;
            }
            catch (SqlException ex) when (Translate(ex) is { } translated)
            {
                throw translated;
            }
        }
    }

    /// <summary>Maps a catalog trigger or constraint error to the matching Domain exception, or null for anything else.</summary>
    /// <param name="ex">The SQL error.</param>
    /// <returns>The Domain exception, or null when the error is not one the catalog defines.</returns>
    public static Exception? Translate(SqlException ex) => ex.Number switch
    {
        50324 => new AgentCatalogMakerCheckerException(),
        // 50327 (the publisher authored a pinned tool) was removed by build-simple-approvals (migration 0085) with its trigger.
        50336 => new AgentCatalogMakerCheckerException(
            "The author of this tool version cannot publish it: it writes or needs a credential scope, so a different person must publish it."),
        50335 => new AgentCatalogConflictException("The tool's name or description changed during publish; review it and publish again."),
        50323 => new AgentCatalogValidationException("Every pinned tool version must be Published before the agent version can be published."),
        50321 or 50331 or 50341 or 50342 => new AgentCatalogConflictException("A published version cannot be changed."),
        50322 or 50332 => new AgentCatalogConflictException("Content cannot change while publishing."),
        50325 or 50333 => new AgentCatalogConflictException("A published version cannot be deleted."),
        50326 or 50334 => new AgentCatalogConflictException("A version cannot be created already published."),
        50343 => new AgentCatalogValidationException("One or more tool versions were not found."),
        // build-capabilities-17a: the capability declaration triggers (migration 0082).
        50344 or 50345 => new AgentCatalogConflictException("A published version cannot be changed."),
        50350 => new AgentCatalogValidationException("CAPABILITY_DECLARATION_INVALID", "A capability declaration is not allowed: secure text needs a capability that supports it, and every allowed operation must exist and be enabled."),
        50346 or 50347 or 50349 => new AgentCatalogValidationException("CAPABILITY_CONNECTION_INVALID", "A capability's connection must belong to your tenant and match the capability."),
        50348 => new AgentCatalogMakerCheckerException(
            "The author of this version cannot publish it: it declares a capability that writes (click, type) or uses secure text, so a different person must publish it."),
        // build-agents-as-tools: the delegate pin triggers and constraints (migration 0086). The writer judges first; these repeat the rules for any writer that bypasses it.
        50560 or 50564 => new AgentCatalogValidationException(DelegationCodes.NotPublished, "Only published versions of agents can be called, and a version with delegates can only be published when they are all published."),
        50561 => new AgentCatalogConflictException("DELEGATES_FROZEN", "A published version's delegates cannot be changed."),
        50562 => new AgentCatalogValidationException(DelegationCodes.NotFound, "The agent version was not found."),
        547 when ex.Message.Contains("CK_AgentVersionDelegates_NoSelfPin", StringComparison.Ordinal) =>
            new AgentCatalogValidationException(DelegationCodes.SelfPin, "An agent cannot call itself."),
        547 when ex.Message.Contains("AgentKinds", StringComparison.Ordinal) =>
            new AgentCatalogValidationException(Application.Delegation.AgentKinds.UnknownCode, "The agent kind is not known."),
        547 when ex.Message.Contains("CK_AgentVersions_", StringComparison.Ordinal) =>
            new AgentCatalogValidationException("The tool-call caps are out of range: per response 1 to 64, per node 1 to 1000, per response not above per node."),
        547 when ex.Message.Contains("ConnectorRegistry", StringComparison.Ordinal) =>
            new AgentCatalogValidationException("ConnectorType is not registered in the connector registry."),
        _ => null,
    };

    /// <summary>The 409 message for a publish whose expected row version no longer matches the draft.</summary>
    public const string StaleVersionMessage = "The version changed after it was reviewed; reload it, review the current content, and publish again.";

    /// <summary>True when the locked row's token equals the client's expected row version.</summary>
    /// <param name="currentToken">The row's current token (16 hex characters).</param>
    /// <param name="expected">The client's expected 8 bytes, already parsed.</param>
    /// <returns>True only for an exact match.</returns>
    public static bool RowVersionMatches(string currentToken, byte[] expected) =>
        string.Equals(currentToken, RowVersionToken.Format(expected), StringComparison.Ordinal);

    /// <summary>Builds a parameter-name list such as "@p0, @p1" and its values for an IN clause.</summary>
    /// <param name="prefix">Parameter name prefix.</param>
    /// <param name="values">The values, one parameter each.</param>
    /// <returns>The comma-separated names and the (name, value) pairs.</returns>
    public static (string Names, (string Name, object? Value)[] Parameters) InList(string prefix, IReadOnlyCollection<Guid> values)
    {
        var parameters = values.Select((v, i) => ($"@{prefix}{i}", (object?)v)).ToArray();
        return (string.Join(", ", parameters.Select(p => p.Item1)), parameters);
    }
}
