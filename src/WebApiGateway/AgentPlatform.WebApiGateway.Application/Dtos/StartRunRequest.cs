// File: StartRunRequest.cs
// The use-case input shape for IWorkflowRunService.StartRunAsync, independent of the Api layer's
// wire format (Api/Contracts/StartRunHttpRequest.cs is mapped into this at the controller
// boundary - a Domain/Application type is never bound directly from an HTTP body, per the
// Project structure convention's Contracts/ boundary rule).
//
// Deliberately carries only WorkflowId + the input payload, not an explicit version or
// environment: this component's own SKILL.md Steps text resolves "which version runs" from the
// promotion pointer for the environment THIS API INSTANCE serves (configured once at startup,
// never per-request) - see WorkflowRunOptions in Infrastructure/DependencyInjection for where
// that configured environment actually lives. This is recorded here, not escalated, as the
// resolution of a minor tension between §3's StartRunAsync doc comment ("Workflow ID, version,
// and input payload") and its own Steps text ("reject if not promoted to the environment this API
// instance serves") - the Steps text is the more specific, more operationally consistent of the
// two, and is what this component implements.

namespace AgentPlatform.WebApiGateway.Application.Dtos;

/// <summary>Input to <see cref="Interfaces.IWorkflowRunService.StartRunAsync"/>.</summary>
/// <param name="WorkflowId">The workflow to run. Its currently promoted version for this API
/// instance's configured environment is what actually executes.</param>
/// <param name="InputPayloadJson">The run's input payload, opaque to this component - passed
/// through verbatim to the orchestration.</param>
/// <param name="RerunOfRunId">The run this one repeats, when started through run-again; null otherwise.</param>
/// <param name="StartedByUserId">The authenticated user who started the run, from the validated sub claim (never a body field); null for a trigger-started run. Recorded in execution.RunHistory.StartedByUserId for LLM usage attribution.</param>
/// <param name="IntakeMessageId">The email intake message the run was started for (build-email-intake Q1: recorded on the run row before the orchestration is scheduled, so the run may read that message's attachments); null otherwise.</param>
/// <param name="TriggerId">The trigger that started the run, when a verified trigger caller did; null for a user-started run.</param>
/// <param name="PreDispatch">An optional in-process hook run after the run row exists and before the run is dispatched (build-queue-consumer: the email attachment grant); null for every HTTP path. Never bound from a request body; only TriggeredRunStarter sets it (architecture test).</param>
/// <param name="PresetRunId">The id the new run gets, chosen by an in-process caller that has already recorded it (the email intake dispatcher writes its delivery audit
/// naming the run before starting it); null (every HTTP path) for a fresh id. Never bound from a request body.</param>
public sealed record StartRunRequest(
    Domain.ValueObjects.WorkflowId WorkflowId,
    string InputPayloadJson,
    Guid? RerunOfRunId = null,
    Guid? StartedByUserId = null,
    Guid? TriggerId = null,
    Guid? IntakeMessageId = null,
    Guid? PresetRunId = null,
    Interfaces.IRunPreDispatchContributor? PreDispatch = null);
