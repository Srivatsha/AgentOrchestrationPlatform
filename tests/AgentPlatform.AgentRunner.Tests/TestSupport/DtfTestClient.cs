// File: DtfTestClient.cs
// This test project's own TaskHubClient, pointed at the same real SQL-backed DTF task hub the
// replay test's separately-started Worker process(es) claim work from - used to dispatch a run
// using the REAL Gateway dispatch contract (WorkflowOrchestration.OrchestrationName/Version,
// WorkflowRunInput's exact shape, RunId-as-instance-id verbatim - see that file's own header) and
// to poll status, exactly the way build-web-api-gateway's own DurableTaskWorkflowRunDispatcher
// does in production, without needing the Gateway itself running for this chunk's own tests.

namespace AgentPlatform.AgentRunner.Tests.TestSupport;

using AgentPlatform.AgentRunner.Infrastructure.Orchestration;

using DurableTask.Core;
using DurableTask.Core.Serializing;
using DurableTask.SqlServer;

using Newtonsoft.Json;

/// <summary>A thin, real DTF client wrapper for dispatching/querying orchestration instances against a given task hub.</summary>
public sealed class DtfTestClient
{
    /// <summary>
    /// Stands in for the Gateway's WorkflowRunOrchestrationInput: a type the Runner does not know,
    /// so these tests fail the way production would if the payload ever carried a CLR type name.
    /// Dispatching the Runner's own WorkflowRunInput here is what once hid that every real run failed.
    /// </summary>
    private sealed record GatewayDispatchPayload(Guid WorkflowVersionId, string InputPayloadJson, bool CancellationAware = false, bool RunStatusAware = true);

    private readonly TaskHubClient _taskHubClient;

    /// <summary>Creates the client against the given task hub, on the shared real SQL Server database.</summary>
    public DtfTestClient(string taskHubName)
    {
        var settings = new SqlOrchestrationServiceSettings(SqlTestSupport.ConnectionString, taskHubName, SqlTestSupport.DtfSchemaFor(taskHubName));
        var orchestrationService = new SqlOrchestrationService(settings);
        _taskHubClient = new TaskHubClient(
            orchestrationService,
            new JsonDataConverter(new JsonSerializerSettings { TypeNameHandling = TypeNameHandling.None }));
    }

    /// <summary>
    /// Dispatches a new orchestration instance exactly the way build-web-api-gateway's own
    /// DurableTaskWorkflowRunDispatcher does: by NAME/VERSION (never a CLR type), with the RunId
    /// used verbatim as the DTF instance id, and a type-name-free payload that this chunk's own
    /// WorkflowOrchestration must bind to <see cref="WorkflowRunInput"/> by property name.
    /// </summary>
    public Task<OrchestrationInstance> DispatchAsync(Guid runId, Guid workflowVersionId, string inputPayloadJson, bool cancellationAware = false) =>
        _taskHubClient.CreateOrchestrationInstanceAsync(
            WorkflowOrchestration.OrchestrationName,
            WorkflowOrchestration.OrchestrationVersion,
            runId.ToString(),
            new GatewayDispatchPayload(workflowVersionId, inputPayloadJson, cancellationAware, RunStatusAware: true));

    /// <summary>Raises the cancel event the Gateway raises (same name, same payload text) against a run, whether or not any worker is alive to receive it.</summary>
    public Task RaiseCancelAsync(Guid runId) =>
        _taskHubClient.RaiseEventAsync(new OrchestrationInstance { InstanceId = runId.ToString() }, WorkflowOrchestration.RunCancelRequestedEventName, "cancel");

    /// <summary>Reads the live <see cref="OrchestrationState"/> for a dispatched run, or <c>null</c> if DTF has no record of it (yet, or ever).</summary>
    public Task<OrchestrationState?> GetStateAsync(Guid runId) =>
        _taskHubClient.GetOrchestrationStateAsync(runId.ToString());

