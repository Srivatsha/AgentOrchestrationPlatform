// File: PromotionServiceIntegrationTests.cs
// Real-database integration tests for EfPromotionService against the actual
// .\SRI/the test database registry.* tables. Covers this chunk's Definition of Done directly:
// maker-checker enforcement (both directions - rejected same-user, accepted different-user),
// rollback as a first-class operation (not "re-promote an old version by hand"), and the
// immutability guard living in WorkflowRegistryDbContext.SaveChangesAsync (this service never
// exercises it directly since it never sets GraphDocument, but ImmutabilityGuardIntegrationTests
// proves the guard fires - this file proves PromoteAsync only ever touches Status).
//
// A second real tenancy.Users row is created per test run (and deleted in teardown) since the
// shared dev seed data provides only one user, and maker-checker's "different approver" case
// genuinely needs two.

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Mapping;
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

/// <summary>Real-database tests for <see cref="EfPromotionService"/> - maker-checker, promotion
/// history, and rollback.</summary>
public class PromotionServiceIntegrationTests : IAsyncLifetime
{
    /// <summary>The workflow this test run's rows belong to.</summary>
    private Guid _workflowId;

    /// <summary>A second real <c>tenancy.Users</c> id, distinct from <see cref="TestSupport.DevUserId"/>: the fixed Test Main Checker (nothing is inserted).</summary>
    private Guid _secondUserId;

    /// <summary>Inserts a fresh, real <c>registry.WorkflowDefinitions</c> row; the second user for this test run's maker-checker cases is the fixed Test Main Checker.</summary>
    public async Task InitializeAsync()
    {
        _workflowId = Guid.NewGuid();
        await FixedTestData.EnsureAsync();
        _secondUserId = FixedTestData.Users.MainChecker;

        // The promotion tests that promote an HttpApi request node need the connector catalog to hold the HttpApi 'request' operation, which the
        // Agent Runner (not a migration) registers at start. Arrange it here (idempotent; a no-op when a Runner or an earlier suite created it)
        // so these tests pass on any migrated database, whatever ran before them.
        await ConnectorCatalogTestSeed.EnsureHttpApiRequestOperationAsync(TestSupport.ConnectionString);

        await using var context = TestSupport.BuildContext();

        // maker-checker's "different approver" case uses the fixed Test Main Checker: a genuinely different, real user id that satisfies the AuthorId/ApproverId -> tenancy.Users FK.

        context.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = _workflowId,
            TenantId = new TenantId(TestSupport.DevTenantId),
            Name = $"IT-Promo-{_workflowId:N}",
            CreatedBy = TestSupport.DevUserId,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
    }

    /// <summary>Deletes every row this test run created, in FK-safe order (the second user is a fixed user and stays).</summary>
    public async Task DisposeAsync()
    {
        await using var context = TestSupport.BuildContext();
        var versionIds = await context.WorkflowVersions.Where(v => v.WorkflowId == _workflowId).Select(v => v.WorkflowVersionId).ToListAsync();
        context.CredentialScopeDeclarations.RemoveRange(context.CredentialScopeDeclarations.Where(d => versionIds.Contains(d.WorkflowVersionId)));
        await context.SaveChangesAsync();
        context.PromotionHistory.RemoveRange(context.PromotionHistory.Where(h => h.WorkflowId == _workflowId));
        context.WorkflowPromotions.RemoveRange(context.WorkflowPromotions.Where(p => p.WorkflowId == _workflowId));
        context.WorkflowVersions.RemoveRange(context.WorkflowVersions.Where(v => v.WorkflowId == _workflowId));
        await context.SaveChangesAsync();

        context.WorkflowDefinitions.RemoveRange(context.WorkflowDefinitions.Where(d => d.WorkflowId == _workflowId));
        await context.SaveChangesAsync();
    }

