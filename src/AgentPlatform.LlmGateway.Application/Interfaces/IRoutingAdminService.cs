// File: IRoutingAdminService.cs
// The admin port for a tenant's model routing table, used by the Web API Gateway. It validates every
// chain (known provider ids, non-empty model ids, non-negative prices) and clears the routing cache so the
// next call uses the change. Authorisation is the controller's job.

using AgentPlatform.LlmGateway.Application.Models;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Edits a tenant's routes (alias and complexity-hint chains).</summary>
public interface IRoutingAdminService
{
    /// <summary>Lists the tenant's routes.</summary>
    /// <param name="tenantId">The tenant (from the validated token).</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>All routes with their chains.</returns>
    Task<IReadOnlyList<RouteDefinition>> ListAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Replaces the whole chain of an existing route.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="routeKind">Alias or ComplexityHint.</param>
    /// <param name="routeKey">The route key.</param>
    /// <param name="chain">The new ordered chain.</param>
    /// <param name="actorUserId">The authenticated user.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The stored route.</returns>
    Task<RouteDefinition> ReplaceChainAsync(Guid tenantId, string routeKind, string routeKey, IReadOnlyList<RouteChainEntryInput> chain, Guid actorUserId, CancellationToken ct);

    /// <summary>Creates a new route with a chain.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="routeKind">Alias or ComplexityHint.</param>
    /// <param name="routeKey">The route key.</param>
    /// <param name="chain">The ordered chain.</param>
    /// <param name="actorUserId">The authenticated user.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The stored route.</returns>
    Task<RouteDefinition> CreateAsync(Guid tenantId, string routeKind, string routeKey, IReadOnlyList<RouteChainEntryInput> chain, Guid actorUserId, CancellationToken ct);

    /// <summary>Deletes a route.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="routeKind">Alias or ComplexityHint.</param>
    /// <param name="routeKey">The route key.</param>
    /// <param name="actorUserId">The authenticated user.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when a route was deleted.</returns>
    Task<bool> DeleteAsync(Guid tenantId, string routeKind, string routeKey, Guid actorUserId, CancellationToken ct);
}
