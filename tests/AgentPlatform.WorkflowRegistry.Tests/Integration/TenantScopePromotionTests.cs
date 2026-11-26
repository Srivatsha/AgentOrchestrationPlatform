// File: TenantScopePromotionTests.cs
// [DB] build-browser-connection-wizard A3, the promotion side: the REAL promotion service (EfPromotionService over PromotionReadiness) on the real test database builds its allowed credential
// scopes from the platform list (registry.AllowedCredentialScopes) AND the workflow's OWN tenant's rows of security.TenantCredentialScopes (migration 0065), never another tenant's.
// An agent.invoke node pins an agent version whose tool carries a Browser credential pair (a stub resolver supplies the pin; the toolkit-node lookup stays the real one); the scope is
// then unregistered (SCOPE_NOT_ALLOWED), registered by the workflow's tenant (promoted, and declared), or registered only by another tenant (SCOPE_NOT_ALLOWED).

using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Mapping;
using AgentPlatform.WorkflowRegistry.Application.Models;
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

/// <summary>Promotion with tenant-registered credential scopes.</summary>
public sealed class TenantScopePromotionTests : IAsyncLifetime
{
    private readonly Guid _workflowId = Guid.NewGuid();
    private readonly Guid _approverId = Guid.NewGuid();
    private readonly List<(Guid Tenant, string Scope)> _scopeRows = new();
    private readonly List<Guid> _extraTenants = new();

