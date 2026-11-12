// File: WorkflowVersionHistoryIntegrationTests.cs
// Real-database tests (.\SRI / the test database, no mocks) for the Studio version-lifecycle
// features: optimistic-concurrency on SaveDraftAsync (happy path + 409 path + the race the unique
// version number guards), version listing / fetching / head, restore-as-new-version, the
// promotion overview, and the maker-checker rejection on both promote and rollback. A second real
// tenancy.Users row is created per run (as in PromotionServiceIntegrationTests) because
// maker-checker needs two distinct people.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Events;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Real-database tests for version history, restore, concurrency and promotion overview.</summary>
public class WorkflowVersionHistoryIntegrationTests : IAsyncLifetime
{
    private Guid _workflowId;
    private Guid _secondUserId;

    /// <summary>Creates a fresh workflow and a second real user.</summary>
    public async Task InitializeAsync()
    {
        _workflowId = Guid.NewGuid();
        _secondUserId = Guid.NewGuid();

        await using var context = TestSupport.BuildContext();
        await context.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName, CreatedAt)
            VALUES ({_secondUserId}, {$"vh-{_secondUserId:N}@agentplatform.local"}, {$"vh-idp|{_secondUserId:N}"}, 'VH Reviewer', SYSUTCDATETIME())");

