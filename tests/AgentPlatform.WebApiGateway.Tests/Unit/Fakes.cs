// File: Fakes.cs
// Hand-written test doubles for every port WorkflowRunService/DtfReconcilingWorkflowRunReader
// compose - matching this solution's existing convention (build-workflow-registry's own test
// suite uses hand-written fakes, not a mocking library) of exercising the real class against
// simple, inspectable doubles rather than a mock framework.

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Entities;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Tests.Unit;

/// <summary>Fake <see cref="IPromotedWorkflowVersionResolver"/> - returns a fixed version, or throws if configured to.</summary>
public sealed class FakePromotedWorkflowVersionResolver : IPromotedWorkflowVersionResolver
{
    /// <summary>The version this fake resolves to when <see cref="ThrowNotPromoted"/> is false.</summary>
    public WorkflowVersionId? ResultVersion { get; set; } = new WorkflowVersionId(Guid.NewGuid());
    /// <summary>When true, the next resolve call throws <see cref="WorkflowNotPromotedException"/> instead of returning <see cref="ResultVersion"/>.</summary>
    public bool ThrowNotPromoted { get; set; }
    /// <summary>The (workflowId, environment) pair the most recent call was made with, for assertions.</summary>
    public (WorkflowId WorkflowId, EnvironmentName Environment)? LastCall { get; private set; }

    /// <summary>Records the call and returns the scripted result or exception.</summary>
    public Task<WorkflowVersionId> ResolvePromotedVersionAsync(WorkflowId workflowId, EnvironmentName environment, CancellationToken cancellationToken = default)
    {
        LastCall = (workflowId, environment);
        if (ThrowNotPromoted)
        {
            throw new WorkflowNotPromotedException(workflowId.ToString(), environment.ToString());
        }

        return Task.FromResult(ResultVersion!.Value);
    }
}

/// <summary>Fake <see cref="IRunQuotaGuard"/> - allows, or throws if configured to.</summary>
public sealed class FakeRunQuotaGuard : IRunQuotaGuard
{
    /// <summary>When true, the next capacity check throws <see cref="RunQuotaExceededException"/>.</summary>
    public bool ThrowQuotaExceeded { get; set; }
    /// <summary>The tenant the most recent call was made with, for assertions.</summary>
    public TenantId? LastTenantId { get; private set; }

    /// <summary>How many calls asked for a reconcile, for asserting it happens before the gate.</summary>
    public int ReconcileCalls { get; private set; }

    /// <summary>Records the call.</summary>
    public Task ReconcileIfAtCapacityAsync(TenantId tenantId, CancellationToken cancellationToken = default)
    {
        ReconcileCalls++;
        return Task.CompletedTask;
    }

    /// <summary>Records the call and either succeeds or throws the scripted exception.</summary>
    public Task EnsureCapacityAsync(TenantId tenantId, CancellationToken cancellationToken = default)
    {
        LastTenantId = tenantId;
        if (ThrowQuotaExceeded)
        {
            throw new RunQuotaExceededException(tenantId.ToString());
        }

        return Task.CompletedTask;
    }
}

/// <summary>Fake <see cref="IRunStartGate"/> - just runs the critical section.</summary>
public sealed class FakeRunStartGate : IRunStartGate
{
    /// <summary>Called on entering the gate, so a test can observe what already happened by then.</summary>
    public Action? OnEnter { get; set; }

    /// <summary>Runs <paramref name="critical"/> directly.</summary>
    public Task RunExclusiveAsync(TenantId tenantId, Func<Task> critical, CancellationToken cancellationToken = default)
    {
        OnEnter?.Invoke();
        return critical();
    }
}

