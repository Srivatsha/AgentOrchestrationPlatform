// File: WorkflowRunInput.cs
// GATEWAY DISPATCH CONTRACT (constraint (c) from this chunk's pre-start review, verified against
// the real, committed source): build-web-api-gateway schedules orchestration instances with
// AgentPlatform.WebApiGateway.Infrastructure.ExternalServices.WorkflowRunOrchestrationInput
// (Guid WorkflowVersionId, string InputPayloadJson) - see that file's own header for the full
// by-name integration-contract rationale. This type is deliberately shaped identically
// (same property names, same order, same types) so DTF's JSON-based activity/orchestration input
// serialization deserializes the Gateway's actual wire payload correctly, WITHOUT this component
// taking a ProjectReference on AgentPlatform.WebApiGateway.Infrastructure - the same "duplicate
// the wire shape at a cross-deployable boundary, document the source of truth" pattern
// AgentPlatform.AgentRuntime.Infrastructure.ExternalServices.HttpCredentialBrokerClient's own
// header already established for the identical situation (Runtime vs. the Credential Broker Api).
// The skeleton's own WorkflowRunInput(string WorkflowId, string InputPayloadJson) is NOT
// compatible (WorkflowId string vs WorkflowVersionId Guid) - this type replaces that shape for
// the real build, it does not extend it.

namespace AgentPlatform.AgentRunner.Infrastructure.Orchestration;

/// <summary>The input recorded for one <see cref="WorkflowOrchestration"/> instance - must match build-web-api-gateway's <c>WorkflowRunOrchestrationInput</c> shape field-for-field.</summary>
/// <param name="WorkflowVersionId">The promoted version this run should fetch fresh from the Workflow Registry and execute.</param>
/// <param name="InputPayloadJson">The run's input payload, opaque to this component.</param>
public sealed record WorkflowRunInput(Guid WorkflowVersionId, string InputPayloadJson);
