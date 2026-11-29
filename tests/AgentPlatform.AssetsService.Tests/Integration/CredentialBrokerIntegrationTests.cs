// File: CredentialBrokerIntegrationTests.cs
// THE mandatory real-implementation proof for this chunk's Definition of Done: "GetCredentialAsync
// is covered by a real integration test against an actually-running Credential Broker process
// through this chunk's own ICredentialBrokerClient - not an in-process reference to the Broker's
// assembly, and not only a fake substituted in test setup." Composes the real AssetReaderService,
// the real EfAssetStore against the real assets.Assets table, and the real HttpCredentialBrokerClient
// against a real, separately-started AgentPlatform.CredentialBroker.Api process - never a fake
// standing in for any of them, per architect.md 6a (the exact trap that shipped
// EfPromotionPolicyProvider broken in Tier 2).

namespace AgentPlatform.AssetsService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.AssetsService.Application.Interfaces;
using AgentPlatform.AssetsService.Application.Services;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Infrastructure.ExternalServices;
using AgentPlatform.AssetsService.Infrastructure.Persistence;
using AgentPlatform.AssetsService.Tests.TestSupport;

using Xunit;

[Collection(CredentialBrokerCollection.Name)]
public sealed class CredentialBrokerIntegrationTests : IAsyncLifetime
{
    private TestTenantHold _hold = null!;

    /// <summary>Takes the exclusive hold on the Test Settings tenant for this test (strips persona grants, purges leftovers).</summary>
    /// <returns>A task that completes when the locks are held.</returns>
    public async Task InitializeAsync() => _hold = await TestTenantHold.AcquireAsync(withOther: false);

    /// <summary>Releases the hold: purges the workflow, run, approval and asset rows this test made and lets the lock reset restore the fixed state.</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    public async Task DisposeAsync() => await _hold.DisposeAsync();

    private readonly CredentialBrokerProcessFixture _credentialBroker;

    /// <summary>Creates the test class with the collection-shared real Credential Broker process fixture every test method's own checkout needs.</summary>
    /// <param name="credentialBroker">The real, separately-started Credential Broker process this run's checkout is issued against.</param>
    public CredentialBrokerIntegrationTests(CredentialBrokerProcessFixture credentialBroker)
    {
        _credentialBroker = credentialBroker;
    }

    /// <summary>Builds a real <see cref="ICredentialBrokerClient"/> (<see cref="HttpCredentialBrokerClient"/>) pointed at the fixture's real, running Broker process - never a fake.</summary>
    private ICredentialBrokerClient BuildRealBrokerClient() =>
        new HttpCredentialBrokerClient(
            new HttpClient(new BrokerTestTokenHandler()) { BaseAddress = new Uri(_credentialBroker.BaseAddress) },
            NullLogger<HttpCredentialBrokerClient>.Instance);

    /// <summary>Seeds the real prerequisites a real Broker checkout's own policy evaluation needs: a tenant, a quota row, a workflow version, and (when <paramref name="declareScope"/>) a CredentialScopeDeclaration authorizing the scope this test's Credential-typed asset points at.</summary>
    private static async Task<(Guid TenantId, Guid RunId, Guid WorkflowVersionId)> SeedRealRunAsync(bool declareScope, string targetType, string scopeName)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"AssetsService IT Broker {Guid.NewGuid():N}");
        await TestSupport.SeedTenantQuotaAsync(connection, tenantId);
        var workflowVersionId = await TestSupport.SeedWorkflowVersionAsync(connection, tenantId, $"AssetsService IT Broker Workflow {Guid.NewGuid():N}");

        if (declareScope)
        {
            await TestSupport.SeedCredentialScopeDeclarationAsync(connection, workflowVersionId, targetType, scopeName);
        }

        var runId = Guid.NewGuid();
        await TestSupport.SeedRunHistoryAsync(connection, runId, tenantId, workflowVersionId);

        return (tenantId, runId, workflowVersionId);
    }

    [Fact]
    public async Task GetCredentialAsync_RealBrokerAllows_ReturnsRealIssuedLease()
    {
        const string targetType = "server-tcp";
        const string scopeName = "connect";

        var (tenantId, runId, _) = await SeedRealRunAsync(declareScope: true, targetType, scopeName);

        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await TestSupport.SeedCredentialAssetAsync(connection, tenantId, null, "db-conn", targetType, scopeName);

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var reader = new AssetReaderService(new EfAssetStore(db), BuildRealBrokerClient(), db.TenantContextAccessor, NullLogger<AssetReaderService>.Instance);

        var lease = await reader.GetCredentialAsync("db-conn", null, runId);

        Assert.NotEqual(Guid.Empty, lease.LeaseId);
        Assert.Equal(runId, lease.RunId);
        Assert.Equal(targetType, lease.Scope.TargetType);
        Assert.Equal(scopeName, lease.Scope.ScopeName);
        Assert.True(lease.ExpiresAt > lease.IssuedAt);
    }

    [Fact]
    public async Task GetCredentialAsync_ScopeNotDeclared_RealBrokerDeniesCheckout_FailClosed()
    {
        const string targetType = "server-tcp";
        const string scopeName = "connect";

        var (tenantId, runId, _) = await SeedRealRunAsync(declareScope: false, targetType, scopeName);

        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await TestSupport.SeedCredentialAssetAsync(connection, tenantId, null, "db-conn", targetType, scopeName);

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var reader = new AssetReaderService(new EfAssetStore(db), BuildRealBrokerClient(), db.TenantContextAccessor, NullLogger<AssetReaderService>.Instance);

        await Assert.ThrowsAsync<CredentialCheckoutDeniedException>(() => reader.GetCredentialAsync("db-conn", null, runId));
    }

    [Fact]
    public async Task GetCredentialAsync_RunIdNotActuallyRunning_RealBrokerDeniesCheckout()
    {
        const string targetType = "server-tcp";
        const string scopeName = "connect";

        var (tenantId, _, _) = await SeedRealRunAsync(declareScope: true, targetType, scopeName);

        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await TestSupport.SeedCredentialAssetAsync(connection, tenantId, null, "db-conn", targetType, scopeName);

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var reader = new AssetReaderService(new EfAssetStore(db), BuildRealBrokerClient(), db.TenantContextAccessor, NullLogger<AssetReaderService>.Instance);

        // A RunId that was never seeded into execution.RunHistory at all - the real Broker's own
        // IPolicyEvaluator must deny, not treat an unknown run as implicitly trusted.
        var neverRunId = Guid.NewGuid();

        await Assert.ThrowsAsync<CredentialCheckoutDeniedException>(() => reader.GetCredentialAsync("db-conn", null, neverRunId));
    }
}