/// <summary>Fake <see cref="IWorkflowRunRepository"/> - an in-memory store, inspectable by tests.</summary>
public sealed class FakeWorkflowRunRepository : IWorkflowRunRepository
{
    /// <summary>Every run inserted via <see cref="InsertAsync"/>, in call order.</summary>
    public List<(WorkflowRun Run, string InputPayloadJson)> Inserted { get; } = new();
    /// <summary>Every run updated via <see cref="UpdateStatusAsync"/>, in call order.</summary>
    public List<(WorkflowRun Run, string? OutputPayloadJson)> Updated { get; } = new();
    /// <summary>The value <see cref="CountActiveRunsAsync"/> returns.</summary>
    public int ActiveRunCountToReturn { get; set; }
    /// <summary>When true, <see cref="CountActiveRunsAsync"/> counts non-terminal runs in the backing store instead of returning <see cref="ActiveRunCountToReturn"/>.</summary>
    public bool CountFromStore { get; set; }
    /// <summary>The in-memory backing store, keyed by run id.</summary>
    private readonly Dictionary<Guid, WorkflowRun> _byId = new();

    /// <summary>Runs right after an insert, so a test can model a cancel request landing between the insert and the dispatch claim.</summary>
    public Action<WorkflowRun>? AfterInsert { get; set; }

    /// <summary>Records the inserted run in both <see cref="Inserted"/> and the backing store.</summary>
    public Task InsertAsync(WorkflowRun run, string inputPayloadJson, CancellationToken cancellationToken = default)
    {
        AfterInsert?.Invoke(run);
        Inserted.Add((run, inputPayloadJson));
        _byId[run.RunId.Value] = run;
        return Task.CompletedTask;
    }

    /// <summary>Looks up a run by id, scoped to the given tenant - mirrors the real repository's tenant-isolation contract.</summary>
    public Task<WorkflowRun?> GetByIdAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default)
    {
        if (_byId.TryGetValue(runId.Value, out var run) && run.TenantId.Value == tenantId.Value)
        {
            return Task.FromResult<WorkflowRun?>(run);
        }

        return Task.FromResult<WorkflowRun?>(null);
    }

    /// <summary>Records the updated run in both <see cref="Updated"/> and the backing store.</summary>
    public Task UpdateStatusAsync(WorkflowRun run, string? outputPayloadJson, CancellationToken cancellationToken = default)
    {
        Updated.Add((run, outputPayloadJson));
        _byId[run.RunId.Value] = run;
        return Task.CompletedTask;
    }

    /// <summary>Returns the scripted <see cref="ActiveRunCountToReturn"/> value, or the store's real count when <see cref="CountFromStore"/> is set.</summary>
    public Task<int> CountActiveRunsAsync(TenantId tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult(CountFromStore ? ActiveInStore(tenantId).Count() : ActiveRunCountToReturn);

    /// <summary>Lists the ids of the backing store's non-terminal runs for the given tenant.</summary>
    public Task<IReadOnlyList<RunId>> ListActiveRunIdsAsync(TenantId tenantId, int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<RunId>>(ActiveInStore(tenantId).Take(limit).Select(r => r.RunId).ToList());

    /// <summary>The backing store's non-terminal runs for the given tenant.</summary>
    private IEnumerable<WorkflowRun> ActiveInStore(TenantId tenantId) =>
        _byId.Values.Where(r => r.TenantId.Value == tenantId.Value
            && r.Status is not (RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled));

    /// <summary>Run ids with a recorded cancellation request, with who asked and why.</summary>
    public Dictionary<Guid, (UserId RequestedBy, string? Reason)> CancellationRequests { get; } = new();

    /// <summary>Mirrors the real conditional UPDATE: Queued becomes Dispatched unless a cancel request exists.</summary>
    public Task<bool> TryClaimForDispatchAsync(RunId runId, CancellationToken cancellationToken = default)
    {
        if (_byId.TryGetValue(runId.Value, out var run) && run.Status == RunStatus.Queued && !CancellationRequests.ContainsKey(runId.Value))
        {
            run.ReconcileObservedStatus(RunStatus.Dispatched, DateTime.UtcNow);
            return Task.FromResult(true);
        }

        return Task.FromResult(false);
    }

    /// <summary>Mirrors the real conditional UPDATE: a still-Queued run becomes Cancelled.</summary>
    public Task<bool> TryCancelQueuedAsync(RunId runId, DateTime atUtc, CancellationToken cancellationToken = default)
    {
        if (_byId.TryGetValue(runId.Value, out var run) && run.Status == RunStatus.Queued)
        {
            run.ReconcileObservedStatus(RunStatus.Cancelled, atUtc);
            return Task.FromResult(true);
        }

        return Task.FromResult(false);
    }

    /// <summary>Records a request; a repeat records nothing.</summary>
    public Task<bool> RecordCancellationRequestAsync(RunId runId, UserId requestedBy, string? reason, CancellationToken cancellationToken = default) =>
        Task.FromResult(CancellationRequests.TryAdd(runId.Value, (requestedBy, reason)));

    /// <summary>Whether a request was recorded.</summary>
    public Task<bool> IsCancellationRequestedAsync(RunId runId, CancellationToken cancellationToken = default) =>
        Task.FromResult(CancellationRequests.ContainsKey(runId.Value));

    /// <summary>The input stored for a run by <see cref="InsertAsync"/>, tenant-scoped.</summary>
    public Task<string?> GetInputPayloadAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Inserted.Where(i => i.Run.RunId.Value == runId.Value && i.Run.TenantId.Value == tenantId.Value).Select(i => (string?)i.InputPayloadJson).FirstOrDefault());
}

