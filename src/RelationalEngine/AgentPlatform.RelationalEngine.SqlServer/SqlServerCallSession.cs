// File: SqlServerCallSession.cs
// One opened customer-database session for exactly one call (threat model R11, R12, R21, R30, R31, R33, R34, R35, R37, R38, R39). OpenAsync does, in this order:
//   1. the target policy on the details (shape, allow-list, TLS) and the integrated-security gate (an integrated login outside Development is refused);
//   2. ONE DNS resolution (an IP literal needs none), every returned address checked by DatabaseTargetPolicy.CheckResolved, the first validated address used;
//   3. the connection string from typed fields (SqlServerConnectionBuilder), a SqlCredential for a SQL login, Pooling off, connect timeout 10 s;
//   4. the fixed session settings (NOCOUNT, XACT_ABORT, QUOTED_IDENTIFIER, ANSI_NULLS, IMPLICIT_TRANSACTIONS OFF, LOCK_TIMEOUT, READ COMMITTED);
//   5. the DB_NAME() check against the configured database (DATABASE_MISMATCH, nothing else runs);
//   6. BEGIN TRANSACTION. The transaction is ALWAYS rolled back when the session is disposed, on success, failure and cancellation; this project never
//      ends a transaction any other way (an architecture test scans the sources), so even a write that slipped past the validator on a login that can
//      write is undone (R12).
// Wizard part B adds, in order: the bound-server assertion for a vault-delivered login (W32, LOGIN_HOST_MISMATCH, before any lease is used); the platform fingerprint check (S1, W35: fail closed
// when it is unreadable, and the fixed identity query immediately after OpenAsync, before the settings batch, the DB_NAME() check or any other command); and the query cost guard (S3, W37:
// SET QUERY_GOVERNOR_COST_LIMIT in the fixed settings batch, a typed integer).
// A wall-clock deadline (the call's timeout) covers open, execute and every read; the caller's token is linked to it. One session per call; never cached or
// shared across tenants or logins (R37). Every SqlException is mapped to a code by SqlServerErrorMapper; logs carry ids, codes and counts only.

using System.Data;
using System.Net;
using System.Net.Sockets;
using System.Security;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using AgentPlatform.RelationalEngine.Application.Validation;

namespace AgentPlatform.RelationalEngine.SqlServer;

/// <summary>The outcome of opening a session: the session, or a code.</summary>
/// <param name="Session">The open session, or null on failure.</param>
/// <param name="ErrorCode">The stable code on failure, else null.</param>
internal sealed record SqlServerSessionOpenResult(SqlServerCallSession? Session, string? ErrorCode);

/// <summary>An open connection inside an always-rolled-back transaction, with the call's deadline.</summary>
internal sealed class SqlServerCallSession : IAsyncDisposable
{
    /// <summary>The longest LOCK_TIMEOUT the engine sets, in milliseconds (R11).</summary>
    public const int MaxLockTimeoutMilliseconds = 5000;

    private readonly ILogger _logger;
    private readonly Guid _connectionId;
    private readonly CancellationTokenSource _deadline;
    private readonly SecureString? _secret;
    private SqlTransaction? _transaction;

    private SqlServerCallSession(SqlConnection connection, CancellationTokenSource deadline, SecureString? secret, ILogger logger, Guid connectionId)
    {
        Connection = connection;
        _deadline = deadline;
        _secret = secret;
        _logger = logger;
        _connectionId = connectionId;
    }

    /// <summary>The open connection.</summary>
    public SqlConnection Connection { get; }

    /// <summary>The always-rolled-back transaction every command must join.</summary>
    public SqlTransaction Transaction => _transaction ?? throw new InvalidOperationException("The session has no transaction.");

    /// <summary>The call's wall-clock deadline token (linked to the caller's token).</summary>
    public CancellationToken Token => _deadline.Token;

    /// <summary>Gets whether the wall-clock deadline (not the caller) ended the call.</summary>
    /// <param name="callerToken">The caller's token.</param>
    /// <returns>True when the deadline fired and the caller did not cancel.</returns>
    public bool DeadlineExpired(CancellationToken callerToken) => _deadline.IsCancellationRequested && !callerToken.IsCancellationRequested;

