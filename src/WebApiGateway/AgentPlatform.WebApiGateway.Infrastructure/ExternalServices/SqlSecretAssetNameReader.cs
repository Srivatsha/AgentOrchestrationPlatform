// File: SqlSecretAssetNameReader.cs
// build-asset-secrets: tells the Gateway which of a run's bound asset names are secret in the tenant NOW,
// so step details can mask a value that was flagged secret after the run started. A narrow cross-schema
// read of assets.Assets, like the other Gateway readers: it selects NAMES ONLY (never a value or any other
// column), parameterized (names reach SQL only as SqlParameters; the IN list is built from parameter
// names), scoped by the tenant from the caller's validated claims. Conservative: a name counts when ANY
// row of that name in the tenant (tenant level or any project) is secret.

using System.Globalization;
using System.Text;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>ADO.NET <see cref="ISecretAssetNameReader"/> over <c>assets.Assets</c>.</summary>
public sealed class SqlSecretAssetNameReader : ISecretAssetNameReader
{
    /// <summary>Most names one lookup accepts (a run binds at most 50 distinct assets); more is refused, which the caller treats as fail closed.</summary>
    public const int MaxNames = 200;

    private readonly string _connectionString;

    /// <summary>Creates the reader over the shared database connection string.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlSecretAssetNameReader(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. No names, nothing to ask. More than MaxNames throws (the factory fails closed).
    /// 2. Run one parameterized query: DISTINCT Name where TenantId and IsSecret = 1 and Name is one of the parameters.
    /// 3. Return the names the database reports.
    /// </remarks>
    public async Task<IReadOnlyCollection<string>> GetSecretNamesAsync(TenantId tenantId, IReadOnlyCollection<string> names, CancellationToken cancellationToken = default)
    {
        if (names.Count == 0)
        {
            return Array.Empty<string>();
        }

        if (names.Count > MaxNames)
        {
            throw new InvalidOperationException($"At most {MaxNames} asset names can be checked at once.");
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();

        var parameterNames = new StringBuilder();
        var index = 0;
        foreach (var name in names)
        {
            var parameter = "@n" + index.ToString(CultureInfo.InvariantCulture);
            parameterNames.Append(index == 0 ? string.Empty : ", ").Append(parameter);
            command.Parameters.AddWithValue(parameter, name);
            index++;
        }

        command.CommandText =
            "SELECT DISTINCT Name FROM assets.Assets WHERE TenantId = @TenantId AND IsSecret = 1 AND Name IN (" + parameterNames + ");";
        command.Parameters.AddWithValue("@TenantId", tenantId.Value);

        var secretNames = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            secretNames.Add(reader.GetString(0));
        }

        return secretNames;
    }
}