/// <summary>Fake <see cref="IRunListStore"/>: scripted rows and details.</summary>
public sealed class FakeRunListStore : IRunListStore
{
    /// <summary>The rows <see cref="ListAsync"/> returns.</summary>
    public IReadOnlyList<RunListRow> Rows { get; set; } = Array.Empty<RunListRow>();
    /// <summary>The details <see cref="GetDetailsAsync"/> returns.</summary>
    public RunDetails? Details { get; set; }
    /// <summary>The filter of the most recent list call, for assertions.</summary>
    public RunListFilter? LastFilter { get; private set; }

    /// <inheritdoc />
    public Task<IReadOnlyList<RunListRow>> ListAsync(TenantId tenantId, RunListFilter filter, int pageSize, int offset, CancellationToken cancellationToken = default)
    {
        LastFilter = filter;
        return Task.FromResult(Rows);
    }

    /// <inheritdoc />
    public Task<RunDetails?> GetDetailsAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default) => Task.FromResult(Details);
}

/// <summary>Fake <see cref="IWorkflowRunDispatcher"/> - records dispatch calls and returns a scripted status.</summary>
public sealed class FakeWorkflowRunDispatcher : IWorkflowRunDispatcher
{
    /// <summary>Every run dispatched via <see cref="DispatchAsync"/>, in call order.</summary>
    public List<(RunId RunId, WorkflowVersionId WorkflowVersionId, string InputPayloadJson)> Dispatched { get; } = new();
    /// <summary>The scripted status/output pair <see cref="GetStatusAsync"/> returns - defaults to Running/null.</summary>
    public (RunStatus? Status, string? OutputPayloadJson) StatusToReturn { get; set; } = (RunStatus.Running, null);

    /// <summary>Runs inside a dispatch, so a test can model a cancel request landing while the instance is being created.</summary>
    public Action<RunId>? OnDispatch { get; set; }

    /// <summary>Records the dispatched run without contacting a real Durable Task Framework instance.</summary>
    public Task DispatchAsync(RunId runId, WorkflowVersionId workflowVersionId, string inputPayloadJson, CancellationToken cancellationToken = default)
    {
        OnDispatch?.Invoke(runId);
        Dispatched.Add((runId, workflowVersionId, inputPayloadJson));
        return Task.CompletedTask;
    }

    /// <summary>Returns the scripted <see cref="StatusToReturn"/> value.</summary>
    public Task<(RunStatus? Status, string? OutputPayloadJson)> GetStatusAsync(RunId runId, CancellationToken cancellationToken = default)
    {
        StatusReadCount++;
        return Task.FromResult(StatusToReturn);
    }

