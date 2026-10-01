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
using DurableTask.SqlServer;

/// <summary>A thin, real DTF client wrapper for dispatching/querying orchestration instances against a given task hub.</summary>
public sealed class DtfTestClient
{
    private readonly TaskHubClient _taskHubClient;

    /// <summary>Creates the client against the given task hub, on the shared real SQL Server database.</summary>
    public DtfTestClient(string taskHubName)
    {
        var settings = new SqlOrchestrationServiceSettings(SqlTestSupport.ConnectionString, taskHubName, "dt");
        var orchestrationService = new SqlOrchestrationService(settings);
        _taskHubClient = new TaskHubClient(orchestrationService);
    }

    /// <summary>
    /// Dispatches a new orchestration instance exactly the way build-web-api-gateway's own
    /// DurableTaskWorkflowRunDispatcher does: by NAME/VERSION (never a CLR type), with the RunId
    /// used verbatim as the DTF instance id, and the exact <see cref="WorkflowRunInput"/> wire
    /// shape this chunk's own WorkflowOrchestration deserializes.
    /// </summary>
    public Task<OrchestrationInstance> DispatchAsync(Guid runId, Guid workflowVersionId, string inputPayloadJson) =>
        _taskHubClient.CreateOrchestrationInstanceAsync(
            WorkflowOrchestration.OrchestrationName,
            WorkflowOrchestration.OrchestrationVersion,
            runId.ToString(),
            new WorkflowRunInput(workflowVersionId, inputPayloadJson));

    /// <summary>Reads the live <see cref="OrchestrationState"/> for a dispatched run, or <c>null</c> if DTF has no record of it (yet, or ever).</summary>
    public Task<OrchestrationState?> GetStateAsync(Guid runId) =>
        _taskHubClient.GetOrchestrationStateAsync(runId.ToString());

    /// <summary>
    /// Polls <see cref="GetStateAsync"/> until the orchestration reaches a terminal status
    /// (Completed/Failed/Terminated) or the timeout elapses.
    /// </summary>
    public async Task<OrchestrationState> WaitForTerminalStateAsync(Guid runId, TimeSpan timeout)
    {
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

    /// <summary>True for any of DTF's terminal orchestration statuses.</summary>
    private static bool IsTerminal(OrchestrationStatus status) =>
        status is OrchestrationStatus.Completed or OrchestrationStatus.Failed or OrchestrationStatus.Terminated;
}
