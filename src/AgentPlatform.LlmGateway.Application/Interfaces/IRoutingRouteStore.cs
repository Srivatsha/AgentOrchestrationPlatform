// File: IRoutingRouteStore.cs
// Persistence port for llm.Routes and llm.RouteChainEntries, implemented in Infrastructure. Every method
// is scoped by an explicit tenant id; there is no cross-tenant read or write.

using AgentPlatform.LlmGateway.Application.Models;

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Reads and writes a tenant's routes and chains.</summary>
public interface IRoutingRouteStore
{
    /// <summary>Lists every route of a tenant with its chain.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Routes ordered by kind then key.</returns>
    Task<IReadOnlyList<RouteDefinition>> ListAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Replaces a route's whole chain, or creates the route.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="routeKind">Alias or ComplexityHint.</param>
    /// <param name="routeKey">The route key.</param>
    /// <param name="chain">The validated chain.</param>
    /// <param name="actorUserId">The user making the change.</param>
    /// <param name="mode">Whether the route must already exist, must not exist, or either.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The stored route.</returns>
    /// <exception cref="AgentPlatform.LlmGateway.Domain.Exceptions.RouteNotFoundException">Replace mode and the route does not exist.</exception>
    /// <exception cref="AgentPlatform.LlmGateway.Domain.Exceptions.RouteAlreadyExistsException">Create mode and the route exists.</exception>
    Task<RouteDefinition> SaveAsync(Guid tenantId, string routeKind, string routeKey, IReadOnlyList<RouteChainEntryInput> chain, Guid actorUserId, RouteSaveMode mode, CancellationToken ct);

    /// <summary>Deletes a route and its chain.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="routeKind">Alias or ComplexityHint.</param>
    /// <param name="routeKey">The route key.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when a route was deleted.</returns>
    Task<bool> DeleteAsync(Guid tenantId, string routeKind, string routeKey, CancellationToken ct);
}

/// <summary>How <see cref="IRoutingRouteStore.SaveAsync"/> treats an existing route.</summary>
public enum RouteSaveMode
{
    /// <summary>The route must already exist (PUT).</summary>
    ReplaceExisting,

    /// <summary>The route must not exist (POST).</summary>
    CreateNew
}
