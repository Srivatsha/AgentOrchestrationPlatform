// File: ITenantContextAccessor.cs
// The ambient read port every service depends on to answer "who am I serving right now."
// Deliberately separate from the middleware that populates it (SRP: resolution and ambient
// access are two different jobs) and from ITenantProvisioningService's administrative
// operations (ISP: read-only code never links against tenant-creation logic). Every consuming
// service should depend on this interface alone - per component-technical-specification.md
// §12's DIP note, application code never reads HttpContext.User claims directly outside the
// one piece of middleware that populates this accessor.

using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Application.Interfaces;

/// <summary>Populated once per request/orchestration by middleware; read everywhere else.</summary>
public interface ITenantContextAccessor
{
    /// <summary>
    /// The tenant resolved for the current request or orchestration scope.
    /// </summary>
    /// <exception cref="AgentPlatform.MultiTenancy.Domain.Exceptions.TenantContextNotSetException">
    /// Thrown if read before resolution has populated it for this scope - there is no default
    /// tenant to fall back to.
    /// </exception>
    TenantId Current { get; }
}
