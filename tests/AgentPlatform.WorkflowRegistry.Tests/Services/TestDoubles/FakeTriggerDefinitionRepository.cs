// File: FakeTriggerDefinitionRepository.cs
// An in-memory ITriggerDefinitionRepository double for TriggerSchedulerServiceTests - no
// database, exercising only TriggerSchedulerService's own orchestration logic.

using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Tests.Services.TestDoubles;

/// <summary>In-memory <see cref="ITriggerDefinitionRepository"/> test double.</summary>
public sealed class FakeTriggerDefinitionRepository : ITriggerDefinitionRepository
{
    /// <summary>Every trigger definition seeded into this fake so far.</summary>
    private readonly List<TriggerDefinition> _definitions = new();

    /// <summary>Seeds one trigger definition into this fake repository.</summary>
    public void Add(TriggerDefinition definition) => _definitions.Add(definition);

    /// <inheritdoc />
    public Task<IReadOnlyList<TriggerDefinition>> GetEnabledTriggersByTypeAsync(string triggerType, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<TriggerDefinition>>(
            _definitions.Where(d => d.TriggerType == triggerType && d.IsEnabled).ToList());

    /// <inheritdoc />
    public Task<TriggerDefinition?> GetByIdAsync(TriggerId triggerId, CancellationToken cancellationToken = default) =>
        Task.FromResult(_definitions.SingleOrDefault(d => d.TriggerId.Value == triggerId.Value));
}
