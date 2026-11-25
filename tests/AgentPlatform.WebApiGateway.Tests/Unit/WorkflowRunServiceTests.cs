// File: WorkflowRunServiceTests.cs
// Unit tests for WorkflowRunService against fakes for all five ports it composes - per this
// chunk's own Definition of Done ("Controller tests use a fake IWorkflowRunService; a separate
// integration test suite hits a real test database and a real DTF task hub"), the service itself
// is unit-tested here with zero ASP.NET Core, EF Core, or DurableTask.Core in the loop; the real
// composition is proven separately in Integration/WorkflowRunServiceIntegrationTests.cs.

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Services;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Unit tests for <see cref="WorkflowRunService"/> - see this file's own header.</summary>
public sealed class WorkflowRunServiceTests
{
    /// <summary>Builds a WorkflowRunService over five fresh fakes (one per composed port) for one test case, returning the fakes so the test can script and inspect them.</summary>
    /// <param name="environment">The environment the service should report itself as serving; defaults to Dev.</param>
    private static (WorkflowRunService Service, FakePromotedWorkflowVersionResolver Resolver, FakeRunQuotaGuard Quota, FakeWorkflowRunRepository Repository, FakeWorkflowRunDispatcher Dispatcher, FakeWorkflowRunReader Reader) Build(EnvironmentName? environment = null)
    {
        var resolver = new FakePromotedWorkflowVersionResolver();
        var quota = new FakeRunQuotaGuard();
        var repository = new FakeWorkflowRunRepository();
        var dispatcher = new FakeWorkflowRunDispatcher();
        var reader = new FakeWorkflowRunReader();

        var service = new WorkflowRunService(
            resolver, quota, new FakeRunStartGate(), repository, dispatcher, reader,
            environment ?? EnvironmentName.Dev,
            NullLogger<WorkflowRunService>.Instance);

        return (service, resolver, quota, repository, dispatcher, reader);
    }

    /// <summary>
    /// Reconciling happens before the run-start lock, never inside it. Its status writes carry their
    /// own transaction under XACT_ABORT, so a failure inside the lock would abort the lock's transaction
    /// and leave the count and insert unprotected.
    /// </summary>
    [Fact]
    public async Task StartRunAsync_ReconcilesBeforeEnteringTheGate()
    {
        var quota = new FakeRunQuotaGuard();
        var gate = new FakeRunStartGate();
        var reconcilesWhenEntering = -1;
        gate.OnEnter = () => reconcilesWhenEntering = quota.ReconcileCalls;
        var service = new WorkflowRunService(
            new FakePromotedWorkflowVersionResolver(), quota, gate, new FakeWorkflowRunRepository(), new FakeWorkflowRunDispatcher(), new FakeWorkflowRunReader(),
            EnvironmentName.Dev, NullLogger<WorkflowRunService>.Instance);

        await service.StartRunAsync(new StartRunRequest(new WorkflowId(Guid.NewGuid()), "{}"), new TenantId(Guid.NewGuid()));

        Assert.Equal(1, reconcilesWhenEntering);
    }

    /// <summary>Verifies a successful start persists a Queued run row, dispatches it, and returns the new run id.</summary>
    [Fact]
    public async Task StartRunAsync_HappyPath_PersistsQueuedRun_ThenDispatches_ThenReturnsRunId()
    {
        var (service, resolver, _, repository, dispatcher, _) = Build();
        var tenantId = new TenantId(Guid.NewGuid());
        var request = new StartRunRequest(new WorkflowId(Guid.NewGuid()), "{\"x\":1}");

        var runId = await service.StartRunAsync(request, tenantId);

        Assert.Single(repository.Inserted);
        Assert.Equal(runId, repository.Inserted[0].Run.RunId);
        Assert.Equal(tenantId, repository.Inserted[0].Run.TenantId);
        Assert.Equal(resolver.ResultVersion, repository.Inserted[0].Run.WorkflowVersionId);
        Assert.Equal("{\"x\":1}", repository.Inserted[0].InputPayloadJson);

        Assert.Single(dispatcher.Dispatched);
        Assert.Equal(runId, dispatcher.Dispatched[0].RunId);
    }

    /// <summary>Verifies the version resolver is called with this API instance's configured environment, never one derived from the request.</summary>
    [Fact]
    public async Task StartRunAsync_ResolvesVersionForConfiguredEnvironment_NeverAcceptsOneFromTheRequest()
    {
        var (service, resolver, _, _, _, _) = Build(EnvironmentName.Prod);
        var request = new StartRunRequest(new WorkflowId(Guid.NewGuid()), "{}");

        await service.StartRunAsync(request, new TenantId(Guid.NewGuid()));

        Assert.Equal(EnvironmentName.Prod, resolver.LastCall!.Value.Environment);
    }

