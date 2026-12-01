// File: InProcessDtfHost.cs
// An in-process Durable Task Framework host for the control-flow tests: the REAL
// WorkflowOrchestration, REAL GraphInterpreterService, REAL LoadGraphActivity over the REAL
// RegistryWorkflowGraphSource and REAL RegistrySubWorkflowVersionResolver (both reading actual
// rows seeded into the local SQL Server), the REAL NodeExecutionActivity, and a REAL SQL-backed DTF
// store in a PRIVATE SQL SCHEMA created for this host and dropped on dispose.
//
// WHY A PRIVATE SCHEMA AND NOT A TASK HUB NAME (a real finding, not a style choice): with
// Microsoft.DurableTask.SqlServer the TaskHubName setting does NOT partition the queue - every
// instance in this database is stored under TaskHub = the DB user ("dbo"), whatever name was
// configured (verified against dt.Instances). So any other worker pointed at schema "dt" - the
// replay tests' Worker.exe processes, the developer's running Agent Runner - competes for the same
// instances/activities, and because they all register the same orchestration/activity names they
// would run (and fail) these tests' test.* nodes, while this host would equally steal and fail
// THEIR runs. A schema of its own is the only isolation the provider actually offers.
// The only test doubles are the leaf INodeExecutors in ControlFlowTestExecutors - they stand in for
// "some action that takes time / fails / is flaky", because the point of these tests is the
// orchestrator's behaviour, not a real Toolkit or LLM call (those have their own tests).
//
// Unlike WorkflowReplayTests this does not spawn a Worker process, so it is quick enough to run
// per-scenario; it does not replace the hard-kill replay proof.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using System.Text.Json;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Services;
using AgentPlatform.AgentRunner.Infrastructure.ExternalServices;
using AgentPlatform.AgentRunner.Infrastructure.NodeExecutors;
using AgentPlatform.AgentRunner.Infrastructure.Options;
using AgentPlatform.AgentRunner.Infrastructure.Orchestration;
using AgentPlatform.ApprovalsHitl.Application.Interfaces;

using DurableTask.Core;
using DurableTask.SqlServer;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

/// <summary>One finished run as seen from outside DTF.</summary>
/// <param name="Status">DTF's terminal status (Completed / Failed).</param>
/// <param name="Output">The deserialized <see cref="WorkflowRunOutput"/> when the orchestration completed; null if it crashed.</param>
/// <param name="Elapsed">Wall-clock time from dispatch to terminal state.</param>
/// <param name="RawOutput">DTF's raw output / failure text, for assertion messages.</param>
public sealed record RunOutcome(OrchestrationStatus Status, WorkflowRunOutput? Output, TimeSpan Elapsed, string? RawOutput);

/// <summary>A started in-process worker plus client over one dedicated SQL task hub.</summary>
public sealed class InProcessDtfHost : IAsyncDisposable
{
    private readonly TaskHubWorker _worker;
    private readonly TaskHubClient _client;
    private readonly SqlOrchestrationService _service;

    /// <summary>The identity this host's run-host activity records (build-run-origin).</summary>
    public static readonly AgentPlatform.AgentRunner.Application.Models.RunnerIdentity TestIdentity = new("runner-test01", "TESTBOX", "TESTDOMAIN\\runner");

    /// <summary>The private SQL schema this host's task hub lives in (dropped on dispose).</summary>
    public string Schema { get; }

    /// <summary>The client over this host's task hub, for tests that read engine state or history the way the Gateway does.</summary>
    public TaskHubClient Client => _client;

    /// <summary>Private so a host can only come from StartAsync, which starts the worker before anything uses it.</summary>
    private InProcessDtfHost(TaskHubWorker worker, TaskHubClient client, SqlOrchestrationService service, string schema)
    {
        Schema = schema;
        _worker = worker;
        _client = client;
        _service = service;
    }

