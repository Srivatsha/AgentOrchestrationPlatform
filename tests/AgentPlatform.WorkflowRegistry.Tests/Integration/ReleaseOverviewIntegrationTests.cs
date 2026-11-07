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
    }

    /// <summary>A minimal graph whose tag makes each version's content distinct.</summary>
    private static WorkflowGraphDocument Graph(string tag) => new(
        "start",
        new[] { new GraphNode("start", "terminal", null, new Dictionary<string, string> { ["tag"] = tag }) },
        Array.Empty<GraphEdge>());

    /// <summary>Inserts a workflow row in the dev tenant and this test's project (or another tenant with no project).</summary>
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

    /// <summary>Saves a draft of a dev-tenant workflow through the real store and returns its version id.</summary>
    private static async Task<Guid> SaveDraftAsync(Guid workflowId, string tag)
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);
        var id = await store.SaveDraftAsync(new WorkflowId(workflowId), Graph(tag), new UserId(TestSupport.DevUserId));
        return id.Value;
    }

    /// <summary>Promotes a version through the real promotion service, as the second user.</summary>
    private async Task PromoteAsync(Guid versionId, string environment)
    {
        await using var context = TestSupport.BuildContext();
        var service = new EfPromotionService(
            context,
            new OpenPolicy(),
            new FixedAccessor(TestSupport.DevTenantId),
            new LoggingDomainEventPublisher(NullLogger<LoggingDomainEventPublisher>.Instance),
            TimeProvider.System);
        await service.PromoteAsync(new WorkflowVersionId(versionId), new EnvironmentName(environment), new UserId(_secondUserId));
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

    /// <summary>Another tenant's workflows never appear, and its own caller sees only its own.</summary>
    [Fact]
    public async Task OtherTenant_IsIsolatedBothWays()
    {
        var mine = await AddWorkflowAsync("ro-iso-mine");
        var theirs = await AddWorkflowAsync("ro-iso-theirs", _otherTenantId);

        var asDev = await ReadAsync(null, IReleaseOverviewReader.MaxPageSize, null);
        var devProject = await ReadAsync(_projectId, null, null);
        var asOther = await ReadAsync(null, null, null, _otherTenantId);

        Assert.DoesNotContain(devProject.Items, i => i.WorkflowId == theirs);
        Assert.DoesNotContain(asDev.Items, i => i.WorkflowId == theirs);
        Assert.Contains(devProject.Items, i => i.WorkflowId == mine);
        var only = Assert.Single(asOther.Items);
        Assert.Equal(theirs, only.WorkflowId);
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

    /// <summary>Policy double that never requires a separate approver, so one promoter can promote anywhere.</summary>
    private sealed class OpenPolicy : IPromotionPolicyProvider
    {
        /// <inheritdoc />
        public Task<bool> IsMakerCheckerRequiredAsync(Guid tenantId, string environmentCode, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}
