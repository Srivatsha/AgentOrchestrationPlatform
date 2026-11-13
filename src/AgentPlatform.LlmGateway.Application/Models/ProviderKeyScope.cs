// File: ProviderKeyScope.cs
// Names whose key a call is about: a tenant's default (ProjectId null) or one project's own key. Both
// ids come from the validated platform context, never from a client-supplied value.

namespace AgentPlatform.LlmGateway.Application.Models;

/// <summary>A key scope: tenant default when <paramref name="ProjectId"/> is null, otherwise that project.</summary>
/// <param name="TenantId">The owning tenant.</param>
/// <param name="ProjectId">The project, or null for the tenant default.</param>
public sealed record ProviderKeyScope(Guid TenantId, Guid? ProjectId);
