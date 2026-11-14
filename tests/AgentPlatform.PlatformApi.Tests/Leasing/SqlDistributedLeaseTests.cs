// File: SqlDistributedLeaseTests.cs
// The SQL lease against the REAL SQL Server (the test database from AGENTPLATFORM_TEST_DATABASE): exclusivity per name,
// independence between names, release on dispose, release when the holder's session is killed (the stand-in for a crashed
// process: the session ends and SQL Server drops a session-owned application lock), and the holder's ability to DETECT that
// loss through IsStillHeldAsync. A separate admin connection plays the part of "something else kills the holder".
// Every test uses its own lease name, so tests never interfere with each other or with a running host.

using AgentPlatform.Coordination.Infrastructure;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.PlatformApi.Tests.Leasing;

/// <summary>Real-database tests of <see cref="SqlDistributedLease"/>.</summary>
public sealed class SqlDistributedLeaseTests
{
    private static string NewName() => "platformapi-tests:" + Guid.NewGuid().ToString("N");

    private static SqlDistributedLease Lease(string name) => new(name, TestDatabase.ConnectionString());

    /// <summary>Kills a SQL Server session from a separate admin connection, but only a session that belongs to the test database.</summary>
    /// <param name="sessionId">The session to kill.</param>
    /// <exception cref="InvalidOperationException">The session is not in the test database (for example the owner's dev session).</exception>
    /// <remarks>
    /// Steps:
    /// 1. Look up the session's database_id and compare it with DB_ID() of the test connection.
    /// 2. Refuse (throw) when it differs or the session does not exist.
    /// 3. Otherwise issue KILL.
    /// </remarks>
    internal static async Task KillSessionAsync(int sessionId)
    {
        await using var admin = new SqlConnection(TestDatabase.ConnectionString());
        await admin.OpenAsync();
        await using var guard = admin.CreateCommand();
        guard.CommandText = "SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE session_id = @S AND database_id = DB_ID();";
        guard.Parameters.AddWithValue("@S", sessionId);
        if ((int)(await guard.ExecuteScalarAsync())! != 1)
        {
            throw new InvalidOperationException($"Refusing to KILL session {sessionId}: it is not a session of the test database {TestDatabase.Name}.");
        }

        await using var command = admin.CreateCommand();
        command.CommandText = $"KILL {sessionId};";
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>
    /// Finds the session that currently HOLDS the named lease: joins the sessions carrying the lease application name to a granted
    /// APPLICATION lock, so a session that is merely waiting (or a stale one) is never picked.
    /// </summary>
    /// <param name="name">The lease name (the application name is "AgentPlatform.Lease:" + name).</param>
    /// <returns>The holder's session id (test database only), or 0 when nobody holds it.</returns>
    internal static async Task<int> LeaderSessionAsync(string name)
    {
        await using var admin = new SqlConnection(TestDatabase.ConnectionString());
        await admin.OpenAsync();
        await using var command = admin.CreateCommand();
        command.CommandText = @"SELECT TOP 1 s.session_id FROM sys.dm_exec_sessions s
            JOIN sys.dm_tran_locks l ON l.request_session_id = s.session_id AND l.resource_type = 'APPLICATION' AND l.request_status = 'GRANT'
            WHERE s.program_name = @P AND l.resource_database_id = DB_ID() AND s.database_id = DB_ID();";
        command.Parameters.AddWithValue("@P", "AgentPlatform.Lease:" + name);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }

    /// <summary>Returns how many sessions currently carry the lease connection's application name for this lease name.</summary>
    private static async Task<int> OpenSessionsAsync(string name)
    {
        await using var admin = new SqlConnection(TestDatabase.ConnectionString());
        await admin.OpenAsync();
        await using var command = admin.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE program_name = @P AND database_id = DB_ID();";
        command.Parameters.AddWithValue("@P", "AgentPlatform.Lease:" + name);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    /// <summary>Two handles on the same name: exactly one acquires, the other is told no (without waiting).</summary>
    [Fact]
    public async Task TwoHandlesOnTheSameName_OnlyOneAcquires()
    {
        var name = NewName();
        await using var first = Lease(name);
        await using var second = Lease(name);

        Assert.True(await first.TryAcquireAsync(CancellationToken.None));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.False(await second.TryAcquireAsync(CancellationToken.None));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), "a refused acquire must not wait");

        Assert.True(await first.IsStillHeldAsync(CancellationToken.None));
        Assert.False(await second.IsStillHeldAsync(CancellationToken.None));
    }

    /// <summary>Different names are independent leases.</summary>
    [Fact]
    public async Task DifferentNames_AreIndependent()
    {
        await using var a = Lease(NewName());
        await using var b = Lease(NewName());

        Assert.True(await a.TryAcquireAsync(CancellationToken.None));
        Assert.True(await b.TryAcquireAsync(CancellationToken.None));
    }

    /// <summary>Acquiring twice on the same handle is idempotent; a handle that never acquired is not held.</summary>
    [Fact]
    public async Task Acquire_IsIdempotent_AndAnUnacquiredHandleIsNotHeld()
    {
        await using var lease = Lease(NewName());

        Assert.False(await lease.IsStillHeldAsync(CancellationToken.None));
        Assert.True(await lease.TryAcquireAsync(CancellationToken.None));
        Assert.True(await lease.TryAcquireAsync(CancellationToken.None));
        Assert.True(await lease.IsStillHeldAsync(CancellationToken.None));
    }

