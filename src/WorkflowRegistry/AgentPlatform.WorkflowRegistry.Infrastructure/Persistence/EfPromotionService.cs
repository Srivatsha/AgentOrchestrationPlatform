// File: EfPromotionService.cs
// The concrete implementation of IPromotionService. Every state change (the WorkflowPromotions
// pointer update/insert and the PromotionHistory insert) happens inside one explicit database
// transaction - the "atomic transactions" discipline this component's specialist role requires:
// a promotion is all-or-nothing, never a pointer update that could commit without its audit
// entry or vice versa. The domain event is published only after that transaction commits, per
// the "never hold a DB transaction open across an external call" rule - IDomainEventPublisher's
// current implementation is in-process today, but the ordering is correct even once it isn't.

using Microsoft.EntityFrameworkCore;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Mapping;
using AgentPlatform.WorkflowRegistry.Application.Services;
using AgentPlatform.WorkflowRegistry.Domain.Enums;
using AgentPlatform.WorkflowRegistry.Domain.Events;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IPromotionService"/>.</summary>
public sealed class EfPromotionService : IPromotionService
{
    private readonly WorkflowRegistryDbContext _db;
    private readonly IPromotionPolicyProvider _policyProvider;
    private readonly ITenantContextAccessor _tenantContextAccessor;

    /// <summary>Resolves pinned agent versions for the promotion gate.</summary>
    private readonly IAgentPinResolver _pinResolver;
    private readonly IDomainEventPublisher _eventPublisher;
    private readonly TimeProvider _timeProvider;
    private readonly AgentPlatform.AgentCatalog.Domain.Rules.SelfApprovalNote? _selfApproval;