    /// <summary>Builds, schema-initialises and starts a host with <paramref name="executors"/> as its leaf node executors (plus the real terminal and decision executors).</summary>
    /// <param name="executors">Test leaf executors to register alongside the real terminal/decision ones.</param>
    /// <param name="assetSource">Optional asset lookup for {{assets.*}} bindings; defaults to the real SQL-backed source over the test database.</param>
    /// <param name="approvalTaskService">
    /// Optional approvals port. When supplied, the REAL <see cref="HumanApprovalNodeExecutor"/> and the REAL
    /// <see cref="RunCleanupActivity"/> are registered over it, so a test can drive an approval gate and a
    /// cancelled run's cleanup (the HTTP client behind the port has its own tests and a live proof).
    /// </param>
    public static async Task<InProcessDtfHost> StartAsync(IEnumerable<INodeExecutor> executors, IAssetValueSource? assetSource = null, IApprovalTaskService? approvalTaskService = null)
    {
        var schema = "cf" + Guid.NewGuid().ToString("N")[..10];
        var service = new SqlOrchestrationService(new SqlOrchestrationServiceSettings(SqlTestSupport.ConnectionString, schema, schema));
        await RetryTransientAsync(() => DtfSchemaGate.RunAsync(() => service.CreateIfNotExistsAsync())).ConfigureAwait(false);

        var interpreter = new GraphInterpreterService(new EdgeConditionEvaluatorService());
        var orchestration = new WorkflowOrchestration(interpreter, NullLogger<WorkflowOrchestration>.Instance);

        var allExecutors = executors.Concat(new INodeExecutor[] { new TerminalNodeExecutor(), new DecisionNodeExecutor() }).ToList();
        if (approvalTaskService is not null)
        {
            allExecutors.Add(new HumanApprovalNodeExecutor(approvalTaskService, NullLogger<HumanApprovalNodeExecutor>.Instance));
        }
        var registry = new DefaultNodeExecutorRegistry(allExecutors);

        var graphSource = new RegistryWorkflowGraphSource(SqlTestSupport.ConnectionString, NullLogger<RegistryWorkflowGraphSource>.Instance);
        var resolver = new RegistrySubWorkflowVersionResolver(
            SqlTestSupport.ConnectionString,
            Options.Create(new AgentRunnerOptions { ServedEnvironment = "Dev" }),
            NullLogger<RegistrySubWorkflowVersionResolver>.Instance);

        var recorder = new SqlRunStatusRecorder(SqlTestSupport.ConnectionString);
        var worker = new TaskHubWorker(service);
        worker.AddTaskOrchestrations(new ObjectCreator<TaskOrchestration>[]
        {
            new NameValueObjectCreator<TaskOrchestration>(WorkflowOrchestration.OrchestrationName, WorkflowOrchestration.OrchestrationVersion, orchestration)
        });
        var activities = new List<TaskActivity>
        {
            new LoadGraphActivity(graphSource, recorder, NullLogger<LoadGraphActivity>.Instance),
            new NodeExecutionActivity(registry, recorder, NullLogger<NodeExecutionActivity>.Instance),
            new RecordRunEndActivity(recorder, NullLogger<RecordRunEndActivity>.Instance),
            new RecordRunHostActivity(new SqlRunHostRecorder(SqlTestSupport.ConnectionString), TestIdentity, NullLogger<RecordRunHostActivity>.Instance),
            new ResolveSubWorkflowActivity(resolver, NullLogger<ResolveSubWorkflowActivity>.Instance),
            new ResolveAssetsActivity(
                assetSource ?? new SqlAssetValueSource(SqlTestSupport.ConnectionString, NullLogger<SqlAssetValueSource>.Instance),
                NullLogger<ResolveAssetsActivity>.Instance)
        };
        if (approvalTaskService is not null)
        {
            activities.Add(new RunCleanupActivity(approvalTaskService, NullLogger<RunCleanupActivity>.Instance));
        }

        worker.AddTaskActivities(activities.ToArray());
        await worker.StartAsync().ConfigureAwait(false);

        return new InProcessDtfHost(worker, new TaskHubClient(service), service, schema);
    }

