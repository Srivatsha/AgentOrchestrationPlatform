// File: SqlPlatformFingerprintSource.cs
// The real IPlatformFingerprintSource (S1, W35; threat model connection-wizard.md 5.6.6). It runs the SAME fixed identity query the adapter runs after every relational login
// (SqlServerMetadataQueries.PlatformIdentity) over every platform connection string the Runner holds (ConnectionStrings:* after the vault overlay: the Runner database, the DTF store, the
// toolkit database) and keeps the answers for ten minutes. It is lazy: the first call after start (or after the cache expires) reads them; if ANY platform database cannot be read the answer is
// null, so the adapter refuses every relational connection (fail closed) rather than guess. After a failed read the next attempt waits fifteen seconds so a down database is not hammered.
// Connection strings are never logged; only counts and exception types are.

using AgentPlatform.RelationalEngine.Application.Provider;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.RelationalEngine.SqlServer.Platform;

/// <summary>Reads and caches the identity of the platform's own databases.</summary>
public sealed class SqlPlatformFingerprintSource : IPlatformFingerprintSource
{
    /// <summary>How long a successful fingerprint is reused.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(15);

    private readonly IReadOnlyList<string> _connectionStrings;
    private readonly ILogger<SqlPlatformFingerprintSource> _logger;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PlatformFingerprint? _cached;
    private DateTimeOffset _cachedAt;
    private DateTimeOffset _lastFailureAt = DateTimeOffset.MinValue;

    /// <summary>Creates the source.</summary>
    /// <param name="connectionStrings">Every platform connection string of this process (after the vault overlay); may be empty for a host that holds none.</param>
    /// <param name="logger">Logger (counts and exception types only).</param>
    /// <param name="clock">The clock (tests control it); null uses the system clock.</param>
    public SqlPlatformFingerprintSource(IEnumerable<string> connectionStrings, ILogger<SqlPlatformFingerprintSource> logger, TimeProvider? clock = null)
    {
        _connectionStrings = connectionStrings.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.Ordinal).ToList();
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Serve the cache while it is younger than ten minutes.
    /// 2. After a failure wait fifteen seconds before trying again (answer null meanwhile).
    /// 3. Read the identity of every platform connection string; any failure (or an unreadable row) makes the whole answer null and is logged by exception type only.
    /// </remarks>
    public async Task<PlatformFingerprint?> GetAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _clock.GetUtcNow();
            if (_cached is not null && now - _cachedAt < Lifetime)
            {
                return _cached;
            }

            if (now - _lastFailureAt < RetryDelay)
            {
                return null;
            }

            var identities = new List<PlatformDatabaseIdentity>();
            foreach (var connectionString in _connectionStrings)
            {
                try
                {
                    await using var connection = new SqlConnection(connectionString);
                    await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
                    await using var command = connection.CreateCommand();
                    command.CommandTimeout = 10;
                    var identity = await PlatformIdentityGuard.ReadIdentityAsync(command, cancellationToken).ConfigureAwait(false);
                    if (identity is null)
                    {
                        throw new InvalidOperationException("The identity query returned no usable row.");
                    }

                    identities.Add(identity);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError("The platform database fingerprint could not be read ({ExceptionType}); every relational connection is refused until it can.", ex.GetType().Name);
                    _cached = null;
                    _lastFailureAt = now;
                    return null;
                }
            }

            _cached = new PlatformFingerprint(identities);
            _cachedAt = now;
            _logger.LogInformation("The platform database fingerprint was read ({Count} databases).", identities.Count);
            return _cached;
        }
        finally
        {
            _gate.Release();
        }
    }
}
