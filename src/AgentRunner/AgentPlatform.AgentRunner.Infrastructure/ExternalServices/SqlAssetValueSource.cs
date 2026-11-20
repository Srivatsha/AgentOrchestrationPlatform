// File: SqlAssetValueSource.cs
// The real IAssetValueSource: one parameterized, read-only SELECT against assets.Assets (the same
// "narrow read of another component's table when its port does not fit" pattern as
// RegistryWorkflowGraphSource). Project-overrides-tenant is applied here exactly as the Assets
// service's own IAssetReader does it (project row wins, else the tenant-level row).
//
// SECRET HANDLING: assets.Assets has no column that can hold a credential - a Credential row holds
// only (TargetType, ScopeName) pointers and this query does not even select those. A credential row
// is reported as AssetBindingKind.Credential with no value, full stop.
//
// IsSecret (build-asset-secrets): carried on a Text row's AssetBindingValue so the Gateway can withhold the
// value in step details. It is informational only; the runner never branches on it.
//
// A03: asset names reach SQL only as SqlParameters (@n0, @n1, ...); the IN-list is built from
// parameter NAMES, never from the names themselves.
//
// AUDIT (build-platform-audit PA-F04): every SECRET Text asset that wins the lookup is recorded as runner.asset.secret-bound (tenant, run, asset id;
// never the value or the name) through IAssetSecretBindingAudit BEFORE the result is returned. The write is required: when it fails the lookup throws,
// so the value never reaches the run (the activity fails and the run ends with "Could not look up the assets"). Hand-built sources without an audit port (some tests)
// record nothing; the DI composition (AddAgentRunnerInfrastructureCore) REQUIRES the port (PA-F15).

using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentPlatform.AgentRunner.Application.Bindings;
using AgentPlatform.AgentRunner.Application.Interfaces;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

/// <summary>SQL-backed <see cref="IAssetValueSource"/>.</summary>
public sealed class SqlAssetValueSource : IAssetValueSource
{
    /// <summary>Most distinct asset names one run may bind (bounds the query and the recorded activity result).</summary>
    public const int MaxNames = 50;

    private const byte TextType = 1;
    private const byte IntegerType = 2;
    private const byte BoolType = 3;
    private const byte JsonType = 4;
    private const byte CredentialType = 5;

    private readonly string _connectionString;
    private readonly ILogger<SqlAssetValueSource> _logger;
    private readonly IAssetSecretBindingAudit? _audit;

    /// <summary>Creates the source over the shared platform database.</summary>
    /// <param name="connectionString">Connection string of the database holding assets.Assets and registry.WorkflowDefinitions.</param>
    /// <param name="logger">Logger (names and counts only - never values).</param>
    /// <param name="audit">Writes the required runner.asset.secret-bound record of each secret binding (the Worker passes it); null records nothing.</param>
    public SqlAssetValueSource(string connectionString, ILogger<SqlAssetValueSource> logger, IAssetSecretBindingAudit? audit = null)
    {
        _connectionString = connectionString;
        _logger = logger;
        _audit = audit;
    }

    /// <inheritdoc/>
    public Task<IReadOnlyDictionary<string, AssetBindingValue>> ResolveAsync(
        Guid tenantId, Guid? workflowId, IReadOnlyCollection<string> names, CancellationToken cancellationToken) =>
        ResolveForRunAsync(tenantId, workflowId, null, names, cancellationToken);

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Every name starts as Missing; too many names throw.
    /// 2. One parameterized SELECT; project rows win over tenant rows.
    /// 3. PA-F04: for every winning SECRET Text asset, write runner.asset.secret-bound (tenant, run, asset id) BEFORE returning; a failure propagates and
    ///    no value is returned.
    /// </remarks>
    public async Task<IReadOnlyDictionary<string, AssetBindingValue>> ResolveForRunAsync(
        Guid tenantId, Guid? workflowId, Guid? runId, IReadOnlyCollection<string> names, CancellationToken cancellationToken)
    {
        var result = names.ToDictionary(n => n, _ => new AssetBindingValue(AssetBindingKind.Missing, null), StringComparer.Ordinal);
        if (names.Count == 0)
        {
            return result;
        }

        if (names.Count > MaxNames)
        {
            throw new InvalidOperationException($"A workflow may bind at most {MaxNames} distinct assets, but this one references {names.Count}.");
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();

        var nameList = names.ToList();
        var parameterNames = new StringBuilder();
        for (var i = 0; i < nameList.Count; i++)
        {
            var parameter = "@n" + i.ToString(CultureInfo.InvariantCulture);
            parameterNames.Append(i == 0 ? string.Empty : ", ").Append(parameter);
            command.Parameters.AddWithValue(parameter, nameList[i]);
        }

        command.CommandText =
            "SELECT a.Name, a.ProjectId, a.AssetTypeId, a.TextValue, a.IntegerValue, a.BoolValue, a.JsonValue, a.IsSecret, a.AssetId " +
            "FROM assets.Assets a " +
            "WHERE a.TenantId = @TenantId AND a.Name IN (" + parameterNames + ") " +
            "AND (a.ProjectId IS NULL OR a.ProjectId = (SELECT wd.ProjectId FROM registry.WorkflowDefinitions wd WHERE wd.WorkflowId = @WorkflowId AND wd.TenantId = @TenantId));";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@WorkflowId", (object?)workflowId ?? DBNull.Value);

        var winners = new Dictionary<string, (bool IsProject, AssetBindingValue Value, Guid AssetId)>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var name = reader.GetString(0);
            var isProject = !reader.IsDBNull(1);
            var typeId = reader.GetByte(2);

            var value = typeId switch
            {
                TextType => new AssetBindingValue(AssetBindingKind.Value, JsonSerializer.Serialize(reader.IsDBNull(3) ? string.Empty : reader.GetString(3)), reader.GetBoolean(7)),
                IntegerType => new AssetBindingValue(AssetBindingKind.Value, reader.GetInt64(4).ToString(CultureInfo.InvariantCulture)),
                BoolType => new AssetBindingValue(AssetBindingKind.Value, reader.GetBoolean(5) ? "true" : "false"),
                JsonType => new AssetBindingValue(AssetBindingKind.Value, reader.GetString(6)),
                CredentialType => new AssetBindingValue(AssetBindingKind.Credential, null),
                _ => new AssetBindingValue(AssetBindingKind.Missing, null)
            };

            if (!winners.TryGetValue(name, out var existing) || (isProject && !existing.IsProject))
            {
                winners[name] = (isProject, value, reader.GetGuid(8));
            }
        }

        if (_audit is not null)
        {
            foreach (var winner in winners.Values.Where(w => w.Value.IsSecret && w.Value.Kind == AssetBindingKind.Value).OrderBy(w => w.AssetId))
            {
                await _audit.RecordBoundAsync(new AssetSecretBinding(tenantId, runId, winner.AssetId), cancellationToken).ConfigureAwait(false);
            }
        }

        foreach (var (name, winner) in winners)
        {
            result[name] = winner.Value;
        }

        _logger.LogInformation("Resolved {Requested} asset binding(s) for tenant {TenantId}: {Found} found.", names.Count, tenantId, winners.Count);
        return result;
    }
}
