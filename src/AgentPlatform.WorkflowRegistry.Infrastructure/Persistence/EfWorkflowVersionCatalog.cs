// File: EfWorkflowVersionCatalog.cs
// EF Core implementation of IWorkflowVersionCatalog. Every method resolves the workflow through the
// tenant-filtered WorkflowDefinitions DbSet FIRST (see WorkflowRegistryDbContext.cs's header: the
// child tables carry no TenantId, so tenant isolation depends on this order), then reads children
// by WorkflowId. A miss throws the same exception whether the workflow is absent or belongs to
// another tenant, so ids cannot be probed across tenants.

using Microsoft.EntityFrameworkCore;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Mapping;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IWorkflowVersionCatalog"/>.</summary>
public sealed class EfWorkflowVersionCatalog : IWorkflowVersionCatalog
{
    /// <summary>How many promotion-history rows the overview returns - enough for an audit glance
    /// without turning a panel read into an unbounded query.</summary>
    private const int HistoryLimit = 50;

    /// <summary>The closed set of environments, in promotion order, so the UI always gets a row per environment.</summary>
    private static readonly string[] EnvironmentOrder = { "Dev", "Staging", "Prod" };

    private readonly WorkflowRegistryDbContext _db;
    private readonly IWorkflowDefinitionStore _store;
    private readonly IPromotionPolicyProvider _policyProvider;
    private readonly ITenantContextAccessor _tenantContextAccessor;
    private readonly IAgentPinResolver _pinResolver;