    /// <summary>Opens a session.</summary>
    /// <param name="context">The call context (details, login, limits, policy).</param>
    /// <param name="resolver">The DNS seam; called at most once.</param>
    /// <param name="logger">The logger (ids and codes only).</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <param name="expectedDatabaseOverride">TEST SEAM (internal, visible to the test project only): the name DB_NAME() must equal instead of the configured database, to prove DATABASE_MISMATCH on a server where the Initial Catalog always wins. Null in production.</param>
    /// <param name="identityQueryOverride">TEST SEAM (internal): replaces the fixed identity query to prove that a failing or empty identity query refuses the connection. Null in production.</param>
    /// <param name="fingerprint">The platform fingerprint source (S1). Null means a host that holds no platform database (tests and tools): nothing is refused by identity, but the identity query still runs.</param>
    /// <returns>The open session, or a stable code.</returns>
    /// <remarks>
    /// Steps: see the file header (policy, one DNS lookup and CheckResolved, typed connection string, open, fixed SET batch, DB_NAME check, BEGIN TRANSACTION).
    /// A caller cancellation propagates as OperationCanceledException; the deadline maps to DB_TIMEOUT; no driver message ever leaves this method.
    /// </remarks>
    public static async Task<SqlServerSessionOpenResult> OpenAsync(RelationalCallContext context, IHostAddressResolver resolver, ILogger logger, CancellationToken cancellationToken, string? expectedDatabaseOverride = null, IPlatformFingerprintSource? fingerprint = null, string? identityQueryOverride = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var details = context.Details;
        var policyCode = context.Policy.CheckDetails(details);
        if (policyCode is not null)
        {
            return new SqlServerSessionOpenResult(null, policyCode);
        }

        if (context.Login.Kind == DatabaseLoginKind.IntegratedSecurity && !context.Policy.IsDevelopment)
        {
            // R35 defence in depth: the login source already refuses this; the adapter never connects with the host's own identity outside Development.
            return new SqlServerSessionOpenResult(null, RelationalErrorCodes.LoginSourceUnavailable);
        }

        // W32: a SQL login minted by the Broker source carries the server it was leased for; it is never used against another. Outside Development a SQL login with no bound server is refused too.
        if (context.Login.Kind == DatabaseLoginKind.SqlPassword)
        {
            var expectedKey = DatabaseServerKey.For(details.Server, details.Port);
            if ((context.Login.BoundServer is null && !context.Policy.IsDevelopment) || (context.Login.BoundServer is not null && !string.Equals(context.Login.BoundServer, expectedKey, StringComparison.Ordinal)))
            {
                logger.LogWarning("Relational login for connection {ConnectionId} is not bound to this server; refused with {Code}.", context.ConnectionId, RelationalErrorCodes.LoginHostMismatch);
                return new SqlServerSessionOpenResult(null, RelationalErrorCodes.LoginHostMismatch);
            }
        }

        var timeout = TimeSpan.FromSeconds(Math.Clamp(context.Limits.TimeoutSeconds, 1, RelationalLimits.PlatformMaxTimeoutSeconds));
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        SqlConnection? connection = null;
        SecureString? secret = null;
        try
        {
            // S1: the platform fingerprint must be readable before anything connects (fail closed).
            PlatformFingerprint? platform = PlatformFingerprintOrNone(fingerprint);
            if (fingerprint is not null)
            {
                platform = await fingerprint.GetAsync(deadline.Token).ConfigureAwait(false);
                if (platform is null)
                {
                    logger.LogWarning("Relational connection {ConnectionId} refused: the platform fingerprint is unavailable ({Code}).", context.ConnectionId, RelationalErrorCodes.PlatformIdentityUnavailable);
                    deadline.Dispose();
                    return new SqlServerSessionOpenResult(null, RelationalErrorCodes.PlatformIdentityUnavailable);
                }
            }

            var backslash = details.Server.IndexOf('\\');
            var host = backslash >= 0 ? details.Server[..backslash] : details.Server;
            IReadOnlyList<IPAddress> addresses;
            if (IPAddress.TryParse(host, out var literal))
            {
                addresses = new[] { literal };
            }
            else
            {
                try
                {
                    addresses = await resolver.ResolveAsync(host, deadline.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is SocketException or ArgumentException or InvalidOperationException)
                {
                    logger.LogWarning("Relational DNS resolution failed for connection {ConnectionId} ({ExceptionType}).", context.ConnectionId, ex.GetType().Name);
                    deadline.Dispose();
                    return new SqlServerSessionOpenResult(null, RelationalErrorCodes.DnsFailed);
                }
            }

            var addressCode = context.Policy.CheckResolved(details, addresses);
            if (addressCode is not null)
            {
                logger.LogWarning("Relational target refused for connection {ConnectionId} with {Code}.", context.ConnectionId, addressCode);
                deadline.Dispose();
                return new SqlServerSessionOpenResult(null, addressCode);
            }

            // Resolve once, connect by IP: prefer an IPv4 answer, otherwise the first (every address already passed the policy).
            var address = addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).First();
            // Development only: a named instance on this machine (every address is loopback) is reached over shared memory, which never leaves the machine.
            var local = context.Policy.IsDevelopment && backslash >= 0 && addresses.All(IPAddress.IsLoopback);
            var settings = SqlServerConnectionBuilder.Build(details, address, context.Login, local);
            secret = settings.Secret;
            connection = settings.Credential is null ? new SqlConnection(settings.ConnectionString) : new SqlConnection(settings.ConnectionString, settings.Credential);
            await connection.OpenAsync(deadline.Token).ConfigureAwait(false);

            // S1: the first command on a new connection is the fixed identity query; a target that is one of the platform's own databases is refused and nothing else runs.
            await using (var identityCommand = connection.CreateCommand())
            {
                identityCommand.CommandTimeout = (int)timeout.TotalSeconds;
                PlatformDatabaseIdentity? identity;
                try
                {
                    identity = await PlatformIdentityGuard.ReadIdentityAsync(identityCommand, deadline.Token, identityQueryOverride).ConfigureAwait(false);
                }
                catch (SqlException ex)
                {
                    SqlServerErrorMapper.Log(logger, ex, RelationalErrorCodes.PlatformIdentityCheckFailed, context.ConnectionId);
                    identity = null;
                }

                var identityCode = identity is null
                    ? RelationalErrorCodes.PlatformIdentityCheckFailed
                    : PlatformIdentityGuard.Evaluate(identity, platform ?? new PlatformFingerprint(Array.Empty<PlatformDatabaseIdentity>()), context.Policy.IsDevelopment);
                if (identityCode is not null)
                {
                    logger.LogWarning("Relational target refused for connection {ConnectionId} with {Code}; nothing was run.", context.ConnectionId, identityCode);
                    await CloseAsync(connection, secret).ConfigureAwait(false);
                    deadline.Dispose();
                    return new SqlServerSessionOpenResult(null, identityCode);
                }
            }

            var lockTimeout = (int)Math.Min(timeout.TotalMilliseconds, MaxLockTimeoutMilliseconds);
            await using (var set = connection.CreateCommand())
            {
                set.CommandText = SessionSettingsBatch(lockTimeout, RelationalLimits.ResolveQueryCostLimit(details.CostGuardMode, details.CostGuardLimit, context.Policy.QueryCostLimit));
                set.CommandTimeout = (int)timeout.TotalSeconds;
                await set.ExecuteNonQueryAsync(deadline.Token).ConfigureAwait(false);
            }

            await using (var name = connection.CreateCommand())
            {
                name.CommandText = "SELECT DB_NAME();";
                name.CommandTimeout = (int)timeout.TotalSeconds;
                var actual = await name.ExecuteScalarAsync(deadline.Token).ConfigureAwait(false) as string;
                if (!string.Equals(actual, expectedDatabaseOverride ?? details.Database, StringComparison.OrdinalIgnoreCase))
                {
                    logger.LogWarning("Relational connection {ConnectionId} reached a different database than configured; nothing was run.", context.ConnectionId);
                    await CloseAsync(connection, secret).ConfigureAwait(false);
                    deadline.Dispose();
                    return new SqlServerSessionOpenResult(null, RelationalErrorCodes.DatabaseMismatch);
                }
            }

            var session = new SqlServerCallSession(connection, deadline, secret, logger, context.ConnectionId);
            session._transaction = (SqlTransaction)await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, deadline.Token).ConfigureAwait(false);
            return new SqlServerSessionOpenResult(session, null);
        }
        catch (SqlException ex)
        {
            var code = SqlServerErrorMapper.Map(ex);
            if (code == RelationalErrorCodes.DbTimeout && connection?.State != ConnectionState.Open)
            {
                // A timeout before the connection was open means the server never answered the connect or the login handshake: that is "unreachable", not a slow query.
                code = RelationalErrorCodes.DbUnreachable;
            }

            SqlServerErrorMapper.Log(logger, ex, code, context.ConnectionId);
            await CloseAsync(connection, secret).ConfigureAwait(false);
            deadline.Dispose();
            return new SqlServerSessionOpenResult(null, code);
        }
        catch (OperationCanceledException)
        {
            var expired = deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
            await CloseAsync(connection, secret).ConfigureAwait(false);
            deadline.Dispose();
            if (expired)
            {
                return new SqlServerSessionOpenResult(null, RelationalErrorCodes.DbTimeout);
            }

            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            logger.LogError("Relational connection {ConnectionId} could not be opened ({ExceptionType}).", context.ConnectionId, ex.GetType().Name);
            await CloseAsync(connection, secret).ConfigureAwait(false);
            deadline.Dispose();
            return new SqlServerSessionOpenResult(null, RelationalErrorCodes.DbQueryFailed);
        }
    }

    /// <summary>The fixed session-settings batch (R11, S3); the only variable parts are two integers: the lock timeout and the query cost limit.</summary>
    /// <param name="lockTimeoutMilliseconds">min(command timeout, 5 s) in milliseconds.</param>
    /// <param name="queryCostLimit">The estimated-cost limit for SET QUERY_GOVERNOR_COST_LIMIT (0 turns the guard off); a typed integer, never text.</param>
    /// <returns>The batch text.</returns>
    public static string SessionSettingsBatch(int lockTimeoutMilliseconds, int queryCostLimit) =>
        "SET NOCOUNT ON; SET XACT_ABORT ON; SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON; SET IMPLICIT_TRANSACTIONS OFF; SET LOCK_TIMEOUT "
        + lockTimeoutMilliseconds.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + "; SET TRANSACTION ISOLATION LEVEL READ COMMITTED; SET QUERY_GOVERNOR_COST_LIMIT "
        + Math.Max(0, queryCostLimit).ToString(System.Globalization.CultureInfo.InvariantCulture)
        + ";";

    /// <summary>The fingerprint used when the host supplies no source: no platform database is known.</summary>
    /// <param name="source">The source, or null.</param>
    /// <returns>An empty fingerprint when there is no source; null otherwise (the caller reads the source).</returns>
    private static PlatformFingerprint? PlatformFingerprintOrNone(IPlatformFingerprintSource? source) =>
        source is null ? new PlatformFingerprint(Array.Empty<PlatformDatabaseIdentity>()) : null;

    /// <summary>Creates a command on this session's connection and transaction with the call's timeout.</summary>
    /// <param name="commandText">The command text (engine-authored, a reviewed template, or built by ReadTableSqlBuilder).</param>
    /// <param name="timeoutSeconds">The command timeout in seconds.</param>
    /// <returns>The command (the caller disposes it).</returns>
    public SqlCommand CreateCommand(string commandText, int timeoutSeconds)
    {
        var command = Connection.CreateCommand();
        command.CommandText = commandText;
        command.CommandType = CommandType.Text;
        command.CommandTimeout = Math.Clamp(timeoutSeconds, 1, RelationalLimits.PlatformMaxTimeoutSeconds);
        command.Transaction = Transaction;
        return command;
    }

    /// <summary>Rolls the transaction back (always), closes the connection and releases the credential and the deadline.</summary>
    /// <returns>A task that completes when everything is released; it never throws.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_transaction is not null)
        {
            try
            {
                await _transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The connection may already be broken (timeout, cancel); the server rolls an unfinished transaction back when the session ends.
                _logger.LogWarning("Relational rollback for connection {ConnectionId} raised {ExceptionType}; the session is closed.", _connectionId, ex.GetType().Name);
            }

            await _transaction.DisposeAsync().ConfigureAwait(false);
            _transaction = null;
        }

        await CloseAsync(Connection, _secret).ConfigureAwait(false);
        _deadline.Dispose();
    }

    /// <summary>Closes and disposes a connection and its secure string without throwing.</summary>
    private static async Task CloseAsync(SqlConnection? connection, SecureString? secret)
    {
        if (connection is not null)
        {
            try
            {
                await connection.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Closing a broken connection can fail; nothing more can be done and nothing may leak.
            }
        }

        secret?.Dispose();
    }
}
