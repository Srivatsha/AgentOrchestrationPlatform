// File: ISessionProfileReader.cs
// Added to fix a real reported UX bug - see SessionProfile.cs's own header for the full context.
// A narrow, read-only "who am I" lookup: callers may only ever ask for their OWN tenant/user ids
// (SessionController.cs resolves both from the validated JWT, never from a route/query
// parameter) - this interface intentionally has no overload that accepts an arbitrary tenant or
// user id from an untrusted caller.

namespace AgentPlatform.WebApiGateway.Application.Interfaces;

using AgentPlatform.WebApiGateway.Application.Models;

/// <summary>Resolves a tenant id + user id pair into their human-readable display names.</summary>
public interface ISessionProfileReader
{
    /// <summary>
    /// Looks up the tenant's <c>Name</c> and the user's <c>DisplayName</c>.
    /// </summary>
    /// <param name="tenantId">The tenant to resolve - must be the caller's own ambient tenant id.</param>
    /// <param name="userId">The user to resolve - must be the caller's own id, from the validated "sub" claim.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>The resolved names (either of which may be <c>null</c> if that row is missing),
    /// or a fully <c>null</c> <see cref="SessionProfile"/> if neither row was found.</returns>
    Task<SessionProfile?> GetSessionProfileAsync(Guid tenantId, Guid userId, CancellationToken ct);

    /// <summary>
    /// Lists every permission code the caller holds through their database personas in this tenant.
    /// Drives the Console's route guards and navigation (UX only; the server re-checks every call).
    /// </summary>
    /// <param name="tenantId">The caller's own ambient tenant id.</param>
    /// <param name="userId">The caller's own id, from the validated "sub" claim.</param>
    /// <param name="ct">Propagates cancellation.</param>
    /// <returns>The distinct codes, ordered; empty when the user holds no persona in the tenant.</returns>
    Task<IReadOnlyList<string>> GetPermissionCodesAsync(Guid tenantId, Guid userId, CancellationToken ct);
}
