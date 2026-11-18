// File: RegistryReachabilityHealthCheck.cs
// The second, DISTINCT dependency component-technical-specification.md §3 names explicitly:
// "Registry reachability." Deliberately a different check from DatabaseHealthCheck, even though
// both currently happen to hit the same physical SQL Server: this check queries
// registry.WorkflowDefinitions specifically, so a scenario DatabaseHealthCheck alone could not
// catch - the database server is up, but the registry schema is missing, renamed, or the
// Workflow Registry's own migration has not been applied - is reported unhealthy here instead of
// silently passing a "the database exists" check that says nothing about the Registry. Lives in
// Infrastructure, not Api, for the same Project-structure-convention reason as
// DatabaseHealthCheck.cs (a raw ADO.NET query against another component's schema is exactly the
// concrete-SDK-touching concern this convention reserves for Infrastructure).

using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AgentPlatform.WebApiGateway.Infrastructure.HealthChecks;

/// <summary>Verifies the Workflow Registry's own schema is reachable and queryable.</summary>
public sealed class RegistryReachabilityHealthCheck : IHealthCheck
{
    /// <summary>The shared database's connection string this check queries through.</summary>
    private readonly string _connectionString;

    /// <summary>
    /// Creates the check over an already-resolved, already-validated connection string - see
    /// <c>WebApiGatewayServiceCollectionExtensions.AddWebApiGatewayCore</c>'s own file header for
    /// why this takes the raw string directly (via <c>AddTypeActivatedCheck</c>) rather than
    /// re-deriving and re-validating it from <c>IConfiguration</c> independently: a single,
    /// fail-fast-at-startup validation point, not two places that could silently disagree.
    /// </summary>
    /// <param name="connectionString">The same connection string this component's own DbContext uses.</param>
    public RegistryReachabilityHealthCheck(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <summary>
    /// Runs a trivial, real query against <c>registry.WorkflowDefinitions</c> to confirm the
    /// Registry's schema is reachable, not merely that the database server is up.
    /// </summary>
    /// <param name="context">Unused - this check needs no registration-time configuration.</param>
    /// <param name="cancellationToken">Propagates cancellation of the query.</param>
    /// <returns><see cref="HealthCheckResult.Healthy()"/> if the query succeeds; otherwise <see cref="HealthCheckResult.Unhealthy(string, Exception, IReadOnlyDictionary{string, object})"/>.</returns>
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM registry.WorkflowDefinitions;";
            command.CommandType = CommandType.Text;

            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy("registry.WorkflowDefinitions is reachable.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("The Workflow Registry's schema is not reachable.", ex);
        }
    }
}
