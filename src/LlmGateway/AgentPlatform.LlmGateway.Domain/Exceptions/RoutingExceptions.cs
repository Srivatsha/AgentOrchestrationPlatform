// File: RoutingExceptions.cs
// The three expected outcomes of editing a tenant's routing table, kept as distinct exception types so the
// Web API Gateway maps each to its own status (400, 404, 409) without parsing messages. Grouped in one
// file because each is a few lines and they only make sense together.

namespace AgentPlatform.LlmGateway.Domain.Exceptions;

/// <summary>Raised when a submitted route or chain fails validation (unknown provider, bad price, empty chain...).</summary>
public sealed class RoutingValidationException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What is wrong, naming the field; contains no secrets.</param>
    public RoutingValidationException(string message)
        : base(message)
    {
    }
}

/// <summary>Raised when the named route does not exist for the tenant (or belongs to another tenant: the same outcome).</summary>
public sealed class RouteNotFoundException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="routeKind">Alias or ComplexityHint.</param>
    /// <param name="routeKey">The route key that was not found.</param>
    public RouteNotFoundException(string routeKind, string routeKey)
        : base($"The {routeKind} route '{routeKey}' was not found.")
    {
    }
}

/// <summary>Raised when creating a route that already exists for the tenant.</summary>
public sealed class RouteAlreadyExistsException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="routeKind">Alias or ComplexityHint.</param>
    /// <param name="routeKey">The route key that already exists.</param>
    public RouteAlreadyExistsException(string routeKind, string routeKey)
        : base($"The {routeKind} route '{routeKey}' already exists.")
    {
    }
}
