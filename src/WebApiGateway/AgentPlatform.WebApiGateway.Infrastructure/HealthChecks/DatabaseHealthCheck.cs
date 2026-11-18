// File: DatabaseHealthCheck.cs
// Backs component-technical-specification.md §3's Deliverables: "Health endpoint checking real
// dependencies (DB, Registry reachability), not just process liveness." This check verifies real
// SQL Server connectivity through this component's own WebApiGatewayDbContext - a process-up
// check alone (the DoD's explicit "not just...") would stay green even if the database were
// completely unreachable. Lives in Infrastructure, not Api, because it takes a direct dependency
// on the concrete WebApiGatewayDbContext - per the Project structure convention, Program.cs (the
// composition root) is the only file outside Infrastructure itself allowed to reference this
// namespace; Program.cs registers this class by type by referencing Infrastructure, exactly like
// every other concrete Infrastructure wiring decision.

using AgentPlatform.WebApiGateway.Infrastructure.Persistence;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace AgentPlatform.WebApiGateway.Infrastructure.HealthChecks;

/// <summary>Verifies this component's own SQL Server database is actually reachable.</summary>
public sealed class DatabaseHealthCheck : IHealthCheck
{
    /// <summary>The context whose connection this check opens.</summary>
    private readonly WebApiGatewayDbContext _dbContext;

    /// <summary>Creates the check over this component's own EF Core context.</summary>
    /// <param name="dbContext">The context whose connection this check opens.</param>
    public DatabaseHealthCheck(WebApiGatewayDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <summary>
    /// Opens a real connection to confirm the database is reachable.
    /// </summary>
    /// <param name="context">Unused - this check needs no registration-time configuration.</param>
    /// <param name="cancellationToken">Propagates cancellation of the connectivity check.</param>
    /// <returns><see cref="HealthCheckResult.Healthy()"/> if <c>CanConnectAsync</c> succeeds; otherwise <see cref="HealthCheckResult.Unhealthy(string, Exception, IReadOnlyDictionary{string, object})"/>.</returns>
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var canConnect = await _dbContext.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false);
            return canConnect
                ? HealthCheckResult.Healthy("Database is reachable.")
                : HealthCheckResult.Unhealthy("Database.CanConnectAsync returned false.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Database connection attempt threw.", ex);
        }
    }
}