    /// <summary>Creates the catalog.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    /// <param name="store">Used by restore so the same server-side validation and hashing apply.</param>
    /// <param name="policyProvider">Reads the tenant's maker-checker policy for the overview.</param>
    /// <param name="tenantContextAccessor">Resolves the current tenant for the policy read.</param>
    /// <param name="pinResolver">Resolves pinned agent versions for the promotion check, through the Agent Catalog's read contracts.</param>
    public EfWorkflowVersionCatalog(
        WorkflowRegistryDbContext db,
        IWorkflowDefinitionStore store,
        IPromotionPolicyProvider policyProvider,
        ITenantContextAccessor tenantContextAccessor,
        IAgentPinResolver pinResolver)
    {
        _pinResolver = pinResolver;
        _db = db;
        _store = store;
        _policyProvider = policyProvider;
        _tenantContextAccessor = tenantContextAccessor;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<WorkflowVersionSummary>> ListVersionsAsync(WorkflowId workflowId)
    {
        await EnsureWorkflowVisibleAsync(workflowId).ConfigureAwait(false);

        var rows = await _db.WorkflowVersions.AsNoTracking()
            .Where(v => v.WorkflowId == workflowId.Value)
            .OrderByDescending(v => v.VersionNumber)
            .Select(v => new { v.WorkflowVersionId, v.VersionNumber, v.Status, v.AuthorId, v.CreatedAt })
            .ToListAsync()
            .ConfigureAwait(false);

        var pointers = await _db.WorkflowPromotions.AsNoTracking()
            .Where(p => p.WorkflowId == workflowId.Value)
            .ToListAsync()
            .ConfigureAwait(false);

        var names = await ResolveDisplayNamesAsync(rows.Select(r => r.AuthorId)).ConfigureAwait(false);

        return rows.Select((r, index) => new WorkflowVersionSummary(
                r.WorkflowVersionId,
                r.VersionNumber,
                r.Status,
                r.AuthorId,
                names.GetValueOrDefault(r.AuthorId),
                r.CreatedAt,
                pointers.Where(p => p.PromotedVersionId == r.WorkflowVersionId)
                    .Select(p => p.Environment)
                    .OrderBy(e => Array.IndexOf(EnvironmentOrder, e))
                    .ToList(),
                IsHead: index == 0))
            .ToList();
    }

    /// <inheritdoc />
    public async Task<WorkflowVersionDetail> GetVersionAsync(WorkflowId workflowId, WorkflowVersionId versionId)
    {
        await EnsureWorkflowVisibleAsync(workflowId).ConfigureAwait(false);

        // Filtering by BOTH ids is what stops a caller reading a version of workflow B through
        // workflow A's URL (or another tenant's version by guessing its id).
        var record = await _db.WorkflowVersions.AsNoTracking()
            .SingleOrDefaultAsync(v => v.WorkflowId == workflowId.Value && v.WorkflowVersionId == versionId.Value)
            .ConfigureAwait(false);
        if (record is null)
        {
            throw new WorkflowVersionNotFoundException(versionId);
        }

        return await ToDetailAsync(workflowId, record).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<WorkflowVersionDetail?> GetHeadAsync(WorkflowId workflowId)
    {
        await EnsureWorkflowVisibleAsync(workflowId).ConfigureAwait(false);

        var record = await _db.WorkflowVersions.AsNoTracking()
            .Where(v => v.WorkflowId == workflowId.Value)
            .OrderByDescending(v => v.VersionNumber)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        return record is null ? null : await ToDetailAsync(workflowId, record).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load the source version (must belong to this workflow, which is tenant-checked).
    /// 2. Parse its graph and hand it to SaveDraftAsync with no base token - restore is an
    ///    explicit "make this the newest" action, so it is not a stale-editor overwrite.
    /// 3. Return the resulting head. The source row is never touched.
    /// </remarks>
    public async Task<WorkflowVersionDetail> RestoreVersionAsync(WorkflowId workflowId, WorkflowVersionId versionId, UserId author)
    {
        var source = await GetVersionAsync(workflowId, versionId).ConfigureAwait(false);
        var newVersionId = await _store.SaveDraftAsync(workflowId, source.Graph, author).ConfigureAwait(false);
        return await GetVersionAsync(workflowId, newVersionId).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<PromotionOverview> GetPromotionOverviewAsync(WorkflowId workflowId)
    {
        await EnsureWorkflowVisibleAsync(workflowId).ConfigureAwait(false);

        var versions = await _db.WorkflowVersions.AsNoTracking()
            .Where(v => v.WorkflowId == workflowId.Value)
            .Select(v => new { v.WorkflowVersionId, v.VersionNumber })
            .ToListAsync()
            .ConfigureAwait(false);
        var numberById = versions.ToDictionary(v => v.WorkflowVersionId, v => v.VersionNumber);

        var pointers = await _db.WorkflowPromotions.AsNoTracking()
            .Where(p => p.WorkflowId == workflowId.Value)
            .ToListAsync()
            .ConfigureAwait(false);

        var environments = new List<EnvironmentPromotionState>();
        foreach (var env in EnvironmentOrder)
        {
            var pointer = pointers.SingleOrDefault(p => p.Environment == env);
            var requiresSeparateApprover = await _policyProvider.IsMakerCheckerRequiredAsync(_tenantContextAccessor.Current.Value, env).ConfigureAwait(false);
            environments.Add(pointer is null
                ? new EnvironmentPromotionState(env, null, null, null, requiresSeparateApprover)
                : new EnvironmentPromotionState(env, pointer.PromotedVersionId, numberById.GetValueOrDefault(pointer.PromotedVersionId), pointer.PromotedAt, requiresSeparateApprover));
        }

        var historyRows = await _db.PromotionHistory.AsNoTracking()
            .Where(h => h.WorkflowId == workflowId.Value)
            .OrderByDescending(h => h.PerformedAt)
            .Take(HistoryLimit)
            .ToListAsync()
            .ConfigureAwait(false);
        var names = await ResolveDisplayNamesAsync(historyRows.Select(h => h.PerformedBy)).ConfigureAwait(false);

        var history = historyRows.Select(h => new PromotionHistoryItem(
                h.Action,
                h.Environment,
                h.FromVersionId is { } from ? numberById.GetValueOrDefault(from) : null,
                numberById.GetValueOrDefault(h.ToVersionId),
                h.PerformedBy,
                names.GetValueOrDefault(h.PerformedBy),
                h.PerformedAt))
            .ToList();

        return new PromotionOverview(environments, history);
    }

    /// <inheritdoc />
    public async Task<PromotionCheck> GetPromotionCheckAsync(WorkflowId workflowId, WorkflowVersionId versionId)
    {
        var detail = await GetVersionAsync(workflowId, versionId).ConfigureAwait(false);
        return await PromotionReadiness.CheckAsync(_db, detail.Graph, _tenantContextAccessor.Current.Value, _pinResolver, workflowId.Value).ConfigureAwait(false);
    }

    /// <summary>Throws <see cref="WorkflowNotFoundException"/> unless the workflow is visible to the current tenant.</summary>
    private async Task EnsureWorkflowVisibleAsync(WorkflowId workflowId)
    {
        var exists = await _db.ActiveWorkflowDefinitions.AnyAsync(d => d.WorkflowId == workflowId.Value).ConfigureAwait(false);
        if (!exists)
        {
            throw new WorkflowNotFoundException(workflowId);
        }
    }

    /// <summary>Builds a detail (summary + parsed graph) for one already-tenant-checked version row.</summary>
    private async Task<WorkflowVersionDetail> ToDetailAsync(WorkflowId workflowId, WorkflowVersionRecord record)
    {
        var headNumber = await _db.WorkflowVersions.AsNoTracking()
            .Where(v => v.WorkflowId == workflowId.Value)
            .MaxAsync(v => v.VersionNumber)
            .ConfigureAwait(false);
        var environments = await _db.WorkflowPromotions.AsNoTracking()
            .Where(p => p.WorkflowId == workflowId.Value && p.PromotedVersionId == record.WorkflowVersionId)
            .Select(p => p.Environment)
            .ToListAsync()
            .ConfigureAwait(false);
        var names = await ResolveDisplayNamesAsync(new[] { record.AuthorId }).ConfigureAwait(false);

        var summary = new WorkflowVersionSummary(
            record.WorkflowVersionId,
            record.VersionNumber,
            record.Status,
            record.AuthorId,
            names.GetValueOrDefault(record.AuthorId),
            record.CreatedAt,
            environments.OrderBy(e => Array.IndexOf(EnvironmentOrder, e)).ToList(),
            IsHead: record.VersionNumber == headNumber);

        return new WorkflowVersionDetail(summary, GraphDocumentJsonMapper.FromJson(record.GraphDocument));
    }

    /// <summary>Looks up display names for a set of user ids; unresolved ids are simply absent from the result.</summary>
    private async Task<Dictionary<Guid, string>> ResolveDisplayNamesAsync(IEnumerable<Guid> userIds)
    {
        var ids = userIds.Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        return await _db.UserDisplayNames.AsNoTracking()
            .Where(u => ids.Contains(u.UserId))
            .ToDictionaryAsync(u => u.UserId, u => u.DisplayName)
            .ConfigureAwait(false);
    }
}