    /// <summary>
    /// Polls <see cref="GetStateAsync"/> until the orchestration reaches a terminal status
    /// (Completed/Failed/Terminated) or the timeout elapses.
    /// </summary>
    public async Task<OrchestrationState> WaitForTerminalStateAsync(Guid runId, TimeSpan timeout)
    {
        timeout = LoadedMachine.Bound(timeout);
        var deadline = DateTime.UtcNow + timeout;
        OrchestrationState? last = null;
        while (DateTime.UtcNow < deadline)
        {
            last = await GetStateAsync(runId).ConfigureAwait(false);
            if (last is not null && IsTerminal(last.OrchestrationStatus))
            {
                return last;
            }

            await Task.Delay(500).ConfigureAwait(false);
        }

        throw new InvalidOperationException(
            $"Run {runId} did not reach a terminal state within {timeout}. Last observed status: {last?.OrchestrationStatus.ToString() ?? "(none)"}.");
    }

    /// <summary>
    /// Polls <see cref="GetStateAsync"/> until the orchestration is genuinely Running (its
    /// instance row exists and DTF reports it in progress) - used to confirm a dispatched run has
    /// actually been picked up by a live Worker before a test proceeds to kill that Worker.
    /// </summary>
    public async Task WaitUntilRunningAsync(Guid runId, TimeSpan timeout)
    {
        timeout = LoadedMachine.Bound(timeout);
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            var state = await GetStateAsync(runId).ConfigureAwait(false);
            if (state is not null)
            {
                return;
            }

            await Task.Delay(250).ConfigureAwait(false);
        }

        throw new InvalidOperationException($"Run {runId} was never observed by DTF within {timeout}.");
    }

    /// <summary>
    /// Waits until the run is durably parked: every activity DTF has scheduled in the run's history has a committed
    /// TaskCompleted/TaskFailed, at least one was scheduled, and the picture is unchanged on two consecutive polls.
    /// A Worker log line such as "Node X finished" is written BEFORE DTF commits the completion, so killing a Worker
    /// on the log line alone can make DTF redeliver the activity (at-least-once semantics) and run the node twice.
    /// Steps: poll the SQL-backed history JSON; count scheduled vs completed/failed; require equality twice in a row;
    /// throw with the last counts on timeout.
    /// </summary>
    public async Task WaitUntilParkedAsync(Guid runId, TimeSpan timeout)
    {
        timeout = LoadedMachine.Bound(timeout);
        var deadline = DateTime.UtcNow + timeout;
        int scheduled = 0, closed = 0, stableHits = 0, lastTotal = -1;
        while (DateTime.UtcNow < deadline)
        {
            var state = await GetStateAsync(runId).ConfigureAwait(false);
            var json = state is null ? null : await _taskHubClient.GetOrchestrationHistoryAsync(state.OrchestrationInstance).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(json))
            {
                var events = Newtonsoft.Json.Linq.JArray.Parse(json);
                scheduled = events.Count(e => e.Value<int>("EventType") == (int)DurableTask.Core.History.EventType.TaskScheduled);
                closed = events.Count(e => e.Value<int>("EventType") is (int)DurableTask.Core.History.EventType.TaskCompleted or (int)DurableTask.Core.History.EventType.TaskFailed);
                stableHits = scheduled > 0 && scheduled == closed && events.Count == lastTotal ? stableHits + 1 : 0;
                lastTotal = events.Count;
                if (stableHits >= 2)
                {
                    return;
                }
            }

            await Task.Delay(300).ConfigureAwait(false);
        }

        throw new InvalidOperationException($"Run {runId} never parked within {timeout}: {scheduled} activities scheduled, {closed} completed/failed in DTF history.");
    }

    /// <summary>True for any of DTF's terminal orchestration statuses.</summary>
    private static bool IsTerminal(OrchestrationStatus status) =>
        status is OrchestrationStatus.Completed or OrchestrationStatus.Failed or OrchestrationStatus.Terminated;
}
