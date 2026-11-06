// File: EfWorkflowAuditReader.cs
// Builds the per-workflow activity feed from three existing, already-authoritative tables (see
// IWorkflowAuditReader for the list of what is NOT captured). Plain parameterised SQL against tables this
// context does not map; every query is anchored on the workflow's TenantId, and the workflow is verified
// visible first so another tenant's workflow id yields "not found" rather than an empty list.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence;

/// <summary>Read-only <see cref="IWorkflowAuditReader"/> over registry.* tables.</summary>
public sealed class EfWorkflowAuditReader : IWorkflowAuditReader
{
    private const int PerSourceCap = 200;

    private readonly WebApiGatewayDbContext _dbContext;

    private sealed class CreatedRow { public Guid ActorId { get; set; } public string ActorName { get; set; } = ""; public DateTime At { get; set; } public string Name { get; set; } = ""; }
    private sealed class VersionRow { public Guid ActorId { get; set; } public string ActorName { get; set; } = ""; public DateTime At { get; set; } public int VersionNumber { get; set; } }
    private sealed class PromotionRow
    {
        public Guid ActorId { get; set; } public string ActorName { get; set; } = ""; public DateTime At { get; set; }
        public string Action { get; set; } = ""; public string Environment { get; set; } = "";
        public int ToVersion { get; set; } public int? FromVersion { get; set; }
    }

    /// <summary>Creates the reader.</summary>
    /// <param name="dbContext">The scoped EF Core context.</param>
    public EfWorkflowAuditReader(WebApiGatewayDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkflowAuditEventDto>> ListAsync(Guid workflowId, Guid tenantId, CancellationToken ct)
    {
        var created = await _dbContext.Database.SqlQuery<CreatedRow>(
            $@"SELECT d.CreatedBy AS ActorId, u.DisplayName AS ActorName, d.CreatedAt AS At, d.Name AS Name
               FROM registry.WorkflowDefinitions d JOIN tenancy.Users u ON u.UserId = d.CreatedBy
               WHERE d.WorkflowId = {workflowId} AND d.TenantId = {tenantId} AND d.DeletedAt IS NULL").ToListAsync(ct).ConfigureAwait(false);
        if (created.Count == 0)
        {
            throw new StudioWorkflowNotFoundException(workflowId);
        }

        var versions = await _dbContext.Database.SqlQuery<VersionRow>(
            $@"SELECT TOP ({PerSourceCap}) v.AuthorId AS ActorId, u.DisplayName AS ActorName, v.CreatedAt AS At, v.VersionNumber AS VersionNumber
               FROM registry.WorkflowVersions v
               JOIN registry.WorkflowDefinitions d ON d.WorkflowId = v.WorkflowId
               JOIN tenancy.Users u ON u.UserId = v.AuthorId
               WHERE v.WorkflowId = {workflowId} AND d.TenantId = {tenantId} ORDER BY v.CreatedAt DESC").ToListAsync(ct).ConfigureAwait(false);

        var promotions = await _dbContext.Database.SqlQuery<PromotionRow>(
            $@"SELECT TOP ({PerSourceCap}) p.PerformedBy AS ActorId, u.DisplayName AS ActorName, p.PerformedAt AS At, p.Action AS Action,
                      p.Environment AS Environment, tv.VersionNumber AS ToVersion, fv.VersionNumber AS FromVersion
               FROM registry.PromotionHistory p
               JOIN registry.WorkflowDefinitions d ON d.WorkflowId = p.WorkflowId
               JOIN tenancy.Users u ON u.UserId = p.PerformedBy
               JOIN registry.WorkflowVersions tv ON tv.WorkflowVersionId = p.ToVersionId
               LEFT JOIN registry.WorkflowVersions fv ON fv.WorkflowVersionId = p.FromVersionId
               WHERE p.WorkflowId = {workflowId} AND d.TenantId = {tenantId} ORDER BY p.PerformedAt DESC").ToListAsync(ct).ConfigureAwait(false);

        var events = new List<WorkflowAuditEventDto>();
        var c = created[0];
        events.Add(new("WorkflowCreated", c.At, c.ActorId, c.ActorName, $"Created the workflow \"{c.Name}\"", null, null));
        events.AddRange(versions.Select(v => new WorkflowAuditEventDto("VersionSaved", v.At, v.ActorId, v.ActorName, $"Saved version {v.VersionNumber}", v.VersionNumber, null)));
        events.AddRange(promotions.Select(p =>
        {
            var rollback = string.Equals(p.Action, "Rollback", StringComparison.OrdinalIgnoreCase);
            var from = p.FromVersion is { } f ? $" (from v{f})" : "";
            return new WorkflowAuditEventDto(rollback ? "RolledBack" : "Promoted", p.At, p.ActorId, p.ActorName,
                rollback ? $"Rolled {p.Environment} back to version {p.ToVersion}{from}" : $"Promoted version {p.ToVersion} to {p.Environment}{from}",
                p.ToVersion, p.Environment);
        }));
        return events.OrderByDescending(e => e.At).ToList();
    }
}