    /// <summary>Creates the workflow definition and the approver user.</summary>
    public async Task InitializeAsync()
    {
        await using var context = TestSupport.BuildContext();
        await context.Database.ExecuteSqlInterpolatedAsync($@"
            INSERT INTO tenancy.Users (UserId, Email, IdentityProviderSubject, DisplayName, CreatedAt)
            VALUES ({_approverId}, {$"it-{_approverId:N}@agentplatform.local"}, {$"it-idp|{_approverId:N}"}, 'IT Approver', SYSUTCDATETIME())");
        context.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = _workflowId,
            TenantId = new TenantId(TestSupport.DevTenantId),
            Name = $"IT-TenantScope-{_workflowId:N}",
            CreatedBy = TestSupport.DevUserId,
            CreatedAt = DateTime.UtcNow,
        });
        await context.SaveChangesAsync();
    }

    /// <summary>Removes every row this class created, in FK-safe order.</summary>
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
        foreach (var (tenant, scope) in _scopeRows)
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM security.TenantCredentialScopes WHERE TenantId = {tenant} AND ScopeName = {scope}");
        }

        foreach (var tenant in _extraTenants)
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM tenancy.Tenants WHERE TenantId = {tenant}");
        }

        await context.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM tenancy.Users WHERE UserId = {_approverId}");
    }

    private async Task RegisterScopeAsync(Guid tenant, string scope)
    {
        await using var context = TestSupport.BuildContext();
        await context.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO security.TenantCredentialScopes (TenantId, TargetType, ScopeName, CreatedBy) VALUES ({tenant}, N'Browser', {scope}, {TestSupport.DevUserId})");
        _scopeRows.Add((tenant, scope));
    }

    private async Task<Guid> NewOtherTenantAsync()
    {
        var tenant = Guid.NewGuid();
        await using var context = TestSupport.BuildContext();
        await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion) VALUES ({tenant}, {"TenantScopePromotion " + tenant:N}, 'US')");
        _extraTenants.Add(tenant);
        return tenant;
    }

    private async Task<(WorkflowVersionId Version, IAgentPinResolver Resolver)> DraftWithBrowserToolAsync(WorkflowRegistryDbContext context, string scope)
    {
        var agent = Guid.NewGuid();
        var agentVersion = Guid.NewGuid();
        var graph = new WorkflowGraphDocument(
            "a",
            new[]
            {
                new GraphNode("a", "agent.invoke", "Agent", new Dictionary<string, string> { ["AgentId"] = agent.ToString(), ["AgentVersionId"] = agentVersion.ToString() }),
                new GraphNode("end", "terminal", null, new Dictionary<string, string>()),
            },
            new[] { new GraphEdge("e", "a", "end", AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always) });
        var version = await new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System)
            .SaveDraftAsync(new WorkflowId(_workflowId), graph, new UserId(TestSupport.DevUserId));
        var pin = new ResolvedAgentPin(agentVersion, agent, true, false, new[] { new ResolvedToolPin(Guid.NewGuid(), "browse", true, "Browser", scope) });
        return (version, new StubResolver(pin));
    }

    private static EfPromotionService Service(WorkflowRegistryDbContext context, IAgentPinResolver resolver) =>
        new(context, new RequireSeparation(), new Fixed(TestSupport.DevTenantId), new LoggingDomainEventPublisher(NullLogger<LoggingDomainEventPublisher>.Instance), TimeProvider.System, resolver);

    /// <summary>An unregistered Browser scope is refused: typing a scope name does not grant it.</summary>
    [Fact]
    public async Task UnregisteredScope_IsRefused()
    {
        await using var context = TestSupport.BuildContext();
        var (version, resolver) = await DraftWithBrowserToolAsync(context, "u" + Guid.NewGuid().ToString("N")[..12]);

        var refused = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => Service(context, resolver).PromoteAsync(version, EnvironmentName.Dev, new UserId(_approverId)));

        Assert.Contains(refused.Issues, i => i.Code == "SCOPE_NOT_ALLOWED");
    }

    /// <summary>A scope the workflow's own tenant registered is allowed and is declared on the promoted version.</summary>
    [Fact]
    public async Task ScopeRegisteredByTheWorkflowsTenant_IsPromotedAndDeclared()
    {
        var scope = "o" + Guid.NewGuid().ToString("N")[..12];
        await RegisterScopeAsync(TestSupport.DevTenantId, scope);
        await using var context = TestSupport.BuildContext();
        var (version, resolver) = await DraftWithBrowserToolAsync(context, scope);

        await Service(context, resolver).PromoteAsync(version, EnvironmentName.Dev, new UserId(_approverId));

        await using var check = TestSupport.BuildContext();
        var declared = await check.CredentialScopeDeclarations.Where(d => d.WorkflowVersionId == version.Value).Select(d => d.TargetType + "/" + d.ScopeName).ToListAsync();
        Assert.Equal(new[] { "Browser/" + scope }, declared);
    }

    /// <summary>A scope only ANOTHER tenant registered is refused for this tenant's workflow.</summary>
    [Fact]
    public async Task ScopeRegisteredOnlyByAnotherTenant_IsRefused()
    {
        var scope = "x" + Guid.NewGuid().ToString("N")[..12];
        await RegisterScopeAsync(await NewOtherTenantAsync(), scope);
        await using var context = TestSupport.BuildContext();
        var (version, resolver) = await DraftWithBrowserToolAsync(context, scope);

        var refused = await Assert.ThrowsAsync<WorkflowVersionNotPromotableException>(() => Service(context, resolver).PromoteAsync(version, EnvironmentName.Dev, new UserId(_approverId)));

        Assert.Contains(refused.Issues, i => i.Code == "SCOPE_NOT_ALLOWED");
    }

    private sealed class StubResolver : IAgentPinResolver
    {
        private readonly ResolvedAgentPin _pin;
        private readonly IAgentPinResolver _real = TestSupport.PinResolver();

        public StubResolver(ResolvedAgentPin pin) => _pin = pin;

        public Task<IReadOnlyDictionary<Guid, ResolvedAgentPin>> ResolveAsync(Guid tenantId, IReadOnlyCollection<Guid> agentVersionIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, ResolvedAgentPin>>(agentVersionIds.Contains(_pin.AgentVersionId) ? new Dictionary<Guid, ResolvedAgentPin> { [_pin.AgentVersionId] = _pin } : new Dictionary<Guid, ResolvedAgentPin>());

        public Task<IReadOnlyDictionary<string, ToolkitNodeAvailability>> ResolveToolkitNodesAsync(WorkflowGraphDocument graph, CancellationToken cancellationToken) =>
            _real.ResolveToolkitNodesAsync(graph, cancellationToken);

        public Task<IReadOnlyDictionary<Guid, ResolvedToolPin>> ResolveToolVersionsAsync(Guid tenantId, IReadOnlyCollection<Guid> toolVersionIds, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, ResolvedToolPin>>(new Dictionary<Guid, ResolvedToolPin>());
    }

    private sealed class Fixed : AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor
    {
        public Fixed(Guid tenantId) => Current = new TenantId(tenantId);

        public TenantId Current { get; }
    }

    private sealed class RequireSeparation : IPromotionPolicyProvider
    {
        public Task<bool> IsMakerCheckerRequiredAsync(Guid tenantId, string environmentCode, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }
}
