// File: HttpApprovalTaskServiceClient.cs
// The real HTTP adapter over build-approvals-hitl's own, separately-deployed
// AgentPlatform.ApprovalsHitl.Api (POST /internal/v1/approval-tasks) - implementing that component's
// own Application-layer IApprovalTaskService port directly (rather than this chunk mirroring its
// own copy of the interface, the way build-agent-harness mirrors ILlmClient/IToolInvoker) because
// ApprovalsHitl.Application's own file header already earmarks this exact composition: "A real
// DurableTaskClient-backed implementation is build-agent-runner-executor's own job to add once it
// exists, against this exact interface" (see IWorkflowEventPublisher.cs's header - the sibling
// port this component also implements, in DurableTaskWorkflowEventPublisher.cs). This component
// references only AgentPlatform.ApprovalsHitl.Application (the port + its Models/ValueObjects),
// never .Infrastructure or .Api - the two components remain separate deployables communicating
// only over HTTP, per the blueprint's Control Plane placement for Approvals/HITL.
//
// Only CreateAsync is implemented for real here - this chunk's own Human Approval node
// (HumanApprovalNodeExecutor) only ever calls CreateAsync; ResolveAsync is a human-facing action
// invoked from the Console/Approvals UI, never from inside the Runner, so it throws
// NotSupportedException rather than a half-finished implementation nobody calls.
//
// DISCLOSED INTEGRATION GAP (found integrating this chunk, not silently worked around):
// AgentPlatform.ApprovalsHitl.Api's own Program.cs wires app.UseTenantResolution() but never wires
// any authentication middleware (no AddAuthentication/AddJwtBearer/UseAuthentication call exists
// anywhere in that project) - ClaimBasedTenantResolutionStrategy reads a "tenant_id" claim off
// HttpContext.User, which is never populated without authentication middleware in front of it, so
// every real request to this Api's endpoints resolves no tenant and is rejected 401 in its current,
// already-Approved state. This is a defect in that already-Approved chunk, not something this
// chunk is authorized to fix by editing ApprovalsHitl's own files (per the pre-start review's
// "do not re-open an already-Approved chunk's review" direction) - flagged here, and in this
// chunk's own completion report, for the Architect/a fresh review pass on build-approvals-hitl.
// This class is still built as a real, correct HTTP adapter matching the Api's actual wire
// contract exactly (see ApprovalsHitl.Api.Contracts.CreateApprovalTaskContract) - it is exercised
// for real in this chunk's own tests against a WebApplicationFactory-hosted instance of that Api,
// with a test-only authentication handler supplied ENTIRELY from this chunk's own test project
// (zero edits to ApprovalsHitl's source) standing in for the production authentication ApprovalsHitl.Api
// itself is still missing.
namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using System.Net.Http.Json;

using AgentPlatform.ApprovalsHitl.Application.Interfaces;
using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;

/// <summary>Real HTTP <see cref="IApprovalTaskService"/> adapter over the separately-deployed ApprovalsHitl.Api.</summary>
public sealed class HttpApprovalTaskServiceClient : IApprovalTaskService
{
    private readonly HttpClient _httpClient;

    /// <summary>Creates the adapter over an <see cref="HttpClient"/> pre-configured with the ApprovalsHitl Api's base address (and, in production, a bearer token carrying a <c>tenant_id</c> claim).</summary>
    /// <param name="httpClient">The HttpClient to issue requests through.</param>
    public HttpApprovalTaskServiceClient(HttpClient httpClient)
    {
        _httpClient = httpClient;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. POST the request as the Api's own CreateApprovalTaskContract wire shape.
    /// 2. Throw on any non-success status - the Human Approval node executor wraps this into a
    ///    categorized NodeResult.Failed, never letting it escape uncategorized (§7's own
    ///    ExecuteAsync Steps requirement).
    /// 3. Map the response body's ApprovalTaskId back into the real Domain value object.
    /// </remarks>
    public async Task<ApprovalTaskId> CreateAsync(CreateApprovalTaskRequest request)
    {
        var wireRequest = new CreateApprovalTaskContractWire(
            request.RunId.Value,
            request.NodeId,
            request.AssigneeRule,
            (int)request.SlaWindow.TotalMinutes);

        var response = await _httpClient.PostAsJsonAsync("/internal/v1/approval-tasks", wireRequest).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<ApprovalTaskCreatedContractWire>().ConfigureAwait(false)
            ?? throw new HttpRequestException("ApprovalsHitl.Api's task-creation response body could not be parsed.");

        return new ApprovalTaskId(body.ApprovalTaskId);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. POST the run id to the Approvals API's service-only cancel-for-run route (the request
    ///    carries the run's tenant-scoped service token, added by <see cref="ServiceTokenHandler"/>).
    /// 2. Idempotent: closing a run's tasks twice closes nothing the second time and returns zero.
    /// 3. Throw on a non-success status so the cleanup activity fails visibly and DTF retries it.
    /// </remarks>
    public async Task<int> CancelForRunAsync(RunId runId)
    {
        var response = await _httpClient.PostAsJsonAsync("/internal/v1/approval-tasks/cancel-for-run", new CancelForRunWire(runId.Value)).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<CancelForRunResultWire>().ConfigureAwait(false)
            ?? throw new HttpRequestException("ApprovalsHitl.Api's cancel-for-run response body could not be parsed.");
        return body.Closed;
    }

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">Always thrown - see this file's own header for why the Runner never calls this method.</exception>
    public Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment) =>
        throw new NotSupportedException("The Agent Runner never resolves approval tasks itself - resolution is a human action taken through the Console/Approvals UI, calling ApprovalsHitl.Api directly.");

    /// <summary>Wire shape matching ApprovalsHitl.Api's own <c>CreateApprovalTaskContract</c> exactly.</summary>
    private sealed record CreateApprovalTaskContractWire(Guid RunId, string NodeId, string AssigneeRule, int SlaWindowMinutes);

    /// <summary>Wire shape matching ApprovalsHitl.Api's own <c>CancelApprovalTasksForRunContract</c> exactly.</summary>
    private sealed record CancelForRunWire(Guid RunId);

    /// <summary>Wire shape matching ApprovalsHitl.Api's own <c>CancelApprovalTasksForRunResultContract</c> exactly.</summary>
    private sealed record CancelForRunResultWire(int Closed);

    /// <summary>Wire shape matching ApprovalsHitl.Api's own <c>ApprovalTaskCreatedContract</c> exactly.</summary>
    private sealed record ApprovalTaskCreatedContractWire(Guid ApprovalTaskId);
}
