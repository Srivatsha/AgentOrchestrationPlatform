// File: EfWorkflowLayoutStore.cs
// EF Core implementation of IWorkflowLayoutStore over studio.WorkflowLayouts. Reads are tenant
// filtered by ApplyTenantFilters. Writes additionally verify the target workflow belongs to the
// caller's tenant, because the table's FK only proves the workflow EXISTS - without the explicit
// check, tenant A could create a layout row (under A's TenantId) pointing at tenant B's workflow id.

using System.Text.Json;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IWorkflowLayoutStore"/>.</summary>
public sealed class EfWorkflowLayoutStore : IWorkflowLayoutStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true };

    private readonly WebApiGatewayDbContext _dbContext;
    private readonly ILogger<EfWorkflowLayoutStore> _logger;

    /// <summary>Creates the store.</summary>
    /// <param name="dbContext">The scoped EF Core context.</param>
    /// <param name="logger">Logger (NLog is the host's provider).</param>
    public EfWorkflowLayoutStore(WebApiGatewayDbContext dbContext, ILogger<EfWorkflowLayoutStore> logger)
    {
        _dbContext = dbContext;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<WorkflowLayoutDto?> GetAsync(Guid workflowId, Guid tenantId, CancellationToken ct)
    {
        var tenant = new TenantId(tenantId);
        var record = await _dbContext.WorkflowLayouts
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.WorkflowId == workflowId && l.TenantId == tenant, ct)
            .ConfigureAwait(false);

        return record is null ? null : ToDto(record);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps: 1) validate direction; 2) confirm the workflow exists for this tenant (raw query over
    /// registry.WorkflowDefinitions, which this context does not map); 3) upsert the single row.
    /// </remarks>
    public async Task<WorkflowLayoutDto> PutAsync(
        Guid workflowId, Guid tenantId, Guid userId, IReadOnlyDictionary<string, NodeLayoutPosition> positions, string direction, CancellationToken ct)
    {
        if (direction is not ("horizontal" or "vertical"))
        {
            throw new ArgumentException($"Unknown layout direction '{direction}'.", nameof(direction));
        }

        var owned = await _dbContext.Database
            .SqlQuery<Guid>($"SELECT WorkflowId AS Value FROM registry.WorkflowDefinitions WHERE WorkflowId = {workflowId} AND TenantId = {tenantId} AND DeletedAt IS NULL")
            .ToListAsync(ct)
            .ConfigureAwait(false);
        if (owned.Count == 0)
        {
            throw new WorkflowLayoutWorkflowNotFoundException(workflowId);
        }

        var tenant = new TenantId(tenantId);
        var json = JsonSerializer.Serialize(positions, JsonOptions);

        var record = await _dbContext.WorkflowLayouts
            .FirstOrDefaultAsync(l => l.WorkflowId == workflowId && l.TenantId == tenant, ct)
            .ConfigureAwait(false);

        if (record is null)
        {
            record = new WorkflowLayoutRecord { WorkflowId = workflowId, TenantId = tenant };
            _dbContext.WorkflowLayouts.Add(record);
        }

        record.LayoutJson = json;
        record.Direction = direction;
        record.UpdatedAt = DateTime.UtcNow;
        record.UpdatedBy = userId;

        await _dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
        _logger.LogDebug("Saved layout for workflow {WorkflowId}: {NodeCount} node positions, direction {Direction}.", workflowId, positions.Count, direction);

        return ToDto(record);
    }

    /// <summary>Deserializes the stored JSON; a corrupt blob degrades to "no positions" (logged) rather than failing the whole canvas load.</summary>
    private WorkflowLayoutDto ToDto(WorkflowLayoutRecord record)
    {
        IReadOnlyDictionary<string, NodeLayoutPosition> positions;
        try
        {
            positions = JsonSerializer.Deserialize<Dictionary<string, NodeLayoutPosition>>(record.LayoutJson, JsonOptions)
                ?? new Dictionary<string, NodeLayoutPosition>();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "Layout JSON for workflow {WorkflowId} is unreadable; returning an empty layout.", record.WorkflowId);
            positions = new Dictionary<string, NodeLayoutPosition>();
        }

        return new WorkflowLayoutDto(record.WorkflowId, positions, record.Direction, record.UpdatedAt);
    }
}