    /// <summary>Creates the service.</summary>
    /// <param name="db">The tenant-scoped EF Core context.</param>
    /// <param name="policyProvider">Reads the current tenant's maker-checker policy.</param>
    /// <param name="tenantContextAccessor">Resolves the current tenant for the policy check.</param>
    /// <param name="eventPublisher">Publishes <see cref="WorkflowPromotedEvent"/> after a commit.</param>
    /// <param name="timeProvider">Source of the current time, injectable for deterministic tests.</param>
    /// <param name="pinResolver">Resolves pinned agent versions through the Agent Catalog's read contracts.</param>
    /// <param name="selfApproval">build-simple-approvals: the per-request note a self-promotion marks, so the host can put "selfApproved" on the audit record. Null marks nothing.</param>
    public EfPromotionService(
        WorkflowRegistryDbContext db,
        IPromotionPolicyProvider policyProvider,
        ITenantContextAccessor tenantContextAccessor,
        IDomainEventPublisher eventPublisher,
        TimeProvider timeProvider,
        IAgentPinResolver pinResolver,
        AgentPlatform.AgentCatalog.Domain.Rules.SelfApprovalNote? selfApproval = null)
    {
        _selfApproval = selfApproval;
        _pinResolver = pinResolver;
        _db = db;
        _policyProvider = policyProvider;
        _tenantContextAccessor = tenantContextAccessor;
        _eventPublisher = eventPublisher;
        _timeProvider = timeProvider;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load the version being promoted; a miss (including a cross-tenant guess) throws
    ///    WorkflowVersionNotFoundException.
    /// 2. Confirm the version's owning workflow is visible to the current tenant (the same
    ///    tenant-scoped WorkflowDefinitions lookup every other method uses).
    /// 3. Enforce maker-checker: if the current tenant's policy requires it and approver ==
    ///    author, throw MakerCheckerViolationException before any write happens.
    /// 4. Inside one transaction: read the current WorkflowPromotions row for (workflow,
    ///    environment) if any (its PromotedVersionId becomes FromVersionId); upsert the pointer
    ///    to the new version; insert an immutable PromotionHistory row; mark the promoted
    ///    version's Status = Promoted (this is a Status-only change, never a GraphDocument
    ///    change, so it does not trip the immutability guard - EnsureGraphDocumentMutationAllowed
    ///    is Domain's guard for GraphDocument specifically, and Status transitions on an already-
    ///    Draft-or-Promoted row are exactly what promotion/rollback are for).
    /// 5. Commit, then publish WorkflowPromotedEvent outside the transaction.
    /// </remarks>
    public async Task PromoteAsync(WorkflowVersionId versionId, EnvironmentName environment, UserId approver)
    {
        var version = await _db.WorkflowVersions
            .SingleOrDefaultAsync(v => v.WorkflowVersionId == versionId.Value)
            .ConfigureAwait(false);
        if (version is null)
        {
            throw new WorkflowVersionNotFoundException(versionId);
        }

        var workflowId = new WorkflowId(version.WorkflowId);
        var ownerVisible = await _db.ActiveWorkflowDefinitions.AnyAsync(d => d.WorkflowId == workflowId.Value).ConfigureAwait(false);
        if (!ownerVisible)
        {
            throw new WorkflowVersionNotFoundException(versionId);
        }

        await EnsureMakerCheckerAsync(new UserId(version.AuthorId), approver, environment).ConfigureAwait(false);

        // Autosave stores incomplete graphs on purpose, so being saved says nothing about being fit
        // to run. Rollback skips this: it must always be able to return to what was running.
        var readiness = await PromotionReadiness.CheckAsync(_db, GraphDocumentJsonMapper.FromJson(version.GraphDocument), _tenantContextAccessor.Current.Value, _pinResolver, version.WorkflowId).ConfigureAwait(false);
        if (readiness.Issues.Count > 0)
        {
            throw new WorkflowVersionNotPromotableException(readiness.Issues);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await using var transaction = await _db.Database.BeginTransactionAsync().ConfigureAwait(false);

        var existingPromotion = await _db.WorkflowPromotions
            .SingleOrDefaultAsync(p => p.WorkflowId == workflowId.Value && p.Environment == environment.Value)
            .ConfigureAwait(false);
        var fromVersionId = existingPromotion?.PromotedVersionId;

        if (existingPromotion is null)
        {
            _db.WorkflowPromotions.Add(new WorkflowPromotionRecord
            {
                WorkflowId = workflowId.Value,
                Environment = environment.Value,
                PromotedVersionId = versionId.Value,
                PromotedAt = now
            });
        }
        else
        {
            existingPromotion.PromotedVersionId = versionId.Value;
            existingPromotion.PromotedAt = now;
        }

        _db.PromotionHistory.Add(new PromotionHistoryRecord
        {
            PromotionHistoryId = Guid.NewGuid(),
            WorkflowId = workflowId.Value,
            Environment = environment.Value,
            FromVersionId = fromVersionId,
            ToVersionId = versionId.Value,
            PerformedBy = approver.Value,
            Action = PromotionAction.Promote.ToCode(),
            PerformedAt = now
        });

        version.Status = WorkflowVersionStatus.Promoted.ToCode();
        await DeclareCredentialScopesAsync(version).ConfigureAwait(false);

        await _db.SaveChangesAsync().ConfigureAwait(false);
        await transaction.CommitAsync().ConfigureAwait(false);

        await _eventPublisher.PublishAsync(new WorkflowPromotedEvent(workflowId, environment, versionId, now)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Load the current WorkflowPromotions row for (workflow, environment); a miss throws
    ///    NoRollbackTargetException - there is nothing currently promoted to roll back from.
    /// 2. Find the most recent PromotionHistory entry for this (workflow, environment) pair,
    ///    ordered by PerformedAt descending, and read its FromVersionId - this is "the version
    ///    that was promoted immediately before the current one." A null FromVersionId (the
    ///    current promotion was the very first one ever made) also throws NoRollbackTargetException.
    /// 3. Enforce the same maker-checker policy against the rollback target version's author.
    /// 4. Inside one transaction: update the WorkflowPromotions pointer back to the prior version,
    ///    insert an immutable PromotionHistory row (Action = Rollback), and re-mark the prior
    ///    version's Status = Promoted (it may have been left Promoted already, or Archived by a
    ///    later chunk's cleanup job - this call is idempotent either way since it only sets, never
    ///    toggles).
    /// 5. Commit, then publish WorkflowPromotedEvent outside the transaction (a rollback is, from
    ///    a Runner-cache-invalidation point of view, just a promotion to a different version).
    /// </remarks>
    public async Task RollbackAsync(WorkflowId workflowId, EnvironmentName environment, UserId approver)
    {
        // The promotion tables carry no tenant column, so the tenant-filtered definition is the only
        // ownership check available (see WorkflowRegistryDbContext's header). Reported the same as
        // "nothing to roll back" so another tenant's caller cannot tell whether the workflow exists.
        var ownerVisible = await _db.ActiveWorkflowDefinitions.AnyAsync(d => d.WorkflowId == workflowId.Value).ConfigureAwait(false);
        if (!ownerVisible)
        {
            throw new NoRollbackTargetException(workflowId, environment);
        }

        var currentPromotion = await _db.WorkflowPromotions
            .SingleOrDefaultAsync(p => p.WorkflowId == workflowId.Value && p.Environment == environment.Value)
            .ConfigureAwait(false);
        if (currentPromotion is null)
        {
            throw new NoRollbackTargetException(workflowId, environment);
        }

        var mostRecentHistory = await _db.PromotionHistory
            .Where(h => h.WorkflowId == workflowId.Value && h.Environment == environment.Value)
            .OrderByDescending(h => h.PerformedAt)
            .FirstOrDefaultAsync()
            .ConfigureAwait(false);

        var rollbackTargetVersionId = mostRecentHistory?.FromVersionId;
        if (rollbackTargetVersionId is null)
        {
            throw new NoRollbackTargetException(workflowId, environment);
        }

        var targetVersion = await _db.WorkflowVersions
            .SingleAsync(v => v.WorkflowVersionId == rollbackTargetVersionId.Value)
            .ConfigureAwait(false);

        await EnsureMakerCheckerAsync(new UserId(targetVersion.AuthorId), approver, environment).ConfigureAwait(false);

        var now = _timeProvider.GetUtcNow().UtcDateTime;

        await using var transaction = await _db.Database.BeginTransactionAsync().ConfigureAwait(false);

        var fromVersionId = currentPromotion.PromotedVersionId;
        currentPromotion.PromotedVersionId = targetVersion.WorkflowVersionId;
        currentPromotion.PromotedAt = now;

        _db.PromotionHistory.Add(new PromotionHistoryRecord
        {
            PromotionHistoryId = Guid.NewGuid(),
            WorkflowId = workflowId.Value,
            Environment = environment.Value,
            FromVersionId = fromVersionId,
            ToVersionId = targetVersion.WorkflowVersionId,
            PerformedBy = approver.Value,
            Action = PromotionAction.Rollback.ToCode(),
            PerformedAt = now
        });

        targetVersion.Status = WorkflowVersionStatus.Promoted.ToCode();
        // A version promoted before scopes were derived has none, and rollback makes it live again.
        await DeclareCredentialScopesAsync(targetVersion).ConfigureAwait(false);

        await _db.SaveChangesAsync().ConfigureAwait(false);
        await transaction.CommitAsync().ConfigureAwait(false);

        await _eventPublisher.PublishAsync(new WorkflowPromotedEvent(
            workflowId, environment, new WorkflowVersionId(targetVersion.WorkflowVersionId), now)).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds any credential scope this version's nodes use that isn't declared yet, as part of the
    /// caller's transaction. Promotion is the right moment: only a promoted version can run, and
    /// the approver has just reviewed this exact graph, so a draft's scopes grant nothing.
    /// </summary>
    /// <param name="version">The version becoming live.</param>
    private async Task DeclareCredentialScopesAsync(WorkflowVersionRecord version)
    {
        var existing = await _db.CredentialScopeDeclarations
            .Where(d => d.WorkflowVersionId == version.WorkflowVersionId)
            .Select(d => new { d.TargetType, d.ScopeName })
            .ToListAsync()
            .ConfigureAwait(false);

        // Same derivation the panel and the gate use (including the scopes of pinned agent tools), so they cannot disagree.
        var derived = await PromotionReadiness.CheckAsync(_db, GraphDocumentJsonMapper.FromJson(version.GraphDocument), _tenantContextAccessor.Current.Value, _pinResolver, version.WorkflowId).ConfigureAwait(false);
        foreach (var (targetType, scopeName) in derived.CredentialScopes.Select(s => (s.TargetType, s.ScopeName)))
        {
            if (!existing.Any(d => d.TargetType == targetType && d.ScopeName == scopeName))
            {
                _db.CredentialScopeDeclarations.Add(new CredentialScopeDeclarationRecord
                {
                    WorkflowVersionId = version.WorkflowVersionId,
                    TargetType = targetType,
                    ScopeName = scopeName,
                });
            }
        }
    }

    /// <summary>
    /// Enforces maker-checker separation, if this tenant and environment require it.
    /// </summary>
    /// <param name="authorId">The user who authored the version being promoted/rolled back to.</param>
    /// <param name="approver">The user attempting to approve the action.</param>
    /// <param name="environment">The environment being changed, whose configuration decides.</param>
    /// <exception cref="MakerCheckerViolationException">Thrown when separation is required
    /// and <paramref name="authorId"/> equals <paramref name="approver"/>.</exception>
    private async Task EnsureMakerCheckerAsync(UserId authorId, UserId approver, EnvironmentName environment)
    {
        var tenantId = _tenantContextAccessor.Current.Value;
        var required = await _policyProvider.IsMakerCheckerRequiredAsync(tenantId, environment.Value).ConfigureAwait(false);
        if (authorId.Value != approver.Value)
        {
            return;
        }

        if (required)
        {
            throw new MakerCheckerViolationException(approver);
        }

        // The author promotes their own version. When that is allowed because the tenant turned "Require a second person" off (not because this environment asks for no review),
        // mark the request so the audit record says "self-approved".
        if (!await _policyProvider.IsSecondPersonRequiredAsync(tenantId).ConfigureAwait(false))
        {
            _selfApproval?.Mark();
        }
    }
}
