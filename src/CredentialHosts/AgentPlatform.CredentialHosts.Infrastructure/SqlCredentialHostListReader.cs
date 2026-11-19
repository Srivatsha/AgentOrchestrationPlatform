// File: SqlCredentialHostListReader.cs
// The SQL reader behind ICredentialHostPolicy (threat model connection-wizard.md section 5.2; used by the Credential Broker, the Runner and the Platform API, each with its own
// platform connection string). Read-only, parameterised, explicit SqlDbType, no AddWithValue. It answers one question: "does this scope have a host list, and which Active
// entries are on it?" A scope is BOUND when its security.CredentialScopeHostBindings row exists; a stored entry that no longer normalises is DROPPED (fail closed) and
// logged by count only. Any SQL failure propagates: the policy turns it into a ListUnavailable refusal.

using AgentPlatform.CredentialHosts.Application;
using AgentPlatform.CredentialHosts.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using System.Data;

namespace AgentPlatform.CredentialHosts.Infrastructure;

/// <summary>Reads a credential scope's bound state and Active entries from SQL Server.</summary>
public sealed class SqlCredentialHostListReader : ICredentialHostListReader
{
    private readonly Func<string> _connectionString;
    private readonly ILogger<SqlCredentialHostListReader> _logger;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">Resolves the host's platform connection string at use time (so a vault overlay applied after registration is honoured).</param>
    /// <param name="logger">Logs the count of dropped entries only.</param>
    public SqlCredentialHostListReader(Func<string> connectionString, ILogger<SqlCredentialHostListReader> logger)
    {
        _connectionString = connectionString;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. One batch, two result sets: the binding row (exists or not) and the scope's Active entries (never Pending). Target type and scope name are compared with an EXPLICIT
    ///    case-insensitive collation (WA-F03), like the Broker's vault path that lower-cases both, so a different deployment collation can never read a case variant of a bound pair as unbound.
    /// 2. No binding row is an UNBOUND scope (null). Otherwise normalise every stored entry with the target type's rules; an entry that fails is dropped (never matched).
    /// </remarks>
    public async Task<CredentialHostList?> ReadAsync(Guid tenantId, string targetType, string scopeName, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_connectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT 1 FROM security.CredentialScopeHostBindings
WHERE TenantId = @TenantId AND TargetType COLLATE Latin1_General_CI_AS = @TargetType AND ScopeName COLLATE Latin1_General_CI_AS = @ScopeName;
SELECT EntryId, HostPattern, Port, TargetType FROM security.CredentialScopeAllowedHosts
WHERE TenantId = @TenantId AND TargetType COLLATE Latin1_General_CI_AS = @TargetType AND ScopeName COLLATE Latin1_General_CI_AS = @ScopeName AND Status = N'Active';";
        command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@TargetType", SqlDbType.NVarChar, 50) { Value = targetType });
        command.Parameters.Add(new SqlParameter("@ScopeName", SqlDbType.NVarChar, 100) { Value = scopeName });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var bound = await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        var entries = new List<CredentialHostEntry>();
        var dropped = 0;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var parsed = CredentialHostNormalizer.FromEntry(reader.GetString(1), reader.GetInt32(2), reader.GetString(3)); // the STORED target type decides the normalisation rules, so a case variant in the query cannot change them
            if (parsed.IsOk)
            {
                entries.Add(new CredentialHostEntry(reader.GetGuid(0), parsed.Value!));
            }
            else
            {
                dropped++;
            }
        }

        if (dropped > 0)
        {
            _logger.LogError("{Dropped} stored allowed-host entr(ies) no longer normalise and are ignored (fail closed).", dropped);
        }

        return bound ? new CredentialHostList(entries) : null;
    }
}
