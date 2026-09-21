// File: ITriggerDefinitionRepository.cs
// Read access to registry.Triggers for the scheduler and the webhook endpoint. Deliberately not
// tenant-scoped: registry.Triggers carries no TenantId column of its own (tenancy is encoded
// transitively through WorkflowId -> WorkflowDefinitions.TenantId), and the background scheduler
// has no ambient tenant to filter by in the first place (see
// Infrastructure/Persistence/EfTriggerDefinitionRepository.cs's file header for the full
// reasoning) - it must legitimately see every tenant's enabled triggers to poll them all.

using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Read access to persisted trigger definitions.</summary>
public interface ITriggerDefinitionRepository
{
    /// <summary>Loads every enabled trigger of the given type, across every tenant.</summary>
    /// <param name="triggerType">The <c>TriggerType</c> discriminator to filter by (e.g. <c>"Cron"</c>).</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns>Every enabled <see cref="TriggerDefinition"/> of the given type.</returns>
    Task<IReadOnlyList<TriggerDefinition>> GetEnabledTriggersByTypeAsync(string triggerType, CancellationToken cancellationToken = default);

    /// <summary>Loads a single trigger definition by id, regardless of tenant or enabled state.</summary>
    /// <param name="triggerId">The trigger to look up.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns>The matching <see cref="TriggerDefinition"/>, or <c>null</c> if none exists.</returns>
    Task<TriggerDefinition?> GetByIdAsync(TriggerId triggerId, CancellationToken cancellationToken = default);
}
