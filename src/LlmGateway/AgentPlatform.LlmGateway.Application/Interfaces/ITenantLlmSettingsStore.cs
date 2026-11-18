// File: ITenantLlmSettingsStore.cs
// Persistence port for llm.TenantSettings (currently one switch: RequireProjectKeys). Implemented in
// Infrastructure; used by the key resolver and by the settings admin service.

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Reads and writes a tenant's LLM settings.</summary>
public interface ITenantLlmSettingsStore
{
    /// <summary>Reads the "require project keys" switch (default false when no row exists).</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>True when a project without its own key must be refused.</returns>
    Task<bool> GetRequireProjectKeysAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Sets the switch.</summary>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="requireProjectKeys">The new value.</param>
    /// <param name="actorUserId">The user making the change.</param>
    /// <param name="ct">Cancellation.</param>
    Task SetRequireProjectKeysAsync(Guid tenantId, bool requireProjectKeys, Guid actorUserId, CancellationToken ct);
}