    /// <summary>How many times <see cref="GetStatusAsync"/> was called.</summary>
    public int StatusReadCount { get; private set; }

    /// <summary>Run ids a cancel event was raised for.</summary>
    public List<RunId> CancelRaised { get; } = new();
    /// <summary>The value <see cref="TryRaiseCancelAsync"/> returns (false models "no orchestration instance yet").</summary>
    public bool InstanceExists { get; set; } = true;

    /// <summary>Records the raise.</summary>
    public Task<bool> TryRaiseCancelAsync(RunId runId, CancellationToken cancellationToken = default)
    {
        if (InstanceExists)
        {
            CancelRaised.Add(runId);
        }

        return Task.FromResult(InstanceExists);
    }
}

/// <summary>Fake <see cref="IWorkflowRunReader"/> - returns a scripted summary, or throws if configured to.</summary>
public sealed class FakeWorkflowRunReader : IWorkflowRunReader
{
    /// <summary>The summary this fake returns when <see cref="ThrowNotFound"/> is false.</summary>
    public RunSummary? ResultSummary { get; set; }
    /// <summary>When true, the next read throws <see cref="RunNotFoundException"/> instead of returning <see cref="ResultSummary"/>.</summary>
    public bool ThrowNotFound { get; set; }

    /// <summary>Returns the scripted result or exception.</summary>
    public Task<RunSummary> GetAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default)
    {
        if (ThrowNotFound)
        {
            throw new RunNotFoundException(runId.ToString());
        }

        return Task.FromResult(ResultSummary!);
    }

    /// <summary>The page <see cref="ListAsync"/> returns - defaults to empty so a test that only exercises <see cref="GetAsync"/> doesn't have to configure one.</summary>
    public IReadOnlyList<RunSummary> ListResult { get; set; } = Array.Empty<RunSummary>();

    /// <summary>The filter of the most recent list call, for assertions.</summary>
    public RunListFilter? LastFilter { get; private set; }

    /// <summary>Returns the scripted <see cref="ListResult"/>.</summary>
    public Task<IReadOnlyList<RunSummary>> ListAsync(TenantId tenantId, RunListFilter filter, int pageSize, int offset, CancellationToken cancellationToken = default)
    {
        LastFilter = filter;
        return Task.FromResult(ListResult);
    }
}

/// <summary>Fake <see cref="IWorkflowRunService"/> for controller-level tests.</summary>
public sealed class FakeWorkflowRunService : IWorkflowRunService
{
    /// <summary>The run id <see cref="StartRunAsync"/> returns when <see cref="StartException"/> is null.</summary>
    public RunId? StartResult { get; set; }
    /// <summary>When set, <see cref="StartRunAsync"/> faults with this exception instead of returning <see cref="StartResult"/>.</summary>
    public Exception? StartException { get; set; }
    /// <summary>The summary <see cref="GetRunAsync"/> returns when <see cref="GetException"/> is null.</summary>
    public RunSummary? GetResult { get; set; }
    /// <summary>When set, <see cref="GetRunAsync"/> faults with this exception instead of returning <see cref="GetResult"/>.</summary>
    public Exception? GetException { get; set; }
    /// <summary>The (request, tenantId) pair the most recent <see cref="StartRunAsync"/> call was made with, for assertions.</summary>
    public (StartRunRequest Request, TenantId TenantId)? LastStartCall { get; private set; }
    /// <summary>The (runId, tenantId) pair the most recent <see cref="GetRunAsync"/> call was made with, for assertions.</summary>
    public (RunId RunId, TenantId TenantId)? LastGetCall { get; private set; }

    /// <summary>Records the call and returns the scripted result or exception.</summary>
    public Task<RunId> StartRunAsync(StartRunRequest request, TenantId tenantId)
    {
        LastStartCall = (request, tenantId);
        return StartException is not null ? Task.FromException<RunId>(StartException) : Task.FromResult(StartResult!.Value);
    }