    /// <summary>Verifies a WorkflowNotPromotedException from the resolver propagates, and neither the repository nor the dispatcher is ever called.</summary>
    [Fact]
    public async Task StartRunAsync_WorkflowNotPromoted_PropagatesException_NeverPersistsOrDispatches()
    {
        var (service, resolver, _, repository, dispatcher, _) = Build();
        resolver.ThrowNotPromoted = true;

        await Assert.ThrowsAsync<WorkflowNotPromotedException>(() =>
            service.StartRunAsync(new StartRunRequest(new WorkflowId(Guid.NewGuid()), "{}"), new TenantId(Guid.NewGuid())));

        Assert.Empty(repository.Inserted);
        Assert.Empty(dispatcher.Dispatched);
    }

    /// <summary>Verifies a RunQuotaExceededException from the quota guard propagates, and neither the repository nor the dispatcher is ever called.</summary>
    [Fact]
    public async Task StartRunAsync_QuotaExceeded_PropagatesException_NeverPersistsOrDispatches()
    {
        var (service, _, quota, repository, dispatcher, _) = Build();
        quota.ThrowQuotaExceeded = true;

        await Assert.ThrowsAsync<RunQuotaExceededException>(() =>
            service.StartRunAsync(new StartRunRequest(new WorkflowId(Guid.NewGuid()), "{}"), new TenantId(Guid.NewGuid())));

        Assert.Empty(repository.Inserted);
        Assert.Empty(dispatcher.Dispatched);
    }

    /// <summary>Verifies promotion resolution (Step 1) runs before the quota check (Step 2): when both would fail, the caller sees WorkflowNotPromotedException and the quota guard is never even called.</summary>
    [Fact]
    public async Task StartRunAsync_ChecksQuota_AfterResolvingPromotion_NotBefore()
    {
        // Ordering matters: component-technical-specification.md §3's Steps place promotion
        // resolution (Step 1) before the quota check (Step 2) - a caller should learn "there's
        // nothing to run" before "you're out of capacity" when both are true.
        var (service, resolver, quota, _, _, _) = Build();
        resolver.ThrowNotPromoted = true;
        quota.ThrowQuotaExceeded = true;

        var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            service.StartRunAsync(new StartRunRequest(new WorkflowId(Guid.NewGuid()), "{}"), new TenantId(Guid.NewGuid())));

