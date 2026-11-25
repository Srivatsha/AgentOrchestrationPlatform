// File: EfTriggerDefinitionRepository.cs
// EF Core-backed ITriggerDefinitionRepository. Deliberately queries registry.Triggers without
// any tenant scoping - see ITriggerDefinitionRepository.cs's file header: this table carries no
// TenantId column, and the background scheduler polling it has no ambient request/tenant context
// to filter by in the first place. No IgnoreQueryFilters() marker is needed here because
// TriggerRecord does not implement IHasTenant at all (ApplyTenantFilters never touches it), so
// there is no filter being bypassed - this is a plain, honest cross-tenant read of a table that
// was never tenant-filtered to begin with.

using Microsoft.EntityFrameworkCore;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="ITriggerDefinitionRepository"/>.</summary>
public sealed class EfTriggerDefinitionRepository : ITriggerDefinitionRepository
{
    private readonly WorkflowRegistryDbContext _db;

    /// <summary>Creates the repository.</summary>
    /// <param name="db">The EF Core context <c>registry.Triggers</c> is read through.</param>
    public EfTriggerDefinitionRepository(WorkflowRegistryDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TriggerDefinition>> GetEnabledTriggersByTypeAsync(string triggerType, CancellationToken cancellationToken = default)
    {
        var records = await _db.Triggers
            .Where(t => t.TriggerType == triggerType && t.IsEnabled && t.DeletedAt == null)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return records.Select(ToDomain).ToList();
    }

    /// <inheritdoc />
    public async Task<TriggerDefinition?> GetByIdAsync(TriggerId triggerId, CancellationToken cancellationToken = default)
    {
        var record = await _db.Triggers
            .SingleOrDefaultAsync(t => t.TriggerId == triggerId.Value, cancellationToken)
            .ConfigureAwait(false);

        return record is null ? null : ToDomain(record);
    }

    /// <summary>Maps one EF-mapped <see cref="Records.TriggerRecord"/> to its Domain <see cref="TriggerDefinition"/>.</summary>
    private static TriggerDefinition ToDomain(Records.TriggerRecord record) => new(
        new TriggerId(record.TriggerId),
        new WorkflowId(record.WorkflowId),
        record.TriggerType,
        record.ConfigJson,
        record.IsEnabled);
}