    /// <summary>Records the call and returns the scripted result or exception.</summary>
    public Task<RunSummary> GetRunAsync(RunId runId, TenantId tenantId)
    {
        LastGetCall = (runId, tenantId);
        return GetException is not null ? Task.FromException<RunSummary>(GetException) : Task.FromResult(GetResult!);
    }
}

/// <summary>Fake <see cref="IApprovalTaskService"/> for controller-level tests.</summary>
public sealed class FakeApprovalTaskService : IApprovalTaskService
{
    /// <summary>When set, <see cref="ResolveAsync"/> faults with this exception instead of completing successfully.</summary>
    public Exception? ResolveException { get; set; }
    /// <summary>The arguments the most recent <see cref="ResolveAsync"/> call was made with, for assertions.</summary>
    public (ApprovalTaskId TaskId, ApprovalDecision Decision, UserId Resolver, string? Comment)? LastCall { get; private set; }

    /// <summary>Records the call and either completes or throws the scripted exception.</summary>
    public Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment)
    {
        LastCall = (taskId, decision, resolver, comment);
        return ResolveException is not null ? Task.FromException(ResolveException) : Task.CompletedTask;
    }

    /// <summary>The ids <see cref="ListVisibleTaskIdsAsync"/> returns for the pending state.</summary>
    public IReadOnlyList<Guid> PendingIds { get; set; } = Array.Empty<Guid>();
    /// <summary>The ids <see cref="ListVisibleTaskIdsAsync"/> returns for the closed state.</summary>
    public IReadOnlyList<Guid> ClosedIds { get; set; } = Array.Empty<Guid>();

    /// <summary>Returns the scripted ids for the requested state.</summary>
    public Task<IReadOnlyList<Guid>> ListVisibleTaskIdsAsync(ApprovalListState state, int limit, CancellationToken cancellationToken = default) =>
        Task.FromResult(state == ApprovalListState.Pending ? PendingIds : ClosedIds);

    /// <summary>Every (state, page, pageSize) request made to <see cref="ListVisibleTaskIdsPageAsync"/>, for assertions.</summary>
    public List<(ApprovalListState State, int Page, int PageSize)> PageRequests { get; } = new();

    /// <summary>Returns one slice of the scripted ids for the requested state, with the full count as the total.</summary>
    public Task<ApprovalTaskIdPage> ListVisibleTaskIdsPageAsync(ApprovalListState state, int page, int pageSize, CancellationToken cancellationToken = default, ApprovalListFilterSpec? filter = null)
    {
        PageRequests.Add((state, page, pageSize));
        var all = state == ApprovalListState.Pending ? PendingIds : ClosedIds;
        return Task.FromResult(new ApprovalTaskIdPage(all.Skip((page - 1) * pageSize).Take(pageSize).ToList(), all.Count));
    }
}

/// <summary>Fake <see cref="IApprovalTaskListReader"/> for controller-level tests. Added 2026-10-30.</summary>
public sealed class FakeApprovalTaskListReader : IApprovalTaskListReader
{
    /// <summary>The views this fake knows; <see cref="GetAsync"/> returns those whose id was asked for, in the order asked.</summary>
    public IReadOnlyList<ApprovalTaskView> Items { get; set; } = Array.Empty<ApprovalTaskView>();
    /// <summary>The run input <see cref="GetRunInputAsync"/> returns.</summary>
    public string? RunInput { get; set; }
    /// <summary>The tenant id the most recent call was made with, for assertions.</summary>
    public TenantId? LastTenantId { get; private set; }

    /// <summary>Records the call and returns the known views for the ids asked.</summary>
    public Task<IReadOnlyList<ApprovalTaskView>> GetAsync(TenantId tenantId, IReadOnlyList<Guid> taskIds, CancellationToken cancellationToken = default, IReadOnlyCollection<Guid>? accessibleProjectIds = null)
    {
        LastTenantId = tenantId;
        IReadOnlyList<ApprovalTaskView> found = taskIds.Select(id => Items.FirstOrDefault(i => i.TaskId == id)).Where(v => v is not null).Select(v => v!).ToList();
        return Task.FromResult(found);
    }

