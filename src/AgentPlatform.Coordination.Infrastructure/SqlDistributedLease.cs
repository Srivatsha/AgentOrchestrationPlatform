// File: SqlDistributedLease.cs
// The SQL Server implementation of IDistributedLease, built on an APPLICATION LOCK (sp_getapplock) so it needs no table.
//
// Design (build-platform-api-consolidation, recorded here as required):
//   * One dedicated, held-open SqlConnection per lease handle. The lock is taken with @LockOwner = 'Session', so it is owned
//     by that database session and lives exactly as long as the session does: Dispose releases it, and a process crash (or a
//     KILL of the session, or a network drop) ends the session and releases it with no cleanup code running.
//   * Acquire: sp_getapplock @LockMode = 'Exclusive', @LockTimeout = 0 (never waits). Return code >= 0 means granted.
//   * Verify (the holder's proof of ownership): the connection must still be open AND APPLOCK_MODE('public', resource,
//     'Session') must still answer 'Exclusive' on it. Any exception (connection reset, killed session) is "not held".
//   * Pooling is OFF and ConnectRetryCount is 0 for the lease connection. Pooling off means closing the connection really
//     ends the session (a pooled connection would stay alive with the lock). No connection resiliency means a dropped
//     connection is never silently re-established as a NEW session that has quietly lost the lock; the loss surfaces at the
//     next verification instead.
//   * Which database: the one the guarded work uses; the factory is built over that component's own connection string.
//   * Lease names are the app-lock resource strings (max 255 chars); they are validated against an allowlist pattern
//     because they are passed to SQL (always as parameters, never concatenated).

using System.Data;
using System.Text.RegularExpressions;
using AgentPlatform.Coordination.Application;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.Coordination.Infrastructure;

/// <summary>A session-owned SQL Server application lock exposed as an <see cref="IDistributedLease"/>.</summary>
public sealed partial class SqlDistributedLease : IDistributedLease
{
    private readonly string _connectionString;
    private SqlConnection? _connection;
    private bool _held;

    /// <summary>Creates a not-yet-acquired lease handle.</summary>
    /// <param name="name">The lease name (letters, digits, <c>.</c> <c>_</c> <c>-</c> <c>:</c>, at most 200 characters).</param>
    /// <param name="connectionString">The connection string of the database the guarded work uses.</param>
    /// <exception cref="ArgumentException">The name is not an allowed lease name, or the connection string is empty.</exception>
    public SqlDistributedLease(string name, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new ArgumentException("A lease needs a connection string.", nameof(connectionString));
        }

        if (!AllowedName().IsMatch(name ?? string.Empty))
        {
            throw new ArgumentException("A lease name may contain letters, digits and . _ - : only (at most 200 characters).", nameof(name));
        }

        Name = name!;
        var builder = new SqlConnectionStringBuilder(connectionString)
        {
            Pooling = false,
            ConnectRetryCount = 0,
            ApplicationName = "AgentPlatform.Lease:" + name,
        };
        _connectionString = builder.ConnectionString;
    }

    /// <inheritdoc />
    public string Name { get; }

    /// <summary>Gets the SQL Server session id (SPID) holding the lock, or null when not connected. Used by tests to kill the session.</summary>
    public int? SessionId { get; private set; }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Open the dedicated connection (once).
    /// 2. Call sp_getapplock with Session ownership, Exclusive mode and no wait.
    /// 3. A return code of 0 or 1 is granted; anything else (-1 timeout, -2 cancelled, -3 deadlock victim, -999 error) is not.
    /// 4. When not granted, close the connection again so a non-holder keeps no session open.
    /// </remarks>
    public async Task<bool> TryAcquireAsync(CancellationToken cancellationToken)
    {
        if (_held)
        {
            return true;
        }

        _connection ??= new SqlConnection(_connectionString);
        try
        {
            if (_connection.State != ConnectionState.Open)
            {
                await _connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            }

            await using var command = _connection.CreateCommand();
            command.CommandText = "sp_getapplock";
            command.CommandType = CommandType.StoredProcedure;
            command.CommandTimeout = 10;
            command.Parameters.AddWithValue("@Resource", Name);
            command.Parameters.AddWithValue("@LockMode", "Exclusive");
            command.Parameters.AddWithValue("@LockOwner", "Session");
            command.Parameters.AddWithValue("@LockTimeout", 0);
            var result = command.Parameters.Add("@Result", SqlDbType.Int);
            result.Direction = ParameterDirection.ReturnValue;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

            if ((int)result.Value >= 0)
            {
                _held = true;
                await using var spid = _connection.CreateCommand();
                spid.CommandText = "SELECT @@SPID;";
                SessionId = Convert.ToInt32(await spid.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
                return true;
            }
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The store is unreachable: nobody can hold the lease through us.
            await CloseConnectionAsync().ConfigureAwait(false);
            throw;
        }

        await CloseConnectionAsync().ConfigureAwait(false);
        return false;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Not held, or the connection is not open: false.
    /// 2. Ask the server which mode this session holds on the resource (APPLOCK_MODE); only 'Exclusive' proves ownership.
    /// 3. Any exception (killed session, broken connection) means the lock is gone: mark not held and answer false.
    /// </remarks>
    public async Task<bool> IsStillHeldAsync(CancellationToken cancellationToken)
    {
        if (!_held || _connection is not { State: ConnectionState.Open })
        {
            _held = false;
            return false;
        }

        try
        {
            await using var command = _connection.CreateCommand();
            command.CommandText = "SELECT APPLOCK_MODE('public', @Resource, 'Session');";
            command.CommandTimeout = 5;
            command.Parameters.AddWithValue("@Resource", Name);
            var mode = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            _held = string.Equals(mode, "Exclusive", StringComparison.Ordinal);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            _held = false;
        }

        return _held;
    }

    /// <summary>Releases the lock explicitly and closes the dedicated connection (ending the session).</summary>
    /// <returns>A task that completes when the connection is closed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_connection is { State: ConnectionState.Open } && _held)
        {
            try
            {
                await using var command = _connection.CreateCommand();
                command.CommandText = "sp_releaseapplock";
                command.CommandType = CommandType.StoredProcedure;
                command.CommandTimeout = 5;
                command.Parameters.AddWithValue("@Resource", Name);
                command.Parameters.AddWithValue("@LockOwner", "Session");
                await command.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The session is about to be closed, which releases the lock anyway.
            }
        }

        _held = false;
        await CloseConnectionAsync().ConfigureAwait(false);
    }

    /// <summary>Closes and discards the dedicated connection.</summary>
    private async Task CloseConnectionAsync()
    {
        SessionId = null;
        if (_connection is not null)
        {
            try
            {
                await _connection.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Nothing more to do: a broken connection is already gone.
            }

            _connection = null;
        }
    }

    [GeneratedRegex("^[A-Za-z0-9._:-]{1,200}$")]
    private static partial Regex AllowedName();
}

/// <summary>Creates <see cref="SqlDistributedLease"/> handles over one database.</summary>
public sealed class SqlDistributedLeaseFactory : IDistributedLeaseFactory
{
    private readonly string _connectionString;

    /// <summary>Creates the factory.</summary>
    /// <param name="connectionString">The connection string of the database the guarded work uses.</param>
    public SqlDistributedLeaseFactory(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    public IDistributedLease Create(string name) => new SqlDistributedLease(name, _connectionString);
}
