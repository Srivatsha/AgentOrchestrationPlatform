// File: MultiTenancyRunQuotaGuardTests.cs
// Pins the quota guard's denial path: a persisted run status only moves when someone reads the
// run, so without the guard's re-check a finished scheduled or webhook run would hold its quota
// slot forever and a tenant would eventually be refused every new run. Uses the real
// DtfReconcilingWorkflowRunReader over the hand-written fakes, so the reconciliation exercised
// here is the production one.

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Application.Models;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.Entities;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using QuotaTenantId = AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Tests for <see cref="MultiTenancyRunQuotaGuard"/>'s capacity decision.</summary>
public sealed class MultiTenancyRunQuotaGuardTests
{
    /// <summary>A quota service allowing a fixed number of active runs; only the run-capacity check is used.</summary>
    private sealed class FixedQuotaService(int maxActiveRuns) : ITenantQuotaService
    {
        /// <inheritdoc />
        public Task<TenantQuota> GetQuotaAsync(QuotaTenantId tenantId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> HasActiveRunCapacityAsync(QuotaTenantId tenantId, int currentActiveRunCount, CancellationToken cancellationToken = default) =>
            Task.FromResult(currentActiveRunCount < maxActiveRuns);

        /// <inheritdoc />
        public Task<bool> HasDailyTokenBudgetAsync(QuotaTenantId tenantId, long tokensConsumedToday, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        /// <inheritdoc />
        public Task<bool> HasCredentialLeaseCapacityAsync(QuotaTenantId tenantId, int leasesIssuedInLastHour, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>Builds the guard over the real reconciling reader, with one persisted Queued run already filling a quota of one.</summary>
    private static async Task<(MultiTenancyRunQuotaGuard Guard, FakeWorkflowRunRepository Repository, TenantId Tenant)> GuardAtQuotaAsync(RunStatus? engineStatus)
    {
        var tenant = new TenantId(Guid.NewGuid());
        var repository = new FakeWorkflowRunRepository { CountFromStore = true };
        await repository.InsertAsync(new WorkflowRun(RunId.New(), tenant, new WorkflowVersionId(Guid.NewGuid()), triggerId: null), "{}");

        var dispatcher = new FakeWorkflowRunDispatcher { StatusToReturn = (engineStatus, null) };
        var reader = new DtfReconcilingWorkflowRunReader(repository, dispatcher, new FakeRunListStore(), NullLogger<DtfReconcilingWorkflowRunReader>.Instance);
        var guard = new MultiTenancyRunQuotaGuard(repository, new FixedQuotaService(1), reader, new RunReconcileThrottle(TimeProvider.System), NullLogger<MultiTenancyRunQuotaGuard>.Instance);

        return (guard, repository, tenant);
    }

    /// <summary>A run the engine finished but nobody read must free its slot instead of causing a refusal.</summary>
    [Fact]
    public async Task EnsureCapacityAsync_WhenAtQuotaOnlyBecauseOfAnUnreadFinishedRun_Allows()
    {
        var (guard, repository, tenant) = await GuardAtQuotaAsync(RunStatus.Completed);

        await guard.ReconcileIfAtCapacityAsync(tenant);
        await guard.EnsureCapacityAsync(tenant);

        Assert.Equal(RunStatus.Completed, Assert.Single(repository.Updated).Run.Status);
    }

    /// <summary>Retrying at quota must not repeat the reconcile on every attempt: only the first of two quick refusals reads the engine.</summary>
    [Fact]
    public async Task EnsureCapacityAsync_RefusedTwiceInQuickSuccession_ReconcilesOnce()
    {
        var tenant = new TenantId(Guid.NewGuid());
        var repository = new FakeWorkflowRunRepository { CountFromStore = true };
        await repository.InsertAsync(new WorkflowRun(RunId.New(), tenant, new WorkflowVersionId(Guid.NewGuid()), triggerId: null), "{}");
        var reader = new CountingRunReader();
        var guard = new MultiTenancyRunQuotaGuard(repository, new FixedQuotaService(1), reader, new RunReconcileThrottle(TimeProvider.System), NullLogger<MultiTenancyRunQuotaGuard>.Instance);

        await guard.ReconcileIfAtCapacityAsync(tenant);
        await guard.ReconcileIfAtCapacityAsync(tenant);

        Assert.Equal(1, reader.Reads);
    }

    /// <summary>A reader that counts reads and never changes a run's status.</summary>
    private sealed class CountingRunReader : IWorkflowRunReader
    {
        /// <summary>How many reconciling reads happened.</summary>
        public int Reads { get; private set; }

        /// <inheritdoc />
        public Task<AgentPlatform.WebApiGateway.Application.Dtos.RunSummary> GetAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult<AgentPlatform.WebApiGateway.Application.Dtos.RunSummary>(null!);
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<AgentPlatform.WebApiGateway.Application.Dtos.RunSummary>> ListAsync(TenantId tenantId, AgentPlatform.WebApiGateway.Application.Dtos.RunListFilter filter, int pageSize, int offset, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    /// <summary>A run still in flight really does hold its slot, so the tenant is still refused.</summary>
    [Fact]
    public async Task EnsureCapacityAsync_WhenAtQuotaWithARunStillInFlight_Refuses()
    {
        var (guard, _, tenant) = await GuardAtQuotaAsync(RunStatus.Running);
        await guard.ReconcileIfAtCapacityAsync(tenant);

        await Assert.ThrowsAsync<RunQuotaExceededException>(() => guard.EnsureCapacityAsync(tenant));
    }

    /// <summary>A row the engine has no record of cannot be declared finished from here, so it stays counted rather than being guessed away.</summary>
    [Fact]
    public async Task EnsureCapacityAsync_WhenAtQuotaWithARunTheEngineDoesNotKnow_Refuses()
    {
        var (guard, _, tenant) = await GuardAtQuotaAsync(engineStatus: null);
        await guard.ReconcileIfAtCapacityAsync(tenant);

        await Assert.ThrowsAsync<RunQuotaExceededException>(() => guard.EnsureCapacityAsync(tenant));
    }
}