    /// <summary>Returns the scripted run input.</summary>
    public Task<string?> GetRunInputAsync(Guid runId, TenantId tenantId, CancellationToken cancellationToken = default) => Task.FromResult(RunInput);
}

/// <summary>Fake <see cref="IApprovalInbox"/> for controller-level tests.</summary>
public sealed class FakeApprovalInbox : IApprovalInbox
{
    /// <summary>The views <see cref="ListAsync"/> returns.</summary>
    public IReadOnlyList<ApprovalTaskView> Items { get; set; } = Array.Empty<ApprovalTaskView>();
    /// <summary>The detail <see cref="GetAsync"/> returns unless <see cref="GetException"/> is set.</summary>
    public ApprovalTaskDetailView? Detail { get; set; }
    /// <summary>When set, reads fault with this exception.</summary>
    public Exception? GetException { get; set; }
    /// <summary>The state of the most recent list call, for assertions.</summary>
    public ApprovalListState? LastState { get; private set; }
    /// <summary>The tenant of the most recent call, for assertions.</summary>
    public TenantId? LastTenantId { get; private set; }

    /// <inheritdoc />
    public Task<IReadOnlyList<ApprovalTaskView>> ListAsync(TenantId tenantId, ApprovalListState state, int limit, CancellationToken cancellationToken = default, IReadOnlyCollection<Guid>? accessibleProjectIds = null)
    {
        LastTenantId = tenantId;
        LastState = state;
        UnpagedCalls++;
        return GetException is not null ? Task.FromException<IReadOnlyList<ApprovalTaskView>>(GetException) : Task.FromResult(Items);
    }

    /// <summary>Every (state, page, pageSize) request made to <see cref="ListPageAsync"/>, for assertions.</summary>
    public List<(ApprovalListState State, int Page, int PageSize)> PageRequests { get; } = new();

    /// <summary>How many times the unpaged <see cref="ListAsync"/> was called (a paged route must leave this at zero).</summary>
    public int UnpagedCalls { get; private set; }

    /// <inheritdoc />
    public Task<ApprovalTaskViewPage> ListPageAsync(TenantId tenantId, ApprovalListState state, int page, int pageSize, CancellationToken cancellationToken = default, IReadOnlyCollection<Guid>? accessibleProjectIds = null, ApprovalListFilterSpec? filter = null)
    {
        LastTenantId = tenantId;
        LastState = state;
        PageRequests.Add((state, page, pageSize));
        if (GetException is not null)
        {
            return Task.FromException<ApprovalTaskViewPage>(GetException);
        }

        return Task.FromResult(new ApprovalTaskViewPage(Items.Skip((page - 1) * pageSize).Take(pageSize).ToList(), Items.Count));
    }

    /// <inheritdoc />
    public Task<ApprovalTaskDetailView> GetAsync(TenantId tenantId, Guid taskId, CancellationToken cancellationToken = default, IReadOnlyCollection<Guid>? accessibleProjectIds = null)
    {
        LastTenantId = tenantId;
        return GetException is not null ? Task.FromException<ApprovalTaskDetailView>(GetException) : Task.FromResult(Detail!);
    }
}

/// <summary>Fake <see cref="IWorkflowRunCanceller"/> and <see cref="IWorkflowRunRerunner"/> for controller-level tests.</summary>
public sealed class FakeRunOperations : IWorkflowRunCanceller, IWorkflowRunRerunner
{
    /// <summary>When set, cancel faults with this exception.</summary>
    public Exception? CancelException { get; set; }
    /// <summary>When set, rerun faults with this exception.</summary>
    public Exception? RerunException { get; set; }
    /// <summary>The id a successful rerun returns.</summary>
    public RunId RerunResult { get; set; } = RunId.New();
    /// <summary>The arguments of the most recent cancel, for assertions.</summary>
    public (RunId RunId, TenantId TenantId, UserId RequestedBy, string? Reason)? LastCancel { get; private set; }
    /// <summary>The arguments of the most recent rerun, for assertions.</summary>
    public (RunId RunId, TenantId TenantId)? LastRerun { get; private set; }
    /// <summary>The starting user the most recent rerun was called with, for assertions.</summary>
    public Guid? LastRerunStartedBy { get; private set; }