    /// <summary>Starts a run exactly the way the Gateway does but does not wait for it.</summary>
    /// <param name="runId">The run / DTF instance id.</param>
    /// <param name="workflowVersionId">The seeded version to run.</param>
    /// <param name="inputPayloadJson">The run input.</param>
    /// <param name="cancellationAware">True (the default) is what the Gateway sends today; false models a run started before this build.</param>
    /// <param name="runStatusAware">True (the default) is what the Gateway sends today.</param>
    /// <param name="failureEdgeExclusive">True models a run started by fix/always-onerror (a failure with an OnFailure edge takes only it); false keeps declaration-order routing.</param>
    /// <param name="recordsRunHost">True models a run started by build-run-origin (the Gateway now sends it); false (the default) models a run started before it, which records no host.</param>
    /// <param name="failureStopsRun">False (the default, so every older test keeps the old walk) models a run started before build-run-failure-status; true is what the Gateway sends now.</param>
    public Task<OrchestrationInstance> StartAsync(Guid runId, Guid workflowVersionId, string inputPayloadJson, bool cancellationAware = true, bool runStatusAware = true, bool failureStopsRun = false, bool failureEdgeExclusive = false, bool recordsRunHost = false) =>
        _client.CreateOrchestrationInstanceAsync(
            WorkflowOrchestration.OrchestrationName,
            WorkflowOrchestration.OrchestrationVersion,
            runId.ToString(),
            new WorkflowRunInput(workflowVersionId, inputPayloadJson, CancellationAware: cancellationAware, RunStatusAware: runStatusAware, FailureStopsRun: failureStopsRun, FailureEdgeExclusive: failureEdgeExclusive, RecordsRunHost: recordsRunHost));

    /// <summary>Raises the cancel event the Gateway raises (same name, same payload shape: none).</summary>
    /// <param name="runId">The run / DTF instance id.</param>
    public Task RaiseCancelAsync(Guid runId) =>
        _client.RaiseEventAsync(new OrchestrationInstance { InstanceId = runId.ToString() }, WorkflowOrchestration.RunCancelRequestedEventName, string.Empty);

    /// <summary>Raises the "ApprovalResolved" event the Approvals API raises when a person decides.</summary>
    /// <param name="runId">The run / DTF instance id.</param>
    /// <param name="decisionCode">"Approved" or "Rejected".</param>
    public Task RaiseApprovalResolvedAsync(Guid runId, string decisionCode) =>
        _client.RaiseEventAsync(
            new OrchestrationInstance { InstanceId = runId.ToString() },
            WorkflowOrchestration.ApprovalResolvedEventName,
            JsonSerializer.Serialize(new { DecisionCode = decisionCode, ApprovalTaskId = Guid.NewGuid() }));

