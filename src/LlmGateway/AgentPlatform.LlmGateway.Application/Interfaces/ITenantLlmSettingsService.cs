// File: ITenantLlmSettingsService.cs
// The admin port for the tenant's LLM settings, used by the Web API Gateway. Changing the switch also
// clears this process's cached keys for the tenant so the new rule applies at once.

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>Reads and changes a tenant's LLM settings.</summary>
public interface ITenantLlmSettingsService
{
    /// <summary>Reads the "require project keys" switch.</summary>
    /// <param name="tenantId">The tenant (from the validated token).</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The current value.</returns>
    Task<bool> GetRequireProjectKeysAsync(Guid tenantId, CancellationToken ct);

    /// <summary>Changes the switch.</summary>
    /// <param name="tenantId">The tenant (from the validated token).</param>
    /// <param name="requireProjectKeys">The new value.</param>
    /// <param name="actorUserId">The authenticated user.</param>
    /// <param name="ct">Cancellation.</param>
    Task SetRequireProjectKeysAsync(Guid tenantId, bool requireProjectKeys, Guid actorUserId, CancellationToken ct);
}
