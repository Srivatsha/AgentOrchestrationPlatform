// File: RunSnapshot.cs
// What IRunHistoryReader hands back after querying the real execution.RunHistory row - just
// enough for the policy evaluator's first two checks (is it Running, which tenant/workflow
// version is it) without exposing the whole RunHistory row shape to this component.

namespace AgentPlatform.CredentialBroker.Application.Models;

using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>A read-only projection of one <c>execution.RunHistory</c> row.</summary>
/// <param name="RunId">The run's own identifier.</param>
/// <param name="TenantId">Which tenant owns this run - drives the quota check.</param>
/// <param name="WorkflowVersionId">Which workflow version this run is executing - drives the scope-authorization check.</param>
/// <param name="Status">
/// The run's current status code, exactly as stored (one of <c>ref.RunStatusCodes</c>'s
/// values) - compared against the literal "Running" rather than modeled as a full enum here,
/// since this component doesn't own the <c>execution</c> schema and shouldn't re-declare its
/// reference data.
/// </param>
/// <param name="ProjectId">
/// build-project-connections D4: the run's project, read through the run's workflow version and definition with the tenant join (the definition's tenant must be the run's tenant); null for a workflow
/// outside a project. Null matches only a link with no project, never "any link".
/// </param>
public sealed record RunSnapshot(RunId RunId, TenantId TenantId, WorkflowVersionId WorkflowVersionId, string Status, Guid? ProjectId = null);