        Assert.IsType<WorkflowNotPromotedException>(ex);
        Assert.Null(quota.LastTenantId);
    }

    /// <summary>Verifies GetRunAsync simply delegates to the injected IWorkflowRunReader and returns its result unchanged.</summary>
    [Fact]
    public async Task GetRunAsync_DelegatesToReader()
    {
        var (service, _, _, _, _, reader) = Build();
        var runId = RunId.New();
        var tenantId = new TenantId(Guid.NewGuid());
        reader.ResultSummary = new RunSummary(runId, Domain.Enums.RunStatus.Running, new WorkflowVersionId(Guid.NewGuid()), DateTime.UtcNow, null, null);

        var result = await service.GetRunAsync(runId, tenantId);

        Assert.Equal(reader.ResultSummary, result);
    }

    /// <summary>
    /// The cancel/dispatch race, first half: a cancel request recorded after the run row exists but before
    /// dispatch claims it stops the dispatch - nothing is handed to the task hub.
    /// </summary>
    [Fact]
    public async Task StartRunAsync_CancelRequestedBeforeTheClaim_DoesNotDispatch()
    {
        var (service, _, _, repository, dispatcher, _) = Build();
        repository.AfterInsert = run => repository.CancellationRequests[run.RunId.Value] = (new UserId(Guid.NewGuid()), "too late to start");

        await service.StartRunAsync(new StartRunRequest(new WorkflowId(Guid.NewGuid()), "{}"), new TenantId(Guid.NewGuid()));

        Assert.Empty(dispatcher.Dispatched);
    }

    /// <summary>
    /// The race, second half: a cancel request that arrives while the instance is being created (so the
    /// canceller found no instance to signal) is delivered by the starter's post-dispatch re-check.
    /// </summary>
    [Fact]
    public async Task StartRunAsync_CancelRequestedDuringDispatch_SignalsTheNewInstance()
    {
        var (service, _, _, repository, dispatcher, _) = Build();
        dispatcher.OnDispatch = runId => repository.CancellationRequests[runId.Value] = (new UserId(Guid.NewGuid()), null);

        var runId = await service.StartRunAsync(new StartRunRequest(new WorkflowId(Guid.NewGuid()), "{}"), new TenantId(Guid.NewGuid()));

        Assert.Single(dispatcher.Dispatched);
        Assert.Equal(new[] { runId }, dispatcher.CancelRaised);
    }

    /// <summary>Run again: the request's source run id is stored on the new run row.</summary>
    [Fact]
    public async Task StartRunAsync_WithASourceRun_LinksTheNewRunToIt()
    {
        var (service, _, _, repository, _, _) = Build();
        var source = Guid.NewGuid();

        await service.StartRunAsync(new StartRunRequest(new WorkflowId(Guid.NewGuid()), "{}", source), new TenantId(Guid.NewGuid()));

        Assert.Equal(source, repository.Inserted.Single().Run.RerunOfRunId);
    }

    /// <summary>A recording pre-dispatch contributor: notes what the repository and dispatcher held when it ran, optionally throws.</summary>
    private sealed class RecordingContributor : IRunPreDispatchContributor
    {
        private readonly Func<int> _inserted;
        private readonly Func<int> _dispatched;

        public RecordingContributor(Func<int> inserted, Func<int> dispatched)
        {
            _inserted = inserted;
            _dispatched = dispatched;
        }

        public Exception? Throw { get; init; }

        public List<(RunPreDispatchContext Context, int InsertedAtCall, int DispatchedAtCall)> Calls { get; } = new();

        public Task BeforeDispatchAsync(RunPreDispatchContext context, CancellationToken cancellationToken)
        {
            Calls.Add((context, _inserted(), _dispatched()));
            return Throw is null ? Task.CompletedTask : throw Throw;
        }
    }

    /// <summary>build-queue-consumer QC26: the pre-dispatch contributor runs after the run row is inserted and BEFORE the run is dispatched, with the run's ids; the run is then dispatched.</summary>
    [Fact]
    public async Task StartRunAsync_PreDispatchContributor_RunsAfterInsert_BeforeDispatch()
    {
        var (service, _, _, repository, dispatcher, _) = Build();
        var contributor = new RecordingContributor(() => repository.Inserted.Count, () => dispatcher.Dispatched.Count);
        var workflow = new WorkflowId(Guid.NewGuid());
        var tenant = new TenantId(Guid.NewGuid());

        var runId = await service.StartRunAsync(new StartRunRequest(workflow, "{}", PreDispatch: contributor), tenant);

        var call = Assert.Single(contributor.Calls);
        Assert.Equal((1, 0), (call.InsertedAtCall, call.DispatchedAtCall));
        Assert.Equal((tenant.Value, runId.Value, workflow.Value), (call.Context.TenantId, call.Context.RunId, call.Context.WorkflowId));
        Assert.Single(dispatcher.Dispatched);
    }

    /// <summary>build-queue-consumer QC28/QC31: when the contributor throws, the still-Queued run is cancelled, nothing is dispatched, and the original exception reaches the caller.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartRunAsync_PreDispatchContributorThrows_CancelsTheQueuedRun_NeverDispatches(bool refused)
    {
        var (service, _, _, repository, dispatcher, _) = Build();
        Exception fault = refused ? new RunPreDispatchRefusedException("ATTACHMENT_GRANT_REFUSED") : new RunPreDispatchDeferredException("AUDIT_UNAVAILABLE");
        var contributor = new RecordingContributor(() => repository.Inserted.Count, () => dispatcher.Dispatched.Count) { Throw = fault };

        var thrown = await Assert.ThrowsAnyAsync<Exception>(() => service.StartRunAsync(new StartRunRequest(new WorkflowId(Guid.NewGuid()), "{}", PreDispatch: contributor), new TenantId(Guid.NewGuid())));

        Assert.Same(fault, thrown);
        Assert.Empty(dispatcher.Dispatched);
        Assert.Equal(RunStatus.Cancelled, repository.Inserted.Single().Run.Status);
    }

    /// <summary>Every start without a contributor (the HTTP routes, cron, webhook, rerun) behaves exactly as before: no hook call, dispatched.</summary>
    [Fact]
    public async Task StartRunAsync_WithoutContributor_DispatchesAsBefore()
    {
        var (service, _, _, _, dispatcher, _) = Build();

        await service.StartRunAsync(new StartRunRequest(new WorkflowId(Guid.NewGuid()), "{}"), new TenantId(Guid.NewGuid()));

        Assert.Single(dispatcher.Dispatched);
    }
}
