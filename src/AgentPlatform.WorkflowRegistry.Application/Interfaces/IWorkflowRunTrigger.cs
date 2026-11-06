// File: IWorkflowRunTrigger.cs
// The DIP abstraction component-technical-specification.md §4 names directly: "ITriggerScheduler
// depends on IWorkflowRunTrigger (an abstraction that ultimately calls the Web API or event bus)
// rather than constructing an HTTP client itself." The concrete implementation
// (Infrastructure/RunTriggering/HttpWorkflowRunTrigger.cs) is this component's forward
// integration point to build-web-api-gateway/build-agent-runner-executor, neither of which exists
// yet - documented there as a real, working HTTP call against a configurable endpoint, not a
// placeholder silently doing nothing.

using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Starts a workflow run in response to a trigger firing.</summary>
public interface IWorkflowRunTrigger
{
    /// <summary>
    /// Starts a run of the given workflow's currently promoted version in the given environment.
    /// </summary>
    /// <param name="workflowId">The workflow to run.</param>
    /// <param name="environment">The environment whose promoted version should run.</param>
    /// <param name="triggerId">The trigger that caused this run, for correlation.</param>
    /// <param name="fireKey">The occurrence being started. Retrying the same occurrence must not start a
    /// second run, even if the first attempt reached the Gateway and only its response was lost.</param>
    /// <param name="cancellationToken">Propagates cancellation of the start request.</param>
    Task StartRunAsync(WorkflowId workflowId, EnvironmentName environment, TriggerId triggerId, string fireKey, CancellationToken cancellationToken = default);
}
