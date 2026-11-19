// File: PlatformFingerprint.cs
// The platform's own database fingerprint (S1, W35; threat model connection-wizard.md 5.6.6). At Runner start (and every 10 minutes) the Runner runs the SAME fixed identity query the
// adapter runs after every relational login over each platform connection string it holds (the Runner database, the DTF store, the toolkit database) and keeps what it learned here:
// the machine and instance names, the database GUID (service_broker_guid), the availability-group id and the database name of each. The adapter compares the identity of the database it
// has just logged in to with this set and refuses a target that IS one of ours, whatever name, address, port or alias was used to reach it. If the fingerprint cannot be read the source
// answers null and every relational connection is refused (fail closed). These are identifiers of servers and databases, never credentials.

namespace AgentPlatform.RelationalEngine.Application.Provider;

/// <summary>The identity of one database as the server reports it after login.</summary>
/// <param name="MachineName">SERVERPROPERTY('MachineName').</param>
/// <param name="InstanceName">SERVERPROPERTY('InstanceName'), or MSSQLSERVER for the default instance.</param>
/// <param name="DatabaseGuid">sys.databases.service_broker_guid of the current database.</param>
/// <param name="GroupDatabaseId">sys.databases.group_database_id (availability group), or null when the database is not in one.</param>
/// <param name="DatabaseName">DB_NAME().</param>
public sealed record PlatformDatabaseIdentity(string MachineName, string InstanceName, Guid DatabaseGuid, Guid? GroupDatabaseId, string DatabaseName);

/// <summary>The identities of every platform database this process uses.</summary>
/// <param name="Identities">One identity per platform database (duplicates allowed).</param>
public sealed record PlatformFingerprint(IReadOnlyList<PlatformDatabaseIdentity> Identities);

/// <summary>Supplies the platform fingerprint to the adapter.</summary>
public interface IPlatformFingerprintSource
{
    /// <summary>Gets the current fingerprint.</summary>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The fingerprint, or null when it could not be read (the adapter then refuses every connection: PLATFORM_IDENTITY_UNAVAILABLE).</returns>
    Task<PlatformFingerprint?> GetAsync(CancellationToken cancellationToken);
}

/// <summary>A fixed fingerprint (tests, tools and hosts that hold no platform database).</summary>
public sealed class StaticPlatformFingerprintSource : IPlatformFingerprintSource
{
    private readonly PlatformFingerprint? _fingerprint;

    /// <summary>Creates the source.</summary>
    /// <param name="fingerprint">The fingerprint to answer, or null to simulate an unreadable one.</param>
    public StaticPlatformFingerprintSource(PlatformFingerprint? fingerprint) => _fingerprint = fingerprint;

    /// <summary>A source that knows no platform database (the host holds none): nothing is refused by identity.</summary>
    public static StaticPlatformFingerprintSource None { get; } = new(new PlatformFingerprint(Array.Empty<PlatformDatabaseIdentity>()));

    /// <inheritdoc/>
    public Task<PlatformFingerprint?> GetAsync(CancellationToken cancellationToken) => Task.FromResult(_fingerprint);
}
