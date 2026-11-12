// File: ReleaseOverviewIntegrationTests.cs
// Real-database tests (no mocks) for EfReleaseOverviewReader, the read behind the Release console's
// Environments list: tenant isolation, one test per environment column from ref.EnvironmentCodes,
// the latest-draft and draft-ahead fields, paging (clamp, next marker, no duplicates or gaps), and
// soft-deleted exclusion. Each test creates its own project and filters by it, so rows left in the
// shared database by other suites never affect the counts; a second real tenant is created for the
// isolation test. Everything created is removed in DisposeAsync, children first.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Api.Endpoints;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Events;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Real-database tests for the release overview read.</summary>
public class ReleaseOverviewIntegrationTests : IAsyncLifetime
{
    private Guid _projectId;
    private Guid _secondUserId;
    private Guid _otherTenantId;
    private readonly List<Guid> _workflowIds = new();
    private readonly List<Guid> _extraUserIds = new();

    /// <summary>Creates this test's project (in the dev tenant), a second real user and a second real tenant.</summary>
    public async Task InitializeAsync()
    {
        _projectId = Guid.NewGuid();
        _secondUserId = Guid.NewGuid();
        _otherTenantId = Guid.NewGuid();

        await using var context = TestSupport.BuildContext();
        await context.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName, CreatedAt)
            VALUES ({_secondUserId}, {$"ro-{_secondUserId:N}@agentplatform.local"}, {$"ro-idp|{_secondUserId:N}"}, 'RO Promoter', SYSUTCDATETIME())");
        await context.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion)
            VALUES ({_otherTenantId}, {$"ro-tenant-{_otherTenantId:N}"}, 'test')");
        await context.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy)
            VALUES ({_projectId}, {TestSupport.DevTenantId}, {$"ro-proj-{_projectId:N}"}, 1, {TestSupport.DevUserId})");
    }

    /// <summary>Removes everything this test created, children first, then the project, user and tenant.</summary>
    public async Task DisposeAsync()
    {
        await using var context = TestSupport.BuildContext();
        var ids = _workflowIds.ToList();
        context.PromotionHistory.RemoveRange(context.PromotionHistory.Where(h => ids.Contains(h.WorkflowId)));
        context.WorkflowPromotions.RemoveRange(context.WorkflowPromotions.Where(p => ids.Contains(p.WorkflowId)));
        context.WorkflowVersions.RemoveRange(context.WorkflowVersions.Where(v => ids.Contains(v.WorkflowId)));
        await context.SaveChangesAsync();

        await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM registry.WorkflowDefinitions WHERE WorkflowId IN (SELECT value FROM OPENJSON({System.Text.Json.JsonSerializer.Serialize(ids)}))");
        await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM projects.Projects WHERE ProjectId = {_projectId}");
        await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM tenancy.Tenants WHERE TenantId = {_otherTenantId}");
        await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM tenancy.Users WHERE UserId = {_secondUserId}");
        foreach (var extra in _extraUserIds)
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM tenancy.Users WHERE UserId = {extra}");
        }
    }

    /// <summary>Creates one more real user (tracked, removed in DisposeAsync) so a test can use promoters who are all different people.</summary>
    /// <param name="displayName">The display name the overview should show for this user.</param>
    private async Task<Guid> CreateUserAsync(string displayName)
    {
        var id = Guid.NewGuid();
        _extraUserIds.Add(id);
        await using var context = TestSupport.BuildContext();
        await context.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName, CreatedAt)
            VALUES ({id}, {$"ro-{id:N}@agentplatform.local"}, {$"ro-idp|{id:N}"}, {displayName}, SYSUTCDATETIME())");
        return id;
    }

    /// <summary>A minimal graph whose tag makes each version's content distinct.</summary>
    private static WorkflowGraphDocument Graph(string tag) => new(
        "start",
        new[] { new GraphNode("start", "terminal", null, new Dictionary<string, string> { ["tag"] = tag }) },
        Array.Empty<GraphEdge>());

    /// <summary>Inserts a workflow row in the dev tenant and this test's project (or another tenant with no project).</summary>
    /// <param name="name">The workflow name.</param>
    /// <param name="tenantId">The owning tenant; null means the dev tenant.</param>
    /// <param name="deleted">Whether the row is soft-deleted.</param>
    private async Task<Guid> AddWorkflowAsync(string name, Guid? tenantId = null, bool deleted = false)
    {
        var id = Guid.NewGuid();
        _workflowIds.Add(id);
        var other = tenantId.HasValue && tenantId.Value != TestSupport.DevTenantId;
        await using var context = TestSupport.BuildContext(tenantId);
        context.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = id,
            TenantId = new TenantId(tenantId ?? TestSupport.DevTenantId),
            Name = name,
            ProjectId = other ? null : _projectId,
            CreatedBy = TestSupport.DevUserId,
            CreatedAt = DateTime.UtcNow,
            DeletedAt = deleted ? DateTime.UtcNow : null,
        });
        await context.SaveChangesAsync();
        return id;
    }

    /// <summary>Saves a draft of a workflow through the real store, acting as the given tenant, and returns its version id.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="tag">Content tag making the version distinct.</param>
    /// <param name="tenantId">The acting tenant; null means the dev tenant.</param>
    private static async Task<Guid> SaveDraftAsync(Guid workflowId, string tag, Guid? tenantId = null)
    {
        await using var context = TestSupport.BuildContext(tenantId);
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);
        var id = await store.SaveDraftAsync(new WorkflowId(workflowId), Graph(tag), new UserId(TestSupport.DevUserId));
        return id.Value;
    }

    /// <summary>Promotes a version through the real promotion service.</summary>
    /// <param name="versionId">The version to promote.</param>
    /// <param name="environment">The target environment code.</param>
    /// <param name="by">The promoting user; null means the second user.</param>
    /// <param name="at">The recorded time (a fixed clock gives each action a distinct PerformedAt); null means now.</param>
    /// <param name="tenantId">The acting tenant; null means the dev tenant.</param>
    private async Task PromoteAsync(Guid versionId, string environment, Guid? by = null, DateTimeOffset? at = null, Guid? tenantId = null)
    {
        await using var context = TestSupport.BuildContext(tenantId);
        var service = BuildService(context, tenantId ?? TestSupport.DevTenantId, at);
        await service.PromoteAsync(new WorkflowVersionId(versionId), new EnvironmentName(environment), new UserId(by ?? _secondUserId));
    }

    /// <summary>Rolls an environment back through the real promotion service.</summary>
    /// <param name="workflowId">The workflow.</param>
    /// <param name="environment">The environment code.</param>
    /// <param name="by">The user performing the rollback.</param>
    /// <param name="at">The recorded time.</param>
    private static async Task RollbackAsync(Guid workflowId, string environment, Guid by, DateTimeOffset at)
    {
        await using var context = TestSupport.BuildContext();
        var service = BuildService(context, TestSupport.DevTenantId, at);
        await service.RollbackAsync(new WorkflowId(workflowId), new EnvironmentName(environment), new UserId(by));
    }

    /// <summary>Builds the real promotion service over the context, with a clock fixed to the given time when there is one.</summary>
    /// <param name="context">The tenant-scoped context.</param>
    /// <param name="tenantId">The ambient tenant.</param>
    /// <param name="at">The fixed time, or null for the system clock.</param>
    private static EfPromotionService BuildService(WorkflowRegistryDbContext context, Guid tenantId, DateTimeOffset? at) => new(
        context,
        new OpenPolicy(),
        new FixedAccessor(tenantId),
        new LoggingDomainEventPublisher(NullLogger<LoggingDomainEventPublisher>.Instance),
        at.HasValue ? new FixedClock(at.Value) : TimeProvider.System,
        TestSupport.PinResolver());

    /// <summary>Reads every page for a tenant and project filter and returns all rows, proving absence over the full result.</summary>
    /// <param name="projectId">Optional project filter.</param>
    /// <param name="tenantId">The acting tenant; null means the dev tenant.</param>
    private static async Task<List<ReleaseWorkflowRow>> ReadAllAsync(Guid? projectId, Guid? tenantId = null)
    {
        var rows = new List<ReleaseWorkflowRow>();
        string? cursor = null;
        do
        {
            var page = await ReadAsync(projectId, IReleaseOverviewReader.MaxPageSize, cursor, tenantId);
            rows.AddRange(page.Items);
            cursor = page.NextCursor;
        }
        while (cursor is not null);
        return rows;
    }

    /// <summary>Reads a page through the real reader as the given tenant.</summary>
    private static async Task<ReleaseOverviewPage> ReadAsync(Guid? projectId, int? pageSize, string? cursor, Guid? tenantId = null)
    {
        await using var context = TestSupport.BuildContext(tenantId);
        return await new EfReleaseOverviewReader(context).GetPageAsync(projectId, pageSize, cursor);
    }

    /// <summary>The environment list comes from ref.EnvironmentCodes, in promotion order, and every row has one entry per code.</summary>
    [Fact]
    public async Task Environments_AreReadFromTheReferenceTable_InPromotionOrder()
    {
        var id = await AddWorkflowAsync("ro-env-list");

        var page = await ReadAsync(_projectId, null, null);

        await using var context = TestSupport.BuildContext();
        var fromTable = await context.Database.SqlQuery<string>($"SELECT EnvironmentCode AS Value FROM ref.EnvironmentCodes").ToListAsync();
        Assert.Equal(fromTable.Order().ToList(), page.Environments.Order().ToList());
        Assert.Equal(new[] { "Dev", "Staging", "Prod" }, page.Environments);
        var row = Assert.Single(page.Items, i => i.WorkflowId == id);
        Assert.Equal(page.Environments, row.Environments.Select(e => e.Environment));
        Assert.All(row.Environments, e => Assert.Null(e.VersionId));
        Assert.Null(row.LatestDraft);
    }

    /// <summary>The tests below hard-code the three shipped environments; this fails if the table gains one, so a column test is added with it.</summary>
    [Fact]
    public async Task EveryEnvironmentCode_HasAColumnTest()
    {
        var page = await ReadAsync(_projectId, null, null);
        Assert.Equal(new[] { "Dev", "Staging", "Prod" }, page.Environments);
    }

    /// <summary>A version promoted to this environment shows as live in exactly that column, with who promoted it and when.</summary>
    [Theory]
    [InlineData("Dev")]
    [InlineData("Staging")]
    [InlineData("Prod")]
    public async Task Column_ShowsTheLiveVersion_ForThatEnvironmentOnly(string environment)
    {
        var id = await AddWorkflowAsync($"ro-col-{environment}");
        var v1 = await SaveDraftAsync(id, "one");
        await SaveDraftAsync(id, "two");
        await PromoteAsync(v1, environment);

        var page = await ReadAsync(_projectId, null, null);

        var row = Assert.Single(page.Items, i => i.WorkflowId == id);
        foreach (var column in row.Environments)
        {
            if (column.Environment == environment)
            {
                Assert.Equal(v1, column.VersionId);
                Assert.Equal(1, column.VersionNumber);
                Assert.NotNull(column.PromotedAtUtc);
                Assert.Equal(_secondUserId, column.PromotedBy);
                Assert.Equal("RO Promoter", column.PromotedByDisplayName);
            }
            else
            {
                Assert.Null(column.VersionId);
                Assert.Null(column.VersionNumber);
                Assert.Null(column.PromotedAtUtc);
                Assert.Null(column.PromotedBy);
            }

            Assert.True(column.DraftAheadOfLive, "draft v2 is newer than live v1 (or nothing is live)");
        }
    }

    /// <summary>The latest draft is the head version while it is a Draft, and draft-ahead clears and the draft disappears once the head is live.</summary>
    [Fact]
    public async Task LatestDraft_IsNewestDraft_AndDraftAheadClearsWhenItGoesLive()
    {
        var id = await AddWorkflowAsync("ro-draft");
        await SaveDraftAsync(id, "one");
        var v2 = await SaveDraftAsync(id, "two");

        var before = Assert.Single((await ReadAsync(_projectId, null, null)).Items, i => i.WorkflowId == id);
        Assert.NotNull(before.LatestDraft);
        Assert.Equal(v2, before.LatestDraft!.VersionId);
        Assert.Equal(2, before.LatestDraft.VersionNumber);
        Assert.Equal(TestSupport.DevUserId, before.LatestDraft.AuthorId);

        await PromoteAsync(v2, "Dev");

        var after = Assert.Single((await ReadAsync(_projectId, null, null)).Items, i => i.WorkflowId == id);
        var dev = Assert.Single(after.Environments, e => e.Environment == "Dev");
        Assert.Equal(2, dev.VersionNumber);
        Assert.False(dev.DraftAheadOfLive);
        Assert.Null(after.LatestDraft);
        Assert.False(Assert.Single(after.Environments, e => e.Environment == "Prod").DraftAheadOfLive);
    }

    /// <summary>Pages are bounded, ordered by name, and walking the cursor visits every workflow exactly once.</summary>
    [Fact]
    public async Task Paging_WalksEveryWorkflowOnce_WithNextMarkerOnlyWhileMoreRemain()
    {
        var names = new[] { "ro-page-e", "ro-page-b", "ro-page-d", "ro-page-a", "ro-page-c" };
        foreach (var name in names)
        {
            await AddWorkflowAsync(name);
        }

        var seen = new List<string>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await ReadAsync(_projectId, 2, cursor);
            Assert.True(page.Items.Count <= 2);
            seen.AddRange(page.Items.Select(i => i.Name));
            cursor = page.NextCursor;
            pages++;
            Assert.True(pages <= 3, "more pages than the data allows");
        }
        while (cursor is not null);

        Assert.Equal(3, pages);
        Assert.Equal(names.Order().ToList(), seen);
    }

    /// <summary>A page size over the maximum is clamped to it, a non-positive one to 1, and a missing one uses the default.</summary>
    [Fact]
    public async Task PageSize_IsClamped()
    {
        await using (var context = TestSupport.BuildContext())
        {
            for (var i = 0; i < IReleaseOverviewReader.MaxPageSize + 5; i++)
            {
                var id = Guid.NewGuid();
                _workflowIds.Add(id);
                context.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
                {
                    WorkflowId = id,
                    TenantId = new TenantId(TestSupport.DevTenantId),
                    Name = $"ro-clamp-{i:D3}",
                    ProjectId = _projectId,
                    CreatedBy = TestSupport.DevUserId,
                    CreatedAt = DateTime.UtcNow,
                });
            }

            await context.SaveChangesAsync();
        }

        var huge = await ReadAsync(_projectId, 100000, null);
        Assert.Equal(IReleaseOverviewReader.MaxPageSize, huge.Items.Count);
        Assert.NotNull(huge.NextCursor);

        var tiny = await ReadAsync(_projectId, 0, null);
        Assert.Single(tiny.Items);

        var negative = await ReadAsync(_projectId, -5, null);
        Assert.Single(negative.Items);

        var defaulted = await ReadAsync(_projectId, null, null);
        Assert.Equal(IReleaseOverviewReader.DefaultPageSize, defaulted.Items.Count);
    }

    /// <summary>A cursor this reader did not issue is refused rather than guessed at.</summary>
    [Theory]
    [InlineData("abc")]
    [InlineData("-1")]
    [InlineData("1; DROP TABLE x")]
    public async Task Cursor_ThatIsNotOurs_Throws(string cursor)
    {
        await Assert.ThrowsAsync<ArgumentException>(() => ReadAsync(_projectId, 10, cursor));
    }

    /// <summary>A soft-deleted workflow does not appear, even though its row remains.</summary>
    [Fact]
    public async Task SoftDeletedWorkflows_AreExcluded()
    {
        var live = await AddWorkflowAsync("ro-del-live");
        var gone = await AddWorkflowAsync("ro-del-gone", deleted: true);

        var page = await ReadAsync(_projectId, null, null);

        Assert.Contains(page.Items, i => i.WorkflowId == live);
        Assert.DoesNotContain(page.Items, i => i.WorkflowId == gone);
    }

    /// <summary>Another tenant's workflows, versions, pointers and promoters never appear, in either direction, over the full result of every page.</summary>
    [Fact]
    public async Task OtherTenant_IsIsolatedBothWays()
    {
        var otherPromoter = await CreateUserAsync("RO Other Promoter");
        var mine = await AddWorkflowAsync("ro-iso-mine");
        var mineV1 = await SaveDraftAsync(mine, "one");
        await PromoteAsync(mineV1, "Dev");
        var mineDraft = await SaveDraftAsync(mine, "two");

        // Sorts before everything else, has no project, and carries a draft, a promotion pointer and history.
        var theirs = await AddWorkflowAsync("000-ro-iso-theirs", _otherTenantId);
        var theirV1 = await SaveDraftAsync(theirs, "one", _otherTenantId);
        await PromoteAsync(theirV1, "Dev", otherPromoter, tenantId: _otherTenantId);
        var theirDraft = await SaveDraftAsync(theirs, "two", _otherTenantId);

        var asDev = await ReadAllAsync(null);
        var devProject = await ReadAllAsync(_projectId);
        var asOther = await ReadAllAsync(null, _otherTenantId);

        foreach (var devRows in new[] { asDev, devProject })
        {
            Assert.DoesNotContain(devRows, r => r.WorkflowId == theirs);
            Assert.DoesNotContain(devRows, r => r.LatestDraft?.VersionId == theirDraft || r.LatestDraft?.AuthorId == otherPromoter);
            Assert.DoesNotContain(devRows, r => r.Environments.Any(e => e.VersionId == theirV1 || e.PromotedBy == otherPromoter));
        }

        Assert.Contains(asDev, r => r.WorkflowId == mine);
        var mineRow = Assert.Single(devProject, r => r.WorkflowId == mine);
        Assert.Equal(mineDraft, mineRow.LatestDraft!.VersionId);
        Assert.Equal(_secondUserId, mineRow.Environments.Single(e => e.Environment == "Dev").PromotedBy);

        var only = Assert.Single(asOther);
        Assert.Equal(theirs, only.WorkflowId);
        Assert.Equal(theirDraft, only.LatestDraft!.VersionId);
        var theirDev = only.Environments.Single(e => e.Environment == "Dev");
        Assert.Equal(theirV1, theirDev.VersionId);
        Assert.Equal(otherPromoter, theirDev.PromotedBy);
        Assert.DoesNotContain(asOther, r => r.WorkflowId == mine);
        Assert.DoesNotContain(asOther, r => r.LatestDraft?.VersionId == mineDraft);
        Assert.DoesNotContain(asOther, r => r.Environments.Any(e => e.VersionId == mineV1 || e.PromotedBy == _secondUserId));
    }

    /// <summary>
    /// Two live workflows cannot share a name within a tenant (unique index UQ_WorkflowDefinitions_TenantName,
    /// filtered to non-deleted rows), so a tie in the page order cannot arise from live rows and the reader's
    /// WorkflowId tiebreaker is defensive. This pins that fact: the duplicate is refused, while a soft-deleted twin
    /// is allowed, never shown, and does not duplicate or displace its live namesake across pages.
    /// </summary>
    [Fact]
    public async Task EqualNames_CannotTieAmongLiveRows_AndASoftDeletedTwinIsNeverShown()
    {
        var live = await AddWorkflowAsync("ro-tie");
        await Assert.ThrowsAnyAsync<Exception>(() => AddWorkflowAsync("ro-tie"));
        var twin = await AddWorkflowAsync("ro-tie", deleted: true);
        var others = new List<Guid>();
        foreach (var name in new[] { "ro-tie-1", "ro-tie-2", "ro-tie-3" })
        {
            others.Add(await AddWorkflowAsync(name));
        }

        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        do
        {
            var page = await ReadAsync(_projectId, 2, cursor);
            seen.AddRange(page.Items.Select(i => i.WorkflowId));
            cursor = page.NextCursor;
            pages++;
            Assert.True(pages <= 2, "more pages than the data allows");
        }
        while (cursor is not null);

        Assert.Equal(2, pages);
        Assert.Equal(seen.Count, seen.Distinct().Count());
        Assert.Equal(new[] { live }.Concat(others).ToList(), seen);
        Assert.DoesNotContain(twin, seen);
    }

    /// <summary>A cursor past the end returns no items and no next cursor.</summary>
    [Fact]
    public async Task Cursor_PastTheEnd_ReturnsEmptyWithNoNextCursor()
    {
        await AddWorkflowAsync("ro-end");

        var past = await ReadAsync(_projectId, 2, "9999");

        Assert.Empty(past.Items);
        Assert.Null(past.NextCursor);
        Assert.Equal(new[] { "Dev", "Staging", "Prod" }, past.Environments);
    }

    /// <summary>After a rollback the column shows the rolled-back-to version attributed to the user who rolled back, not its original promoter.</summary>
    [Fact]
    public async Task PromotedBy_AfterRollback_IsTheRollingBackUser()
    {
        var userA = TestSupport.DevUserId;
        var userB = _secondUserId;
        var userC = await CreateUserAsync("RO Roller");
        var t0 = DateTimeOffset.UtcNow.AddHours(-1);
        var id = await AddWorkflowAsync("ro-rollback");
        var v1 = await SaveDraftAsync(id, "one");
        var v2 = await SaveDraftAsync(id, "two");

        await PromoteAsync(v1, "Dev", userA, t0);
        await PromoteAsync(v2, "Dev", userB, t0.AddMinutes(1));
        var beforeRollback = Assert.Single(await ReadAllAsync(_projectId), r => r.WorkflowId == id);
        Assert.Equal(userB, beforeRollback.Environments.Single(e => e.Environment == "Dev").PromotedBy);

        await RollbackAsync(id, "Dev", userC, t0.AddMinutes(2));

        var dev = Assert.Single(await ReadAllAsync(_projectId), r => r.WorkflowId == id).Environments.Single(e => e.Environment == "Dev");
        Assert.Equal(v1, dev.VersionId);
        Assert.Equal(1, dev.VersionNumber);
        Assert.Equal(userC, dev.PromotedBy);
        Assert.Equal("RO Roller", dev.PromotedByDisplayName);
    }

    /// <summary>A version promoted twice to one environment shows the latest promoter, and one workflow can show different promoters per environment.</summary>
    [Fact]
    public async Task PromotedBy_LatestPromoterWins_AndDiffersPerEnvironment()
    {
        var userA = TestSupport.DevUserId;
        var userB = _secondUserId;
        var userC = await CreateUserAsync("RO Third");
        var t0 = DateTimeOffset.UtcNow.AddHours(-1);
        var id = await AddWorkflowAsync("ro-promoters");
        var v1 = await SaveDraftAsync(id, "one");

        await PromoteAsync(v1, "Dev", userA, t0);
        await PromoteAsync(v1, "Dev", userB, t0.AddMinutes(1));
        await PromoteAsync(v1, "Staging", userC, t0.AddMinutes(2));

        var row = Assert.Single(await ReadAllAsync(_projectId), r => r.WorkflowId == id);
        Assert.Equal(userB, row.Environments.Single(e => e.Environment == "Dev").PromotedBy);
        Assert.Equal(userC, row.Environments.Single(e => e.Environment == "Staging").PromotedBy);
        Assert.Null(row.Environments.Single(e => e.Environment == "Prod").PromotedBy);
    }

    /// <summary>The endpoint's mapper carries every field through to the wire DTO unchanged.</summary>
    [Fact]
    public async Task WireMapping_CarriesEnvironmentsAndRowsThrough()
    {
        var id = await AddWorkflowAsync("ro-wire");
        var v1 = await SaveDraftAsync(id, "one");
        await PromoteAsync(v1, "Dev");

        var dto = ReleaseOverviewEndpoints.ToDto(await ReadAsync(_projectId, null, null));

        Assert.Equal(new[] { "Dev", "Staging", "Prod" }, dto.Environments);
        var row = Assert.Single(dto.Items, i => i.WorkflowId == id);
        Assert.Equal("ro-wire", row.Name);
        Assert.Equal(_projectId, row.ProjectId);
        Assert.Equal(1, row.Environments[0].VersionNumber);
        Assert.Null(row.Environments[1].VersionId);
        Assert.Null(dto.NextCursor);
    }

    /// <summary>Ambient-tenant double fixed to one tenant.</summary>
    private sealed class FixedAccessor : ITenantContextAccessor
    {
        /// <summary>Creates the accessor fixed to the given tenant.</summary>
        public FixedAccessor(Guid tenantId) => Current = new TenantId(tenantId);

        /// <inheritdoc />
        public TenantId Current { get; }
    }

    /// <summary>Clock fixed to one instant, so each promotion or rollback records a chosen, distinct PerformedAt.</summary>
    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        /// <summary>Creates the clock fixed at the given instant.</summary>
        /// <param name="now">The instant every read returns.</param>
        public FixedClock(DateTimeOffset now) => _now = now;

        /// <inheritdoc />
        public override DateTimeOffset GetUtcNow() => _now;
    }

    /// <summary>Policy double that never requires a separate approver, so one promoter can promote anywhere.</summary>
    private sealed class OpenPolicy : IPromotionPolicyProvider
    {
        /// <inheritdoc />
        public Task<bool> IsMakerCheckerRequiredAsync(Guid tenantId, string environmentCode, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}
