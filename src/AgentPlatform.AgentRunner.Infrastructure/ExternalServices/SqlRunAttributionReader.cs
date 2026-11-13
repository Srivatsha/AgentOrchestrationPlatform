// File: SqlRunAttributionReader.cs
// The real IRunAttributionReader: one parameterized, read-only SELECT joining execution.RunHistory to the
// run's workflow version and definition, filtered by BOTH the run id and the explicit tenant id (and the
// definition's tenant), so a run id of another tenant yields no attribution. The same "narrow read of
// another component's tables" pattern as SqlAssetValueSource. Results are cached per run for 10 minutes
// (a run's project and starter never change once the run exists); a run that is not found fails the call (fail closed, value-free exception) and is not cached.

using System.Collections.Concurrent;

using AgentPlatform.AgentRunner.Application.Interfaces;

using Microsoft.Data.SqlClient;

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

/// <summary>Reads a run's project and starter from the platform database.</summary>
public sealed class SqlRunAttributionReader : IRunAttributionReader
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    private const int SweepThreshold = 2048;

    private readonly string _connectionString;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<(Guid Tenant, Guid Run), (RunAttribution Value, DateTimeOffset ExpiresAt)> _cache = new();

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="time">The clock.</param>
    public SqlRunAttributionReader(string connectionString, TimeProvider time)
    {
        _connectionString = connectionString;
        _time = time;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Serve an unexpired cached value for (tenant, run).
    /// 2. Otherwise select the workflow's ProjectId and the run's StartedByUserId for that run and tenant.
    /// 3. No row means an unknown or foreign run: throw a value-free exception (fail closed) and do not cache it.
    /// 4. Cache and return, sweeping expired entries when the cache has grown large.
    /// </remarks>
    public async Task<RunAttribution> GetAsync(Guid tenantId, Guid runId, CancellationToken ct)
    {
        var key = (tenantId, runId);
        var now = _time.GetUtcNow();
        if (_cache.TryGetValue(key, out var cached) && cached.ExpiresAt > now)
        {
            return cached.Value;
        }

        const string sql = @"
            SELECT w.ProjectId, rh.StartedByUserId
            FROM execution.RunHistory rh
            JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = rh.WorkflowVersionId
            JOIN registry.WorkflowDefinitions w ON w.WorkflowId = v.WorkflowId AND w.TenantId = rh.TenantId
            WHERE rh.RunId = @RunId AND rh.TenantId = @TenantId;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            throw new InvalidOperationException("The run could not be attributed to a project for this tenant; the call is refused.");
        }

        var attribution = new RunAttribution(
            reader.IsDBNull(0) ? null : reader.GetGuid(0),
            reader.IsDBNull(1) ? null : reader.GetGuid(1));

        if (_cache.Count > SweepThreshold)
        {
            foreach (var pair in _cache.Where(p => p.Value.ExpiresAt <= now).ToList())
            {
                _cache.TryRemove(pair.Key, out _);
            }
        }

        _cache[key] = (attribution, now + Lifetime);
        return attribution;
    }
}