        context.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = _workflowId,
            TenantId = new TenantId(TestSupport.DevTenantId),
            Name = $"IT-VH-{_workflowId:N}",
            CreatedBy = TestSupport.DevUserId,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
    }

    /// <summary>Removes everything this run created, children first.</summary>
    public async Task DisposeAsync()
    {
        await using var context = TestSupport.BuildContext();
        context.PromotionHistory.RemoveRange(context.PromotionHistory.Where(h => h.WorkflowId == _workflowId));
        context.WorkflowPromotions.RemoveRange(context.WorkflowPromotions.Where(p => p.WorkflowId == _workflowId));
        context.WorkflowVersions.RemoveRange(context.WorkflowVersions.Where(v => v.WorkflowId == _workflowId));
        await context.SaveChangesAsync();

        context.WorkflowDefinitions.RemoveRange(context.WorkflowDefinitions.Where(d => d.WorkflowId == _workflowId));
        await context.SaveChangesAsync();

        await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM tenancy.Users WHERE UserId = {_secondUserId}");
    }

    /// <summary>A minimal graph whose tag makes each version's content distinct.</summary>
    private static WorkflowGraphDocument Graph(string tag) => new(
        "start",
        new[] { new GraphNode("start", "terminal", null, new Dictionary<string, string> { ["tag"] = tag }) },
        Array.Empty<GraphEdge>());

    /// <summary>Builds the store under test.</summary>
    private static EfWorkflowDefinitionStore Store(WorkflowRegistryDbContext c) =>
        new(c, new DefaultGraphStructuralValidator(), TimeProvider.System);

    /// <summary>Builds the catalog under test.</summary>
    private static EfWorkflowVersionCatalog Catalog(WorkflowRegistryDbContext c, bool makerChecker = true) =>
        new(c, Store(c), new FixedPolicy(makerChecker), new FixedAccessor(TestSupport.DevTenantId), TestSupport.PinResolver());

    /// <summary>Builds the promotion service, with maker-checker on or off.</summary>
    private static EfPromotionService Promotions(WorkflowRegistryDbContext c, bool makerChecker = true) =>
        new(c, new FixedPolicy(makerChecker), new FixedAccessor(TestSupport.DevTenantId),
            new LoggingDomainEventPublisher(NullLogger<LoggingDomainEventPublisher>.Instance), TimeProvider.System, TestSupport.PinResolver());

    // ---- optimistic concurrency -------------------------------------------------------------

    /// <summary>Saving with the current head as base succeeds and creates the next version.</summary>
    [Fact]
    public async Task SaveDraft_WithCurrentHeadAsBase_Succeeds()
    {
        await using var c = TestSupport.BuildContext();
        var store = Store(c);
        var v1 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));

        var v2 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("b"), new UserId(TestSupport.DevUserId), v1);

        Assert.NotEqual(v1.Value, v2.Value);
        Assert.Equal(2, (await c.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == v2.Value)).VersionNumber);
    }

    /// <summary>The first save of a workflow (no head yet) accepts any base token.</summary>
    [Fact]
    public async Task SaveDraft_FirstSaveWithUnknownBase_Succeeds()
    {
        await using var c = TestSupport.BuildContext();
        var v1 = await Store(c).SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId), new WorkflowVersionId(Guid.NewGuid()));
        Assert.Equal(1, (await c.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == v1.Value)).VersionNumber);
    }

    /// <summary>A stale base (someone else saved since) is refused with the current head, and nothing is written.</summary>
    [Fact]
    public async Task SaveDraft_WithStaleBase_ThrowsConflictNamingTheHead_AndWritesNothing()
    {
        await using var c = TestSupport.BuildContext();
        var store = Store(c);
        var v1 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));
        var v2 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("b"), new UserId(_secondUserId));

        var ex = await Assert.ThrowsAsync<WorkflowVersionConflictException>(() =>
            store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("mine"), new UserId(TestSupport.DevUserId), v1));

        Assert.Equal(v2.Value, ex.CurrentHeadVersionId);
        Assert.Equal(2, ex.CurrentHeadVersionNumber);
        Assert.Equal(2, await c.WorkflowVersions.CountAsync(v => v.WorkflowId == _workflowId));
    }

    /// <summary>A stale base whose content equals the head is a harmless no-op, not a conflict.</summary>
    [Fact]
    public async Task SaveDraft_WithStaleBaseButIdenticalContent_ReturnsHead()
    {
        await using var c = TestSupport.BuildContext();
        var store = Store(c);
        var v1 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));
        var v2 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("b"), new UserId(_secondUserId));

        var result = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("b"), new UserId(TestSupport.DevUserId), v1);

        Assert.Equal(v2.Value, result.Value);
    }

    /// <summary>Two editors saving from the same base race: exactly one wins, the other gets a conflict (never a raw DB error).</summary>
    [Fact]
    public async Task SaveDraft_TwoConcurrentSavesFromSameBase_OneWinsOneConflicts()
    {
        Guid baseId;
        await using (var setup = TestSupport.BuildContext())
        {
            baseId = (await Store(setup).SaveDraftAsync(new WorkflowId(_workflowId), Graph("base"), new UserId(TestSupport.DevUserId))).Value;
        }

        async Task<object> TrySave(string tag)
        {
            await using var c = TestSupport.BuildContext();
            try
            {
                return await Store(c).SaveDraftAsync(new WorkflowId(_workflowId), Graph(tag), new UserId(TestSupport.DevUserId), new WorkflowVersionId(baseId));
            }
            catch (WorkflowVersionConflictException ex)
            {
                return ex;
            }
        }

        var results = await Task.WhenAll(TrySave("left"), TrySave("right"));

        Assert.Equal(1, results.Count(r => r is WorkflowVersionConflictException));
        Assert.Equal(1, results.Count(r => r is WorkflowVersionId));
        await using var verify = TestSupport.BuildContext();
        Assert.Equal(2, await verify.WorkflowVersions.CountAsync(v => v.WorkflowId == _workflowId));
    }

    /// <summary>With no base token the original unconditional behaviour is unchanged.</summary>
    [Fact]
    public async Task SaveDraft_WithoutBase_StillSavesUnconditionally()
    {
        await using var c = TestSupport.BuildContext();
        var store = Store(c);
        await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));
        await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("b"), new UserId(TestSupport.DevUserId));
        var v3 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("c"), new UserId(TestSupport.DevUserId));
        Assert.Equal(3, (await c.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == v3.Value)).VersionNumber);
    }

    // ---- list / get / head ------------------------------------------------------------------

    /// <summary>The list is newest first, flags only the newest as head, and resolves author display names.</summary>
    [Fact]
    public async Task ListVersions_ReturnsNewestFirst_WithHeadFlagAndAuthorName()
    {
        await using var c = TestSupport.BuildContext();
        var store = Store(c);
        await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));
        await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("b"), new UserId(_secondUserId));

        var list = await Catalog(c).ListVersionsAsync(new WorkflowId(_workflowId));

        Assert.Equal(new[] { 2, 1 }, list.Select(v => v.VersionNumber));
        Assert.True(list[0].IsHead);
        Assert.False(list[1].IsHead);
        Assert.Equal("VH Reviewer", list[0].AuthorDisplayName);
        Assert.False(string.IsNullOrWhiteSpace(list[1].AuthorDisplayName));
        Assert.All(list, v => Assert.Equal("Draft", v.Status));
    }

    /// <summary>A version lists the environments it is live in once promoted.</summary>
    [Fact]
    public async Task ListVersions_ShowsPromotedEnvironments()
    {
        await using var c = TestSupport.BuildContext();
        var v1 = await Store(c).SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));
        await Promotions(c).PromoteAsync(v1, EnvironmentName.Dev, new UserId(_secondUserId));
        await Promotions(c).PromoteAsync(v1, EnvironmentName.Staging, new UserId(_secondUserId));

        var list = await Catalog(c).ListVersionsAsync(new WorkflowId(_workflowId));

        Assert.Equal(new[] { "Dev", "Staging" }, list.Single().Environments);
        Assert.Equal("Promoted", list.Single().Status);
    }

    /// <summary>Head is the newest version of any status, so a promoted newest version is still what the editor opens.</summary>
    [Fact]
    public async Task GetHead_AfterPromotingTheNewestVersion_StillReturnsIt()
    {
        await using var c = TestSupport.BuildContext();
        var store = Store(c);
        await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));
        var v2 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("b"), new UserId(TestSupport.DevUserId));
        await Promotions(c).PromoteAsync(v2, EnvironmentName.Dev, new UserId(_secondUserId));

        var head = await Catalog(c).GetHeadAsync(new WorkflowId(_workflowId));

        Assert.NotNull(head);
        Assert.Equal(v2.Value, head!.Summary.VersionId);
        Assert.Equal("b", head.Graph.Nodes.Single().Properties["tag"]);
    }

    /// <summary>A workflow with no saved version has no head.</summary>
    [Fact]
    public async Task GetHead_WithNoVersions_ReturnsNull()
    {
        await using var c = TestSupport.BuildContext();
        Assert.Null(await Catalog(c).GetHeadAsync(new WorkflowId(_workflowId)));
    }

    /// <summary>Saving unchanged content after the newest version was promoted does not mint a duplicate version.</summary>
    [Fact]
    public async Task SaveDraft_UnchangedContentAfterPromotion_IsNoOpAgainstPromotedHead()
    {
        await using var c = TestSupport.BuildContext();
        var store = Store(c);
        var v1 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));
        await Promotions(c).PromoteAsync(v1, EnvironmentName.Dev, new UserId(_secondUserId));

        var again = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId), v1);

        Assert.Equal(v1.Value, again.Value);
        Assert.Equal(1, await c.WorkflowVersions.CountAsync(v => v.WorkflowId == _workflowId));
    }

    /// <summary>Fetching a version returns its graph; a version id from another workflow is not found.</summary>
    [Fact]
    public async Task GetVersion_ReturnsGraph_AndRejectsAVersionOfAnotherWorkflow()
    {
        await using var c = TestSupport.BuildContext();
        var v1 = await Store(c).SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));

        var detail = await Catalog(c).GetVersionAsync(new WorkflowId(_workflowId), v1);
        Assert.Equal("a", detail.Graph.Nodes.Single().Properties["tag"]);

        var otherWorkflowId = Guid.NewGuid();
        c.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = otherWorkflowId,
            TenantId = new TenantId(TestSupport.DevTenantId),
            Name = $"IT-VH-other-{otherWorkflowId:N}",
            CreatedBy = TestSupport.DevUserId,
            CreatedAt = DateTime.UtcNow
        });
        await c.SaveChangesAsync();
        try
        {
            await Assert.ThrowsAsync<WorkflowVersionNotFoundException>(() => Catalog(c).GetVersionAsync(new WorkflowId(otherWorkflowId), v1));
        }
        finally
        {
            c.WorkflowDefinitions.RemoveRange(c.WorkflowDefinitions.Where(d => d.WorkflowId == otherWorkflowId));
            await c.SaveChangesAsync();
        }
    }

    /// <summary>Another tenant cannot see this tenant's workflow or versions - same exception as a missing id.</summary>
    [Fact]
    public async Task Catalog_FromAnotherTenant_CannotSeeTheWorkflow()
    {
        await using (var c = TestSupport.BuildContext())
        {
            await Store(c).SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));
        }

        await using var other = TestSupport.BuildContext(Guid.NewGuid());
        var catalog = new EfWorkflowVersionCatalog(other, Store(other), new FixedPolicy(true), new FixedAccessor(Guid.NewGuid()), TestSupport.PinResolver());
        await Assert.ThrowsAsync<WorkflowNotFoundException>(() => catalog.ListVersionsAsync(new WorkflowId(_workflowId)));
        await Assert.ThrowsAsync<WorkflowNotFoundException>(() => catalog.GetHeadAsync(new WorkflowId(_workflowId)));
        await Assert.ThrowsAsync<WorkflowNotFoundException>(() => catalog.GetPromotionOverviewAsync(new WorkflowId(_workflowId)));
    }

    // ---- restore ----------------------------------------------------------------------------

    /// <summary>Restoring an old version creates a NEW draft with the old graph and leaves the old row untouched.</summary>
    [Fact]
    public async Task Restore_CreatesANewVersion_AndNeverMutatesTheOldOne()
    {
        await using var c = TestSupport.BuildContext();
        var store = Store(c);
        var v1 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("old"), new UserId(TestSupport.DevUserId));
        await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("newer"), new UserId(TestSupport.DevUserId));
        await Promotions(c).PromoteAsync(v1, EnvironmentName.Dev, new UserId(_secondUserId));
        var before = await c.WorkflowVersions.AsNoTracking().SingleAsync(v => v.WorkflowVersionId == v1.Value);

        var restored = await Catalog(c).RestoreVersionAsync(new WorkflowId(_workflowId), v1, new UserId(_secondUserId));

        Assert.Equal(3, restored.Summary.VersionNumber);
        Assert.Equal("Draft", restored.Summary.Status);
        Assert.True(restored.Summary.IsHead);
        Assert.Equal(_secondUserId, restored.Summary.AuthorId);
        Assert.Equal("old", restored.Graph.Nodes.Single().Properties["tag"]);

        var after = await c.WorkflowVersions.AsNoTracking().SingleAsync(v => v.WorkflowVersionId == v1.Value);
        Assert.Equal(before.GraphDocument, after.GraphDocument);
        Assert.Equal(before.Status, after.Status);
        Assert.Equal(before.VersionNumber, after.VersionNumber);
    }

    /// <summary>Restoring a version that already is the head creates nothing.</summary>
    [Fact]
    public async Task Restore_OfTheHead_IsANoOp()
    {
        await using var c = TestSupport.BuildContext();
        var v1 = await Store(c).SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));

        var restored = await Catalog(c).RestoreVersionAsync(new WorkflowId(_workflowId), v1, new UserId(TestSupport.DevUserId));

        Assert.Equal(v1.Value, restored.Summary.VersionId);
        Assert.Equal(1, await c.WorkflowVersions.CountAsync(v => v.WorkflowId == _workflowId));
    }

    // ---- promotion overview + maker-checker -------------------------------------------------

    /// <summary>The overview shows the live version per environment, the policy flag, and history with actor names.</summary>
    [Fact]
    public async Task PromotionOverview_ShowsLivePerEnvironment_PolicyAndHistory()
    {
        await using var c = TestSupport.BuildContext();
        var store = Store(c);
        var v1 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));
        var v2 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("b"), new UserId(TestSupport.DevUserId));
        await Promotions(c).PromoteAsync(v1, EnvironmentName.Dev, new UserId(_secondUserId));
        await Promotions(c).PromoteAsync(v2, EnvironmentName.Dev, new UserId(_secondUserId));

        var overview = await Catalog(c).GetPromotionOverviewAsync(new WorkflowId(_workflowId));

        Assert.All(overview.Environments, e => Assert.True(e.RequiresSeparateApprover));
        Assert.Equal(new[] { "Dev", "Staging", "Prod" }, overview.Environments.Select(e => e.Environment));
        Assert.Equal(2, overview.Environments[0].VersionNumber);
        Assert.Null(overview.Environments[1].VersionId);
        Assert.Null(overview.Environments[2].VersionNumber);
        Assert.Equal(2, overview.History.Count);
        Assert.Equal("Promote", overview.History[0].Action);
        Assert.Equal(1, overview.History[0].FromVersionNumber);
        Assert.Equal(2, overview.History[0].ToVersionNumber);
        Assert.Equal("VH Reviewer", overview.History[0].PerformedByDisplayName);
    }

    /// <summary>A rollback shows up in the overview and moves the live pointer back.</summary>
    [Fact]
    public async Task PromotionOverview_AfterRollback_ShowsRollbackAndPriorVersionLive()
    {
        await using var c = TestSupport.BuildContext();
        var store = Store(c);
        var v1 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));
        var v2 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("b"), new UserId(TestSupport.DevUserId));
        await Promotions(c).PromoteAsync(v1, EnvironmentName.Dev, new UserId(_secondUserId));
        await Promotions(c).PromoteAsync(v2, EnvironmentName.Dev, new UserId(_secondUserId));
        await Promotions(c).RollbackAsync(new WorkflowId(_workflowId), EnvironmentName.Dev, new UserId(_secondUserId));

        var overview = await Catalog(c).GetPromotionOverviewAsync(new WorkflowId(_workflowId));

        Assert.Equal(1, overview.Environments[0].VersionNumber);
        Assert.Equal("Rollback", overview.History[0].Action);
        Assert.Equal(2, overview.History[0].FromVersionNumber);
        Assert.Equal(1, overview.History[0].ToVersionNumber);
    }

    /// <summary>Policy off is reported as such so the UI does not warn about maker-checker.</summary>
    [Fact]
    public async Task PromotionOverview_ReportsPolicyOff()
    {
        await using var c = TestSupport.BuildContext();
        var overview = await Catalog(c, makerChecker: false).GetPromotionOverviewAsync(new WorkflowId(_workflowId));
        Assert.All(overview.Environments, e => Assert.False(e.RequiresSeparateApprover));
    }

    /// <summary>Promoting your own version is rejected, nothing is written, and the overview is unchanged.</summary>
    [Fact]
    public async Task Promote_OwnVersion_IsRejectedByMakerChecker_AndOverviewStaysEmpty()
    {
        await using var c = TestSupport.BuildContext();
        var v1 = await Store(c).SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));

        await Assert.ThrowsAsync<MakerCheckerViolationException>(() =>
            Promotions(c).PromoteAsync(v1, EnvironmentName.Prod, new UserId(TestSupport.DevUserId)));

        var overview = await Catalog(c).GetPromotionOverviewAsync(new WorkflowId(_workflowId));
        Assert.All(overview.Environments, e => Assert.Null(e.VersionId));
        Assert.Empty(overview.History);
    }

    /// <summary>Rolling back to a version you authored is rejected by maker-checker too, leaving the live pointer alone.</summary>
    [Fact]
    public async Task Rollback_ToOwnVersion_IsRejectedByMakerChecker()
    {
        await using var c = TestSupport.BuildContext();
        var store = Store(c);
        var v1 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("a"), new UserId(TestSupport.DevUserId));
        var v2 = await store.SaveDraftAsync(new WorkflowId(_workflowId), Graph("b"), new UserId(_secondUserId));
        await Promotions(c).PromoteAsync(v1, EnvironmentName.Dev, new UserId(_secondUserId));
        await Promotions(c).PromoteAsync(v2, EnvironmentName.Dev, new UserId(TestSupport.DevUserId));

        // Rollback target is v1, authored by DevUser, who is also the approver here.
        await Assert.ThrowsAsync<MakerCheckerViolationException>(() =>
            Promotions(c).RollbackAsync(new WorkflowId(_workflowId), EnvironmentName.Dev, new UserId(TestSupport.DevUserId)));

        var overview = await Catalog(c).GetPromotionOverviewAsync(new WorkflowId(_workflowId));
        Assert.Equal(2, overview.Environments[0].VersionNumber);
    }

    private sealed class FixedAccessor : ITenantContextAccessor
    {
        /// <summary>Creates the accessor fixed to the given tenant.</summary>
        public FixedAccessor(Guid tenantId) => Current = new TenantId(tenantId);

        public TenantId Current { get; }
    }

    private sealed class FixedPolicy : IPromotionPolicyProvider
    {
        private readonly bool _required;

        /// <summary>Creates the policy with maker-checker on or off.</summary>
        public FixedPolicy(bool required) => _required = required;

        /// <inheritdoc />
        public Task<bool> IsMakerCheckerRequiredAsync(Guid tenantId, string environmentCode, CancellationToken cancellationToken = default) => Task.FromResult(_required);
    }
}