    /// <summary>Waits for a started run to finish and returns its outcome (the same reading <see cref="RunAsync"/> does).</summary>
    /// <param name="runId">The run / DTF instance id.</param>
    /// <param name="timeout">How long to wait for a terminal state.</param>
    public async Task<RunOutcome> WaitAsync(Guid runId, TimeSpan timeout)
    {
        var started = DateTime.UtcNow;
        timeout = LoadedMachineTimeout(timeout);
        var state = await _client.WaitForOrchestrationAsync(new OrchestrationInstance { InstanceId = runId.ToString() }, timeout, CancellationToken.None).ConfigureAwait(false)
            ?? throw new TimeoutException($"Run {runId} did not reach a terminal state within {timeout}.");
        if (state.OrchestrationStatus != OrchestrationStatus.Completed)
        {
            throw new InvalidOperationException($"Run {runId} ended {state.OrchestrationStatus}: {state.Output}");
        }

        var output = string.IsNullOrEmpty(state.Output)
            ? null
            : JsonSerializer.Deserialize<WorkflowRunOutput>(state.Output, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        return new RunOutcome(state.OrchestrationStatus, output, DateTime.UtcNow - started, state.Output);
    }

    /// <summary>Dispatches a run exactly the way the Gateway does (by name/version, RunId as instance id) and waits for it to finish.</summary>
    /// <param name="runId">The run / DTF instance id.</param>
    /// <param name="workflowVersionId">The seeded version to run.</param>
    /// <param name="inputPayloadJson">The run input.</param>
    /// <param name="timeout">How long to wait for a terminal state.</param>
    /// <param name="failureStopsRun">True to start the run as the Gateway does now (an unhandled step failure stops it Failed); false (the default) keeps the pre-build-run-failure-status walk.</param>
    public async Task<RunOutcome> RunAsync(Guid runId, Guid workflowVersionId, string inputPayloadJson, TimeSpan timeout, bool failureStopsRun = false)
    {
        var started = DateTime.UtcNow;
        timeout = LoadedMachineTimeout(timeout);
        var instance = await _client.CreateOrchestrationInstanceAsync(
            WorkflowOrchestration.OrchestrationName,
            WorkflowOrchestration.OrchestrationVersion,
            runId.ToString(),
            new WorkflowRunInput(workflowVersionId, inputPayloadJson, RunStatusAware: true, FailureStopsRun: failureStopsRun)).ConfigureAwait(false);

        var state = await _client.WaitForOrchestrationAsync(instance, timeout, CancellationToken.None).ConfigureAwait(false)
            ?? throw new TimeoutException($"Run {runId} did not reach a terminal state within {timeout}.");

        // No test expects the orchestration itself to crash (a failed WORKFLOW is a Completed
        // orchestration with Succeeded=false), so surface DTF's failure details immediately.
        if (state.OrchestrationStatus != OrchestrationStatus.Completed)
        {
            throw new InvalidOperationException($"Run {runId} ended {state.OrchestrationStatus}: {state.Output}");
        }

        WorkflowRunOutput? output = null;
        if (state.OrchestrationStatus == OrchestrationStatus.Completed && !string.IsNullOrEmpty(state.Output))
        {
            output = JsonSerializer.Deserialize<WorkflowRunOutput>(state.Output, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }

        return new RunOutcome(state.OrchestrationStatus, output, DateTime.UtcNow - started, state.Output);
    }

    /// <summary>
    /// Reads the run's raw DTF history exactly as the Gateway's timeline endpoint does
    /// (<c>TaskHubClient.GetOrchestrationHistoryAsync</c>) - used to capture a real history sample
    /// for the Gateway's parser tests and to prove the format that parser relies on.
    /// </summary>
    /// <param name="runId">The run / DTF instance id.</param>
    public async Task<string> GetHistoryJsonAsync(Guid runId)
    {
        // History is keyed by execution id too; the caller only knows the instance id, so read the
        // latest execution's id from the instance state first (what the Gateway does as well).
        var state = await _client.GetOrchestrationStateAsync(runId.ToString()).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"No DTF state for run {runId}.");
        return await _client.GetOrchestrationHistoryAsync(state.OrchestrationInstance).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await _worker.StopAsync(true).ConfigureAwait(false);
        _worker.Dispose();
        // Drops ONLY this host's private schema objects - never the shared "dt" schema. Best effort with retries: by now every
        // test has passed or failed on its own merits, and a drop that times out on a loaded shared database (the schema drop is a
        // long run of DDL) must not turn into a class-teardown failure; a leftover private schema ("cf" + random) harms nothing.
        try
        {
            await RetryTransientAsync(() => DtfSchemaGate.RunAsync(() => _service.DeleteAsync())).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Cleanup only.
        }
    }

    /// <summary>Raises a caller's "wait for the run to finish" bound to at least three minutes.</summary>
    /// <param name="requested">The bound the test asked for.</param>
    /// <returns>The larger of the requested bound and 180 seconds.</returns>
    /// <remarks>
    /// No test here asserts that a run is SLOW: the bound only says "give up and fail", and a 60 to 90 second bound was
    /// too tight while other suites hammered the shared SQL Server (runs then failed with cancelled waits although the
    /// orchestration was merely queued). A run that really hangs still fails, three minutes later.
    /// </remarks>
    private static TimeSpan LoadedMachineTimeout(TimeSpan requested) => requested < TimeSpan.FromSeconds(180) ? TimeSpan.FromSeconds(180) : requested;

    /// <summary>Runs a SQL-backed setup or teardown call up to three times, so one timeout or deadlock on the loaded shared database does not fail a whole test class.</summary>
    /// <param name="action">The call to run (creating or dropping this host's private schema).</param>
    /// <remarks>
    /// Steps:
    /// 1. Run the call; return when it succeeds.
    /// 2. On a SQL or timeout error, wait 2 s then 4 s and try again (both calls are idempotent: create-if-not-exists, delete-if-exists).
    /// 3. After the third failure, let the error through.
    /// </remarks>
    private static async Task RetryTransientAsync(Func<Task> action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await action().ConfigureAwait(false);
                return;
            }
            catch (Exception ex) when (attempt < 3 && (ex is Microsoft.Data.SqlClient.SqlException || ex is TimeoutException || ex is InvalidOperationException))
            {
                await Task.Delay(TimeSpan.FromSeconds(2 * attempt)).ConfigureAwait(false);
            }
        }
    }
}