    /// <summary>Disposing the holder releases the lease at once and ends its database session (no pooled connection keeps the lock).</summary>
    [Fact]
    public async Task DisposingTheHolder_ReleasesTheLease_AndEndsItsSession()
    {
        var name = NewName();
        var holder = Lease(name);
        await using var other = Lease(name);
        Assert.True(await holder.TryAcquireAsync(CancellationToken.None));
        Assert.Equal(1, await OpenSessionsAsync(name));

        await holder.DisposeAsync();

        Assert.True(await other.TryAcquireAsync(CancellationToken.None));
        Assert.False(await holder.IsStillHeldAsync(CancellationToken.None));
        Assert.Equal(1, await OpenSessionsAsync(name));
        await other.DisposeAsync();
        var remaining = 1;
        for (var i = 0; i < 40 && remaining != 0; i++)
        {
            remaining = await OpenSessionsAsync(name);
            if (remaining != 0)
            {
                await Task.Delay(50);
            }
        }

        Assert.Equal(0, remaining);
    }

    /// <summary>
    /// The crash case: the holder's database session is killed from outside. The holder DETECTS the loss at its next ownership
    /// check, and another handle can acquire straight away (SQL Server dropped the session-owned lock with the session).
    /// </summary>
    [Fact]
    public async Task WhenTheHoldersSessionIsKilled_TheHolderDetectsLoss_AndAnotherHandleAcquires()
    {
        var name = NewName();
        await using var holder = Lease(name);
        await using var other = Lease(name);
        Assert.True(await holder.TryAcquireAsync(CancellationToken.None));
        Assert.False(await other.TryAcquireAsync(CancellationToken.None));

        await KillSessionAsync(holder.SessionId!.Value);

        Assert.False(await holder.IsStillHeldAsync(CancellationToken.None));
        var acquired = false;
        for (var i = 0; i < 50 && !acquired; i++)
        {
            acquired = await other.TryAcquireAsync(CancellationToken.None);
            if (!acquired)
            {
                await Task.Delay(100);
            }
        }

        Assert.True(acquired, "the second handle should acquire once the killed session's lock is dropped");
    }

    /// <summary>A lease name is passed to SQL only as a parameter and only when it matches the allowlist.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("name with spaces")]
    [InlineData("x'; DROP TABLE tenancy.Tenants; --")]
    [InlineData("semi;colon")]
    public void InvalidLeaseNames_AreRejected(string name)
    {
        Assert.Throws<ArgumentException>(() => new SqlDistributedLease(name, TestDatabase.ConnectionString()));
    }

    /// <summary>The lease holds its own connection settings: no pooling and no connection resiliency (so a drop is never silently healed into a lock-less new session).</summary>
    [Fact]
    public async Task TheLeaseConnection_IsOwnedNotPooled()
    {
        var name = NewName();
        await using var lease = Lease(name);
        Assert.True(await lease.TryAcquireAsync(CancellationToken.None));

        await using var admin = new SqlConnection(TestDatabase.ConnectionString());
        await admin.OpenAsync();
        await using var command = admin.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE session_id = @S AND program_name = @P;";
        command.Parameters.AddWithValue("@S", lease.SessionId!.Value);
        command.Parameters.AddWithValue("@P", "AgentPlatform.Lease:" + name);
        Assert.Equal(1, (int)(await command.ExecuteScalarAsync())!);
    }

    /// <summary>
    /// Proves the test helpers are scoped to the test database: a decoy holder of the SAME lease name in tempdb (standing in for the
    /// owner's dev API session on the same instance) is never returned as the leader, cannot be killed, and does not show in the counts.
    /// </summary>
    [Fact]
    public async Task ADecoyHolderInAnotherDatabase_IsNeverSeenOrKilledByTheHelpers()
    {
        var name = NewName();
        var decoyConnection = new SqlConnectionStringBuilder(TestDatabase.ConnectionString()) { InitialCatalog = "tempdb" }.ConnectionString;
        await using var decoy = new SqlDistributedLease(name, decoyConnection);
        Assert.True(await decoy.TryAcquireAsync(CancellationToken.None));
        var decoySession = decoy.SessionId!.Value;

        Assert.NotEqual(decoySession, await LeaderSessionAsync(name));
        Assert.Equal(0, await LeaderSessionAsync(name));
        Assert.Equal(0, await OpenSessionsAsync(name));
        await Assert.ThrowsAsync<InvalidOperationException>(() => KillSessionAsync(decoySession));
        Assert.True(await decoy.IsStillHeldAsync(CancellationToken.None));

        // A real holder of the same name in the test database does not contend with the decoy and is the one reported.
        await using var real = Lease(name);
        Assert.True(await real.TryAcquireAsync(CancellationToken.None));
        Assert.Equal(real.SessionId!.Value, await LeaderSessionAsync(name));
        Assert.Equal(1, await OpenSessionsAsync(name));
    }
}