    /// <inheritdoc />
    public Task RequestCancelAsync(RunId runId, TenantId tenantId, UserId requestedBy, string? reason, CancellationToken cancellationToken)
    {
        LastCancel = (runId, tenantId, requestedBy, reason);
        return CancelException is not null ? Task.FromException(CancelException) : Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<RunId> RerunAsync(RunId sourceRunId, TenantId tenantId, CancellationToken cancellationToken, Guid? startedByUserId = null)
    {
        LastRerun = (sourceRunId, tenantId);
        LastRerunStartedBy = startedByUserId;
        return RerunException is not null ? Task.FromException<RunId>(RerunException) : Task.FromResult(RerunResult);
    }
}

/// <summary>A redactor that returns its input unchanged, for tests that are not about redaction.</summary>
public sealed class PassThroughRunPayloadRedactor : IRunPayloadRedactor
{
    /// <inheritdoc />
    public string? Redact(string? payload) => payload;
}

/// <summary>A masker factory for tests that are not about secrets: it masks nothing (build-asset-secrets).</summary>
public sealed class NoSecretsMaskerFactory : IRunSecretMaskerFactory
{
    /// <inheritdoc />
    public Task<IRunSecretMasker> CreateAsync(string? historyJson, TenantId tenantId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IRunSecretMasker>(AgentPlatform.WebApiGateway.Application.Services.RunSecretMasker.Inert);
}

/// <summary>A secret asset name reader that returns scripted names, or throws, and records what it was asked.</summary>
public sealed class FakeSecretAssetNameReader : ISecretAssetNameReader
{
    /// <summary>The names to report as currently secret.</summary>
    public HashSet<string> SecretNames { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When set, the lookup throws it.</summary>
    public Exception? Throw { get; set; }

    /// <summary>How many lookups were made.</summary>
    public int Calls { get; private set; }

    /// <inheritdoc />
    public Task<IReadOnlyCollection<string>> GetSecretNamesAsync(TenantId tenantId, IReadOnlyCollection<string> names, CancellationToken cancellationToken = default)
    {
        Calls++;
        if (Throw is not null)
        {
            return Task.FromException<IReadOnlyCollection<string>>(Throw);
        }

        return Task.FromResult<IReadOnlyCollection<string>>(names.Where(SecretNames.Contains).ToList());
    }
}

/// <summary>Fake <see cref="Microsoft.AspNetCore.Authorization.IAuthorizationService"/>: succeeds or fails every resource check as scripted, recording the resource asked about.</summary>
public sealed class FakeAuthorizationService : Microsoft.AspNetCore.Authorization.IAuthorizationService
{
    /// <summary>Whether every check succeeds.</summary>
    public bool Succeed { get; set; } = true;
    /// <summary>The resource of the most recent check, for assertions.</summary>
    public object? LastResource { get; private set; }

    /// <summary>Records the resource and returns the scripted outcome.</summary>
    public Task<Microsoft.AspNetCore.Authorization.AuthorizationResult> AuthorizeAsync(System.Security.Claims.ClaimsPrincipal user, object? resource, IEnumerable<Microsoft.AspNetCore.Authorization.IAuthorizationRequirement> requirements)
    {
        LastResource = resource;
        return Task.FromResult(Succeed
            ? Microsoft.AspNetCore.Authorization.AuthorizationResult.Success()
            : Microsoft.AspNetCore.Authorization.AuthorizationResult.Failed());
    }