    /// <summary>Saves a minimal single-node draft version authored by <paramref name="authorId"/>.</summary>
    private async Task<WorkflowVersionId> SaveDraftAsync(WorkflowRegistryDbContext context, string discriminant, Guid authorId)
    {
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);
        var graph = new WorkflowGraphDocument(
            "start",
            new[] { new GraphNode("start", "terminal", null, new Dictionary<string, string> { ["tag"] = discriminant }) },
            Array.Empty<GraphEdge>());
        return await store.SaveDraftAsync(new WorkflowId(_workflowId), graph, new UserId(authorId));
    }

    /// <summary>Builds an <see cref="EfPromotionService"/> acting as <see cref="TestSupport.DevTenantId"/>,
    /// under the given (or a maker-checker-requiring default) policy.</summary>
    private static EfPromotionService BuildService(WorkflowRegistryDbContext context, IPromotionPolicyProvider? policyProvider = null) =>
        new(
            context,
            policyProvider ?? new AlwaysRequireMakerCheckerPolicyProvider(),
            new FixedAccessor(TestSupport.DevTenantId),
            new LoggingDomainEventPublisher(NullLogger<LoggingDomainEventPublisher>.Instance),
            TimeProvider.System,
            TestSupport.PinResolver());

    /// <summary>Promoting with an approver different from the author succeeds and flips the
    /// version's status to Promoted.</summary>
    [Fact]
    public async Task PromoteAsync_WithDifferentApproverThanAuthor_Succeeds()
    {
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveDraftAsync(context, "v1", TestSupport.DevUserId);
        var service = BuildService(context);

        await service.PromoteAsync(versionId, EnvironmentName.Dev, new UserId(_secondUserId));

        var promotion = await context.WorkflowPromotions.SingleAsync(p => p.WorkflowId == _workflowId && p.Environment == "Dev");
        Assert.Equal(versionId.Value, promotion.PromotedVersionId);

        var version = await context.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == versionId.Value);
        Assert.Equal("Promoted", version.Status);
    }

    /// <summary>
    /// With the seeded configuration, anyone can put their own version in Dev without waiting for a
    /// colleague, even in a tenant whose policy requires separation. Uses the real provider, because
    /// the rule lives in ref.EnvironmentCodes, and fakes here once hid a real provider bug.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_ToDev_ByTheAuthor_Succeeds_EvenWhenPolicyRequiresSeparation()
    {
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveDraftAsync(context, "v1", TestSupport.DevUserId);

        await BuildService(context, new EfPromotionPolicyProvider(context)).PromoteAsync(versionId, EnvironmentName.Dev, new UserId(TestSupport.DevUserId));

        var promotion = await context.WorkflowPromotions.SingleAsync(p => p.WorkflowId == _workflowId && p.Environment == "Dev");
        Assert.Equal(versionId.Value, promotion.PromotedVersionId);
    }

    /// <summary>
    /// The rule comes from the database, per environment: changing the row changes the answer with no
    /// code involved. The change is made inside a transaction that is rolled back, so nothing else
    /// sharing this database ever sees it.
    /// </summary>
    [Fact]
    public async Task PolicyProvider_ReadsTheRulePerEnvironment_FromTheDatabase()
    {
        await using var context = TestSupport.BuildContext();
        var provider = new EfPromotionPolicyProvider(context);
        var tenant = TestSupport.DevTenantId;

        Assert.False(await provider.IsMakerCheckerRequiredAsync(tenant, "Dev"));
        Assert.True(await provider.IsMakerCheckerRequiredAsync(tenant, "Staging"));
        Assert.True(await provider.IsMakerCheckerRequiredAsync(tenant, "Prod"));
        Assert.True(await provider.IsMakerCheckerRequiredAsync(tenant, "NoSuchEnvironment")); // Unknown is reviewed, not exempt.

        await using var transaction = await context.Database.BeginTransactionAsync();
        await context.Database.ExecuteSqlRawAsync("UPDATE ref.EnvironmentCodes SET RequiresSeparateApprover = CASE WHEN EnvironmentCode = 'Dev' THEN 1 ELSE 0 END;");

        Assert.True(await provider.IsMakerCheckerRequiredAsync(tenant, "Dev"));
        Assert.False(await provider.IsMakerCheckerRequiredAsync(tenant, "Prod"));

        await transaction.RollbackAsync();
    }

    /// <summary>
    /// build-simple-approvals: a tenant that turned "Require a second person" off has no separation anywhere, whatever an environment asks for; the setting is read from
    /// tenancy.TenantApprovalSettings (the old registry.TenantPromotionPolicy is no longer read). The test holds the fixed Test Settings tenant (LockAsync through TestTenantHold) so no other suite reads
    /// the row while it changes, and the change is made inside a transaction that is rolled back.
    /// </summary>
    [Fact]
    public async Task PolicyProvider_TenantSettingOff_WinsOverTheEnvironment()
    {
        await using var hold = await TestTenantHold.AcquireAsync();
        await using var context = TestSupport.BuildContext();
        var tenant = FixedTestData.TestSettings;
        await using var transaction = await context.Database.BeginTransactionAsync();
        await context.Database.ExecuteSqlRawAsync(
            "DELETE FROM tenancy.TenantApprovalSettings WHERE TenantId = {0}; INSERT INTO tenancy.TenantApprovalSettings (TenantId, RequireSecondPerson) VALUES ({0}, 0);", tenant);

        var provider = new EfPromotionPolicyProvider(context);
        Assert.False(await provider.IsMakerCheckerRequiredAsync(tenant, "Prod"));
        Assert.False(await provider.IsSecondPersonRequiredAsync(tenant));

        await transaction.RollbackAsync();
    }

    /// <summary>
    /// build-simple-approvals: a tenant with no setting row requires a second person (fail closed), and the old per-tenant promotion value no longer decides anything (migration 0085 carried the old
    /// RequireMakerChecker over by seeding every tenant ON, so a tenant that had it off must switch the new setting off itself). Holds Test Settings; the change is rolled back.
    /// </summary>
    [Fact]
    public async Task PolicyProvider_NoSettingRow_RequiresASecondPerson_AndTheOldPolicyTableIsIgnored()
    {
        await using var hold = await TestTenantHold.AcquireAsync();
        await using var context = TestSupport.BuildContext();
        var tenant = FixedTestData.TestSettings;
        await using var transaction = await context.Database.BeginTransactionAsync();
        await context.Database.ExecuteSqlRawAsync(
            "DELETE FROM tenancy.TenantApprovalSettings WHERE TenantId = {0}; DELETE FROM registry.TenantPromotionPolicy WHERE TenantId = {0}; INSERT INTO registry.TenantPromotionPolicy (TenantId, RequireMakerChecker) VALUES ({0}, 0);", tenant);

        var provider = new EfPromotionPolicyProvider(context);
        Assert.True(await provider.IsSecondPersonRequiredAsync(tenant));
        Assert.True(await provider.IsMakerCheckerRequiredAsync(tenant, "Prod"));

        await transaction.RollbackAsync();
    }

    /// <summary>
    /// build-simple-approvals: the author promotes their own version to Prod when the tenant setting is off, and the request is marked self-approved; with the setting on the same promotion is refused
    /// and nothing is marked.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_ByTheAuthor_FollowsTheTenantSetting_AndMarksSelfApproval()
    {
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveDraftAsync(context, "self", TestSupport.DevUserId);
        var tenant = TestSupport.DevTenantId;
        EfPromotionService Service(IPromotionPolicyProvider policy, AgentPlatform.AgentCatalog.Domain.Rules.SelfApprovalNote note) =>
            new(context, policy, new FixedAccessor(tenant), new LoggingDomainEventPublisher(NullLogger<LoggingDomainEventPublisher>.Instance), TimeProvider.System, TestSupport.PinResolver(), note);

        var requiredNote = new AgentPlatform.AgentCatalog.Domain.Rules.SelfApprovalNote();
        await Assert.ThrowsAsync<MakerCheckerViolationException>(() => Service(new AlwaysRequireMakerCheckerPolicyProvider(), requiredNote).PromoteAsync(versionId, EnvironmentName.Prod, new UserId(TestSupport.DevUserId)));
        Assert.False(requiredNote.IsSelfApproved);

        var offNote = new AgentPlatform.AgentCatalog.Domain.Rules.SelfApprovalNote();
        await Service(new SettingOffPolicyProvider(), offNote).PromoteAsync(versionId, EnvironmentName.Prod, new UserId(TestSupport.DevUserId));
        Assert.True(offNote.IsSelfApproved);
        Assert.Equal("Promoted", (await context.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == versionId.Value)).Status);
    }

    /// <summary>
    /// build-simple-approvals (revision 1, Q3): the REAL <see cref="EfPromotionPolicyProvider"/> feeds PromoteAsync, with the tenant setting as data. With no setting row (the held tenant is reset to
    /// that state) the author is refused and nothing is marked or changed; with the row at RequireSecondPerson = 0 the author promotes and the request is marked self-approved.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Hold Test Settings (LockAsync) and save an author-owned draft in that tenant.
    /// 2. No row: the author's Prod promotion is refused (maker-checker), the note stays unmarked, the version stays Draft.
    /// 3. Insert the row with 0 (the pattern of the provider tests above), promote as the same author: it succeeds and the note says self-approved.
    /// 4. Remove the row again in a finally (the hold's reset does too).
    /// </remarks>
    [Fact]
    public async Task PromoteAsync_RealProvider_NoRowRefusesTheAuthor_AndRowOffAllowsAndMarks()
    {
        await using var hold = await TestTenantHold.AcquireAsync();
        var tenant = FixedTestData.TestSettings;
        var author = hold.NextUser(tenant);
        var workflowId = Guid.NewGuid();
        await using var context = TestSupport.BuildContext(tenant);
        context.WorkflowDefinitions.Add(new WorkflowDefinitionRecord { WorkflowId = workflowId, TenantId = new TenantId(tenant), Name = $"tst-IT-Self-{workflowId:N}", CreatedBy = author, CreatedAt = DateTime.UtcNow });
        await context.SaveChangesAsync();
        var graph = new WorkflowGraphDocument("start", new[] { new GraphNode("start", "terminal", null, new Dictionary<string, string> { ["tag"] = "real" }) }, Array.Empty<GraphEdge>());
        var versionId = await new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System).SaveDraftAsync(new WorkflowId(workflowId), graph, new UserId(author));
        EfPromotionService Service(AgentPlatform.AgentCatalog.Domain.Rules.SelfApprovalNote note) =>
            new(context, new EfPromotionPolicyProvider(context), new FixedAccessor(tenant), new LoggingDomainEventPublisher(NullLogger<LoggingDomainEventPublisher>.Instance), TimeProvider.System, TestSupport.PinResolver(), note);

        var refusedNote = new AgentPlatform.AgentCatalog.Domain.Rules.SelfApprovalNote();
        await Assert.ThrowsAsync<MakerCheckerViolationException>(() => Service(refusedNote).PromoteAsync(versionId, EnvironmentName.Prod, new UserId(author)));
        Assert.False(refusedNote.IsSelfApproved);
        Assert.Equal("Draft", (await context.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == versionId.Value)).Status);

        try
        {
            await context.Database.ExecuteSqlRawAsync("DELETE FROM tenancy.TenantApprovalSettings WHERE TenantId = {0}; INSERT INTO tenancy.TenantApprovalSettings (TenantId, RequireSecondPerson) VALUES ({0}, 0);", tenant);
            var offNote = new AgentPlatform.AgentCatalog.Domain.Rules.SelfApprovalNote();

            await Service(offNote).PromoteAsync(versionId, EnvironmentName.Prod, new UserId(author));

            Assert.True(offNote.IsSelfApproved);
            Assert.Equal("Promoted", (await context.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == versionId.Value)).Status);
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync("DELETE FROM tenancy.TenantApprovalSettings WHERE TenantId = {0};", tenant);
        }
    }

    /// <summary>A provider standing for a tenant that turned "Require a second person" off: no separation anywhere and the setting reads off.</summary>
    private sealed class SettingOffPolicyProvider : IPromotionPolicyProvider
    {
        /// <inheritdoc/>
        public Task<bool> IsMakerCheckerRequiredAsync(Guid tenantId, string environmentCode, CancellationToken cancellationToken = default) => Task.FromResult(false);

        /// <inheritdoc/>
        public Task<bool> IsSecondPersonRequiredAsync(Guid tenantId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    /// <summary>Saves a graph and returns its version, for the promotion-check tests below.</summary>
    private async Task<WorkflowVersionId> SaveGraphAsync(WorkflowRegistryDbContext context, WorkflowGraphDocument graph) =>
        await new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System)
            .SaveDraftAsync(new WorkflowId(_workflowId), graph, new UserId(TestSupport.DevUserId));

    /// <summary>
    /// Promotion refuses a graph Studio would call invalid, because autosave stores those and the
    /// endpoint can be called directly. A refused promotion changes nothing, and the error names every
    /// problem so one pass can fix them all.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_RefusesAnInvalidGraph_NamingEveryProblem_AndWritesNothing()
    {
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveGraphAsync(context, new WorkflowGraphDocument(
            "http",
            new[]
            {
                new GraphNode("http", "toolkit.http", "Fetch rate", new Dictionary<string, string>()),
                new GraphNode("odd", "a.node.type.added.later", null, new Dictionary<string, string>()),
            },
            new[] { new GraphEdge("e1", "http", "odd", AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always) }));

        var refused = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() =>
            BuildService(context).PromoteAsync(versionId, EnvironmentName.Dev, new UserId(_secondUserId)));

        Assert.Equal(new[] { "MISSING_REQUIRED_PROPERTY", "NO_TERMINAL_NODE", "UNKNOWN_NODE_TYPE" }, refused.Issues.Select(i => i.Code).OrderBy(c => c, StringComparer.Ordinal));
        Assert.Contains("'Fetch rate' is missing 'Url'", refused.Message);
        Assert.False(await context.WorkflowPromotions.AnyAsync(p => p.WorkflowId == _workflowId));
    }

    /// <summary>A loop with no way out is refused; an escape edge, a for-each, or a MaxIterations cap each make it acceptable.</summary>
    [Theory]
    [InlineData(false, null, "transform.set", true)]
    [InlineData(true, null, "transform.set", false)]
    [InlineData(false, "3", "transform.set", false)]
    [InlineData(false, "0", "transform.set", true)]
    [InlineData(false, null, "loop.foreach", false)]
    public async Task PromoteAsync_ChecksThatEveryLoopHasAWayOut(bool escapeEdge, string? maxIterations, string loopNodeType, bool refused)
    {
        var properties = new Dictionary<string, string> { ["Fields"] = "a = 1" };
        if (maxIterations is not null)
        {
            properties["MaxIterations"] = maxIterations;
        }

        var condition = escapeEdge ? AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.OnFailure : AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always;
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveGraphAsync(context, new WorkflowGraphDocument(
            "a",
            new[]
            {
                new GraphNode("a", loopNodeType, null, properties),
                new GraphNode("b", "transform.set", null, new Dictionary<string, string> { ["Fields"] = "b = 1" }),
                new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
            },
            new[]
            {
                new GraphEdge("e1", "a", "b", AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always),
                new GraphEdge("e2", "b", "a", AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always),
                new GraphEdge("e3", "b", "end", condition),
            }));
        var service = BuildService(context);

        if (refused)
        {
            var thrown = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => service.PromoteAsync(versionId, EnvironmentName.Dev, new UserId(_secondUserId)));
            Assert.Equal("CYCLE_NO_EXIT", Assert.Single(thrown.Issues).Code);
        }
        else
        {
            await service.PromoteAsync(versionId, EnvironmentName.Dev, new UserId(_secondUserId));
        }
    }

    /// <summary>
    /// Typing a scope name doesn't grant it: a scope must be on the database's allowed list. Without this,
    /// promotion would declare whatever an author asked for, and the Broker would then authorize it.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_RefusesACredentialScopeNotOnTheAllowedList()
    {
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveGraphAsync(context, new WorkflowGraphDocument(
            "http",
            new[]
            {
                new GraphNode("http", "toolkit.http", null, new Dictionary<string, string> { ["Url"] = "https://a.test", ["ScopeName"] = "admin" }),
                new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
            },
            new[] { new GraphEdge("e1", "http", "end", AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always) }));

        var refused = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() =>
            BuildService(context).PromoteAsync(versionId, EnvironmentName.Dev, new UserId(_secondUserId)));

        Assert.Equal("SCOPE_NOT_ALLOWED", Assert.Single(refused.Issues).Code);
        Assert.False(await context.CredentialScopeDeclarations.AnyAsync(d => d.WorkflowVersionId == versionId.Value));
    }

    /// <summary>
    /// Rollback must stay available in an emergency, even to a version today's rules would refuse:
    /// it returns to what was already running. The history is seeded directly, because promotion
    /// itself would refuse this version.
    /// </summary>
    [Fact]
    public async Task RollbackAsync_IsNotBlockedByThePromotionCheck()
    {
        await using var context = TestSupport.BuildContext();
        var retired = await SaveGraphAsync(context, new WorkflowGraphDocument(
            "old",
            new[] { new GraphNode("old", "a.retired.node.type", null, new Dictionary<string, string>()) },
            Array.Empty<GraphEdge>()));
        var current = await SaveDraftAsync(context, "v2", TestSupport.DevUserId);
        context.WorkflowPromotions.Add(new WorkflowPromotionRecord { WorkflowId = _workflowId, Environment = "Dev", PromotedVersionId = current.Value, PromotedAt = DateTime.UtcNow });
        context.PromotionHistory.Add(new PromotionHistoryRecord
        {
            PromotionHistoryId = Guid.NewGuid(),
            WorkflowId = _workflowId,
            Environment = "Dev",
            FromVersionId = retired.Value,
            ToVersionId = current.Value,
            PerformedBy = _secondUserId,
            Action = "Promote",
            PerformedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();

        await BuildService(context).RollbackAsync(new WorkflowId(_workflowId), EnvironmentName.Dev, new UserId(_secondUserId));

        var promotion = await context.WorkflowPromotions.SingleAsync(p => p.WorkflowId == _workflowId && p.Environment == "Dev");
        Assert.Equal(retired.Value, promotion.PromotedVersionId);
    }

    /// <summary>Rolling Dev back to your own version doesn't need a colleague either.</summary>
    [Fact]
    public async Task RollbackAsync_InDev_ByTheAuthor_Succeeds()
    {
        await using var context = TestSupport.BuildContext();
        var firstVersionId = await SaveDraftAsync(context, "v1", TestSupport.DevUserId);
        var secondVersionId = await SaveDraftAsync(context, "v2", TestSupport.DevUserId);
        var service = BuildService(context, new EfPromotionPolicyProvider(context));
        var author = new UserId(TestSupport.DevUserId);
        await service.PromoteAsync(firstVersionId, EnvironmentName.Dev, author);
        await service.PromoteAsync(secondVersionId, EnvironmentName.Dev, author);

        await service.RollbackAsync(new WorkflowId(_workflowId), EnvironmentName.Dev, author);

        var promotion = await context.WorkflowPromotions.SingleAsync(p => p.WorkflowId == _workflowId && p.Environment == "Dev");
        Assert.Equal(firstVersionId.Value, promotion.PromotedVersionId);
    }

    /// <summary>A version having reached Dev is no approval: Staging and Prod still need someone other than its author.</summary>
    [Theory]
    [InlineData("Staging")]
    [InlineData("Prod")]
    public async Task PromoteAsync_ToAHigherEnvironment_ByTheAuthor_IsRefused_AfterDevWasAllowed(string environment)
    {
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveDraftAsync(context, "v1", TestSupport.DevUserId);
        var service = BuildService(context, new EfPromotionPolicyProvider(context));
        await service.PromoteAsync(versionId, EnvironmentName.Dev, new UserId(TestSupport.DevUserId));

        await Assert.ThrowsAsync<MakerCheckerViolationException>(() =>
            service.PromoteAsync(versionId, new EnvironmentName(environment), new UserId(TestSupport.DevUserId)));

        Assert.False(await context.WorkflowPromotions.AnyAsync(p => p.WorkflowId == _workflowId && p.Environment == environment));

        await service.PromoteAsync(versionId, new EnvironmentName(environment), new UserId(_secondUserId));
        Assert.True(await context.WorkflowPromotions.AnyAsync(p => p.WorkflowId == _workflowId && p.Environment == environment));
    }

    /// <summary>Promoting to a higher environment with the same user as both author and approver is
    /// rejected server-side, and leaves the version's status untouched.</summary>
    [Fact]
    public async Task PromoteAsync_WithSameApproverAsAuthor_ThrowsMakerCheckerViolation()
    {
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveDraftAsync(context, "v1", TestSupport.DevUserId);
        var service = BuildService(context);

        await Assert.ThrowsAsync<MakerCheckerViolationException>(() =>
            service.PromoteAsync(versionId, EnvironmentName.Staging, new UserId(TestSupport.DevUserId)));

        var version = await context.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == versionId.Value);
        Assert.Equal("Draft", version.Status);
    }

    /// <summary>When the tenant's policy does not require maker-checker separation, the same user
    /// may author and approve a promotion.</summary>
    [Fact]
    public async Task PromoteAsync_WhenTenantPolicyDoesNotRequireMakerChecker_AllowsSameUser()
    {
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveDraftAsync(context, "v1", TestSupport.DevUserId);
        var service = BuildService(context, new NeverRequireMakerCheckerPolicyProvider());

        await service.PromoteAsync(versionId, EnvironmentName.Dev, new UserId(TestSupport.DevUserId));

        var version = await context.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == versionId.Value);
        Assert.Equal("Promoted", version.Status);
    }

    /// <summary>A successful promotion records one immutable <c>PromotionHistory</c> row naming
    /// the approver and the promoted-to version, with no prior version for a first-ever promotion.</summary>
    [Fact]
    public async Task PromoteAsync_RecordsAnImmutablePromotionHistoryEntry()
    {
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveDraftAsync(context, "v1", TestSupport.DevUserId);
        var service = BuildService(context);

        await service.PromoteAsync(versionId, EnvironmentName.Dev, new UserId(_secondUserId));

        var history = await context.PromotionHistory.SingleAsync(h => h.WorkflowId == _workflowId);
        Assert.Null(history.FromVersionId);
        Assert.Equal(versionId.Value, history.ToVersionId);
        Assert.Equal("Promote", history.Action);
        Assert.Equal(_secondUserId, history.PerformedBy);
    }

    /// <summary>Rolling back after two promotions reverts the environment's pointer to the first
    /// version and records a Rollback history entry naming both versions.</summary>
    [Fact]
    public async Task RollbackAsync_AfterTwoPromotions_RevertsToTheFirstVersion()
    {
        await using var context = TestSupport.BuildContext();
        var firstVersionId = await SaveDraftAsync(context, "v1", TestSupport.DevUserId);
        var secondVersionId = await SaveDraftAsync(context, "v2", TestSupport.DevUserId);
        var service = BuildService(context);

        await service.PromoteAsync(firstVersionId, EnvironmentName.Dev, new UserId(_secondUserId));
        await service.PromoteAsync(secondVersionId, EnvironmentName.Dev, new UserId(_secondUserId));

        await service.RollbackAsync(new WorkflowId(_workflowId), EnvironmentName.Dev, new UserId(_secondUserId));

        var promotion = await context.WorkflowPromotions.SingleAsync(p => p.WorkflowId == _workflowId && p.Environment == "Dev");
        Assert.Equal(firstVersionId.Value, promotion.PromotedVersionId);

        var rollbackHistory = await context.PromotionHistory
            .Where(h => h.WorkflowId == _workflowId && h.Action == "Rollback")
            .SingleAsync();
        Assert.Equal(secondVersionId.Value, rollbackHistory.FromVersionId);
        Assert.Equal(firstVersionId.Value, rollbackHistory.ToVersionId);
    }

    /// <summary>Rolling back after only one promotion ever occurred has no prior version to
    /// revert to, and throws.</summary>
    [Fact]
    public async Task RollbackAsync_WithNoPriorPromotion_ThrowsNoRollbackTarget()
    {
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveDraftAsync(context, "v1", TestSupport.DevUserId);
        var service = BuildService(context);

        // Only one promotion has ever happened - there is no version before it to roll back to.
        await service.PromoteAsync(versionId, EnvironmentName.Dev, new UserId(_secondUserId));

        await Assert.ThrowsAsync<NoRollbackTargetException>(() =>
            service.RollbackAsync(new WorkflowId(_workflowId), EnvironmentName.Dev, new UserId(_secondUserId)));
    }

    /// <summary>Rolling back an environment that was never promoted to at all throws.</summary>
    [Fact]
    public async Task RollbackAsync_WithNoPromotionAtAll_ThrowsNoRollbackTarget()
    {
        await using var context = TestSupport.BuildContext();
        var service = BuildService(context);

        await Assert.ThrowsAsync<NoRollbackTargetException>(() =>
            service.RollbackAsync(new WorkflowId(_workflowId), EnvironmentName.Dev, new UserId(_secondUserId)));
    }

    /// <summary>
    /// A caller in another tenant cannot roll back this tenant's workflow, and learns nothing about
    /// it. Promotion tables carry no tenant column, so without an owner check on the definition a
    /// valid token from any tenant could move another tenant's live version.
    /// </summary>
    [Fact]
    public async Task RollbackAsync_FromAnotherTenant_IsRefused_AndChangesNothing()
    {
        WorkflowVersionId secondVersionId;
        await using (var owner = TestSupport.BuildContext())
        {
            var firstVersionId = await SaveDraftAsync(owner, "v1", TestSupport.DevUserId);
            secondVersionId = await SaveDraftAsync(owner, "v2", TestSupport.DevUserId);
            var ownerService = BuildService(owner);
            await ownerService.PromoteAsync(firstVersionId, EnvironmentName.Dev, new UserId(_secondUserId));
            await ownerService.PromoteAsync(secondVersionId, EnvironmentName.Dev, new UserId(_secondUserId));
        }

        var otherTenantId = Guid.NewGuid();
        await using (var attacker = TestSupport.BuildContext(otherTenantId))
        {
            var attackerService = new EfPromotionService(
                attacker,
                new NeverRequireMakerCheckerPolicyProvider(),
                new FixedAccessor(otherTenantId),
                new LoggingDomainEventPublisher(NullLogger<LoggingDomainEventPublisher>.Instance),
                TimeProvider.System,
                TestSupport.PinResolver());

            await Assert.ThrowsAsync<NoRollbackTargetException>(() =>
                attackerService.RollbackAsync(new WorkflowId(_workflowId), EnvironmentName.Dev, new UserId(_secondUserId)));
        }

        await using var check = TestSupport.BuildContext();
        var promotion = await check.WorkflowPromotions.SingleAsync(p => p.WorkflowId == _workflowId && p.Environment == "Dev");
        Assert.Equal(secondVersionId.Value, promotion.PromotedVersionId);
        Assert.False(await check.PromotionHistory.AnyAsync(h => h.WorkflowId == _workflowId && h.Action == "Rollback"));
    }

    /// <summary>
    /// Promoting declares the credential scopes the version's nodes need, with defaults spelled out
    /// and duplicates collapsed. The Credential Broker refuses any scope not declared, and nothing
    /// else writes these rows, so every HTTP node in a Studio-authored workflow was refused.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_DeclaresTheCredentialScopesItsNodesUse()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);
        // Every node is a promotable HttpApi request node: promotion refuses any other connector or operation (only HttpApi request has
        // a runtime). One node uses the default scope, one names "read", and a third repeats the default, so the declaration spells out
        // the defaults and collapses the duplicate.
        var graph = new WorkflowGraphDocument(
            "http",
            new[]
            {
                new GraphNode("http", "toolkit.http", null, new Dictionary<string, string> { ["Url"] = "https://a.test" }),
                new GraphNode("custom", "toolkit.http", null, new Dictionary<string, string> { ["ConnectorType"] = "HttpApi", ["ConnectorOperationKey"] = "request", ["Url"] = "https://b.test", ["ScopeName"] = "read" }),
                new GraphNode("again", "toolkit.http", null, new Dictionary<string, string> { ["Url"] = "https://d.test" }),
                new GraphNode("notify", "notify.webhook", null, new Dictionary<string, string> { ["WebhookUrl"] = "https://c.test", ["Message"] = "m" }),
                new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
            },
            new[]
            {
                new GraphEdge("e1", "http", "custom", AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always),
                new GraphEdge("e2", "custom", "again", AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always),
                new GraphEdge("e3", "again", "notify", AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always),
                new GraphEdge("e4", "notify", "end", AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always),
            });
        var versionId = await store.SaveDraftAsync(new WorkflowId(_workflowId), graph, new UserId(TestSupport.DevUserId));

        // HttpApi/read isn't seeded, so allow it for this test only.
        await context.Database.ExecuteSqlRawAsync("INSERT INTO registry.AllowedCredentialScopes (TargetType, ScopeName) SELECT 'HttpApi', 'read' WHERE NOT EXISTS (SELECT 1 FROM registry.AllowedCredentialScopes WHERE TargetType = 'HttpApi' AND ScopeName = 'read');");
        try
        {
            await BuildService(context).PromoteAsync(versionId, EnvironmentName.Dev, new UserId(_secondUserId));
        }
        finally
        {
            await context.Database.ExecuteSqlRawAsync("DELETE FROM registry.AllowedCredentialScopes WHERE TargetType = 'HttpApi' AND ScopeName = 'read';");
        }

        await using var check = TestSupport.BuildContext();
        var declared = await check.CredentialScopeDeclarations
            .Where(d => d.WorkflowVersionId == versionId.Value)
            .Select(d => d.TargetType + "/" + d.ScopeName)
            .ToListAsync();
        Assert.Equal(new[] { "HttpApi/invoke", "HttpApi/read" }.OrderBy(d => d, StringComparer.Ordinal), declared.OrderBy(d => d, StringComparer.Ordinal));
    }

    /// <summary>
    /// Promotion refuses a toolkit node whose effective operation is not exactly HttpApi request, even when the catalog says that
    /// operation is Available (another connector's operation), because the run has no runtime for it.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_RefusesAnAvailableOperationOfAnotherConnector()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);
        var customConnector = "ScopeDemo" + Guid.NewGuid().ToString("N")[..8];
        await using var seedContext = TestSupport.BuildContext();
        await seedContext.Database.ExecuteSqlRawAsync(
            @"INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source)
              VALUES (NEWID(), {0}, N'Scope demo', N'1.0.0', N'Test', N'Builtin');
              INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Status, Source)
              VALUES ({0}, N'fetch', N'Fetch', N'Test', N'Available.', N'{{""type"":""object""}}', N'{{""type"":""object""}}', N'Read', N'Available', N'Builtin');",
            customConnector);
        try
        {
            var graph = new WorkflowGraphDocument(
                "custom",
                new[]
                {
                    new GraphNode("custom", "toolkit.http", null, new Dictionary<string, string> { ["ConnectorType"] = customConnector, ["ConnectorOperationKey"] = "fetch" }),
                    new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
                },
                new[] { new GraphEdge("e1", "custom", "end", AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always) });
            var versionId = await store.SaveDraftAsync(new WorkflowId(_workflowId), graph, new UserId(TestSupport.DevUserId));

            var refused = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() =>
                BuildService(context).PromoteAsync(versionId, EnvironmentName.Dev, new UserId(_secondUserId)));

            Assert.Contains(refused.Issues, i => i.Code == "OPERATION_NOT_AVAILABLE" && i.NodeId == "custom");
        }
        finally
        {
            await seedContext.Database.ExecuteSqlRawAsync(
                "DELETE FROM connectors.ConnectorOperations WHERE ConnectorType = {0}; DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType = {0};", customConnector);
        }
    }

    /// <summary>
    /// Migration 0047: a toolkit node that names an internal (engine-only) operation is refused by promotion with OPERATION_NOT_AVAILABLE,
    /// and the same refusal appears in the draft readiness check, even though the catalog calls the operation Available.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_RefusesAnInternalOperation_AndReadinessReportsIt()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);
        var customConnector = "IntOp" + Guid.NewGuid().ToString("N")[..8];
        await using var seedContext = TestSupport.BuildContext();
        await seedContext.Database.ExecuteSqlRawAsync(
            @"INSERT INTO connectors.ConnectorRegistry (ConnectorId, ConnectorType, DisplayName, Version, EngineType, Source)
              VALUES (NEWID(), {0}, N'Internal demo', N'1.0.0', N'Test', N'Builtin');
              INSERT INTO connectors.ConnectorOperations (ConnectorType, OperationKey, DisplayName, Category, Description, InputSchema, OutputSchema, SideEffect, Status, Source, IsInternal)
              VALUES ({0}, N'engine_op', N'Engine', N'Test', N'Internal.', N'{{""type"":""object""}}', N'{{""type"":""object""}}', N'Read', N'Available', N'Builtin', 1);",
            customConnector);
        try
        {
            var graph = new WorkflowGraphDocument(
                "custom",
                new[]
                {
                    new GraphNode("custom", "toolkit.http", null, new Dictionary<string, string> { ["ConnectorType"] = customConnector, ["ConnectorOperationKey"] = "engine_op" }),
                    new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
                },
                new[] { new GraphEdge("e1", "custom", "end", AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always) });
            var versionId = await store.SaveDraftAsync(new WorkflowId(_workflowId), graph, new UserId(TestSupport.DevUserId));

            var refused = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() =>
                BuildService(context).PromoteAsync(versionId, EnvironmentName.Dev, new UserId(_secondUserId)));

            Assert.Contains(refused.Issues, i => i.Code == "OPERATION_NOT_AVAILABLE" && i.NodeId == "custom");
        }
        finally
        {
            await seedContext.Database.ExecuteSqlRawAsync(
                "DELETE FROM connectors.ConnectorOperations WHERE ConnectorType = {0}; DELETE FROM connectors.ConnectorRegistry WHERE ConnectorType = {0};", customConnector);
        }
    }

    /// <summary>Fixed-tenant <see cref="ITenantContextAccessor"/> double for these tests.</summary>
    private sealed class FixedAccessor : AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor
    {
        /// <summary>Creates the double, fixing <see cref="Current"/> to <paramref name="tenantId"/>.</summary>
        public FixedAccessor(Guid tenantId) => Current = new TenantId(tenantId);

        /// <inheritdoc />
        public TenantId Current { get; }
    }

    /// <summary><see cref="IPromotionPolicyProvider"/> double that always requires maker-checker separation.</summary>
    private sealed class AlwaysRequireMakerCheckerPolicyProvider : IPromotionPolicyProvider
    {
        /// <inheritdoc />
        public Task<bool> IsMakerCheckerRequiredAsync(Guid tenantId, string environmentCode, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    /// <summary><see cref="IPromotionPolicyProvider"/> double that never requires maker-checker separation.</summary>
    private sealed class NeverRequireMakerCheckerPolicyProvider : IPromotionPolicyProvider
    {
        /// <inheritdoc />
        public Task<bool> IsMakerCheckerRequiredAsync(Guid tenantId, string environmentCode, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}
