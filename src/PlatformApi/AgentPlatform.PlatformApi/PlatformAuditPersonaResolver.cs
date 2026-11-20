// File: PlatformAuditPersonaResolver.cs
// The Platform API's IAuditPersonaResolver (build-platform-audit): the persona NAMES a user holds in a tenant at the time of an audited action, for the
// PersonaAtTime column, read through the identity component's own IPersonaAssignmentService (database personas are the only authorization authority).
// Names only, never an email or display name (threat note T9). Resolved from the request's scope, so the scoped identity services are used as they are
// on every other route.

using AgentPlatform.Audit.Application;
using AgentPlatform.IdentityAccess.Application.Interfaces;

namespace AgentPlatform.PlatformApi;

/// <summary>Resolves a user's persona names for the audit record.</summary>
public sealed class PlatformAuditPersonaResolver : IAuditPersonaResolver
{
    private readonly IPersonaAssignmentService _personas;

    /// <summary>Creates the resolver.</summary>
    /// <param name="personas">The persona assignment service of the request's scope.</param>
    public PlatformAuditPersonaResolver(IPersonaAssignmentService personas)
    {
        _personas = personas;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: list the user's assigned personas in the tenant; join their names in ordinal order with commas; null when the user holds none.</remarks>
    public async Task<string?> ResolveAsync(Guid tenantId, Guid userId, CancellationToken cancellationToken)
    {
        var assigned = await _personas.ListAssignedAsync(tenantId, userId).ConfigureAwait(false);
        var names = assigned.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
        return names.Count == 0 ? null : string.Join(",", names);
    }
}