    /// <summary>Policy-name checks are not used by the controller under test.</summary>
    public Task<Microsoft.AspNetCore.Authorization.AuthorizationResult> AuthorizeAsync(System.Security.Claims.ClaimsPrincipal user, object? resource, string policyName) =>
        throw new NotSupportedException();
}

// ---- build-admin-users: project-membership test doubles --------------------------------------------------------

/// <summary>Lets a test build a CallerProjectAccess before the controller's HttpContext exists, then attach it.</summary>
public sealed class DeferredHttpContextAccessor : Microsoft.AspNetCore.Http.IHttpContextAccessor
{
    /// <summary>The request the helper reads the validated subject from; assign after the controller context is built.</summary>
    public Microsoft.AspNetCore.Http.HttpContext? HttpContext { get; set; }
}

/// <summary>A policy that treats every caller as a tenant Admin: unit tests of unrelated behaviour keep their meaning. Membership itself is covered by ProjectMembershipEnforcementTests with the real SQL policy.</summary>
public sealed class AllowAllProjectAccessPolicy : AgentPlatform.ProjectsService.Application.Interfaces.IProjectAccessPolicy
{
    /// <inheritdoc/>
    public Task<bool> IsTenantAdministratorAsync(Guid tenantId, Guid userId, CancellationToken ct) => Task.FromResult(true);

    /// <inheritdoc/>
    public Task<AgentPlatform.ProjectsService.Application.Models.ProjectAccessScope> GetAccessScopeAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
        Task.FromResult(AgentPlatform.ProjectsService.Application.Models.ProjectAccessScope.All());

    /// <inheritdoc/>
    public Task<bool> CanAccessProjectAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken ct) => Task.FromResult(true);

    /// <inheritdoc/>
    public Task<IReadOnlyCollection<Guid>> ListOwnedProjectIdsAsync(Guid tenantId, Guid userId, CancellationToken ct) =>
        Task.FromResult<IReadOnlyCollection<Guid>>(Array.Empty<Guid>());

    /// <inheritdoc/>
    public Task<bool> CanAdministerProjectAsync(Guid tenantId, Guid userId, Guid projectId, CancellationToken ct) => Task.FromResult(true);
}

/// <summary>Builds the per-request project access helper for unit tests.</summary>
public static class ProjectAccessTestHelpers
{
    /// <summary>A CallerProjectAccess whose policy allows everything.</summary>
    /// <param name="tenant">The tenant accessor the controller also uses.</param>
    /// <param name="http">The deferred accessor to attach the controller's HttpContext to after construction.</param>
    public static AgentPlatform.WebApiGateway.Api.Auth.CallerProjectAccess AllowAll(AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor tenant, DeferredHttpContextAccessor http) =>
        new(new AllowAllProjectAccessPolicy(), tenant, http);
}

/// <summary>Workflow-project reader fake: every workflow exists and has no project.</summary>
public sealed class FakeWorkflowProjectReader : IWorkflowProjectReader
{
    /// <inheritdoc/>
    public Task<WorkflowProjectLookup> FindAsync(Guid tenantId, Guid workflowId, CancellationToken ct) => Task.FromResult(new WorkflowProjectLookup(true, null));
}

/// <summary>Project-scope reader fake: nothing is found, so project gating falls through to the code under test.</summary>
public sealed class FakeProjectScopeReader : IProjectScopeReader
{
    /// <inheritdoc/>
    public Task<WorkflowProjectLookup> OfQueueAsync(Guid tenantId, Guid queueId, CancellationToken ct) => Task.FromResult(new WorkflowProjectLookup(false, null));

    /// <inheritdoc/>
    public Task<WorkflowProjectLookup> OfApprovalTaskAsync(Guid tenantId, Guid taskId, CancellationToken ct) => Task.FromResult(new WorkflowProjectLookup(false, null));

    /// <inheritdoc/>
    public Task<WorkflowProjectLookup> OfWorkflowCommentAsync(Guid tenantId, Guid commentId, CancellationToken ct) => Task.FromResult(new WorkflowProjectLookup(false, null));
}
