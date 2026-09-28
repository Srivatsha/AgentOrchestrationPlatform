// File: UnavailableApprovalTaskService.cs
// The honest placeholder IApprovalTaskService implementation, wired only until
// build-approvals-hitl lands a real one - see Application/Interfaces/IApprovalTaskService.cs's
// file header for the full account of why this mirror exists. This class deliberately does NOT
// pretend to resolve an approval task: it throws a clearly labeled exception
// (Domain/Exceptions/ApprovalsServiceNotYetIntegratedException.cs - kept in Domain, not here, so
// ApprovalsController can catch it without importing this Infrastructure namespace, per the
// Project structure convention) the Api layer maps to HTTP 503 Service Unavailable with an
// explicit "not yet integrated" message, per this chunk's own ground rule to never fabricate a
// verification or a working integration that isn't real. ApprovalsController and its route exist
// and are reachable (so Console/Studio have a stable contract to build against, matching this
// component's own OpenAPI-from-day-one deliverable), but calling it honestly reports "not
// implemented yet" rather than silently succeeding or returning fabricated data.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.Exceptions;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>
/// Placeholder <see cref="IApprovalTaskService"/> that always reports itself unavailable - swap
/// for a real implementation (an HTTP client or a direct library reference against
/// build-approvals-hitl's real Application project) once that chunk lands.
/// </summary>
public sealed class UnavailableApprovalTaskService : IApprovalTaskService
{
    /// <inheritdoc />
    /// <exception cref="ApprovalsServiceNotYetIntegratedException">Always thrown - see this class's file header.</exception>
    public Task ResolveAsync(ApprovalTaskId taskId, ApprovalDecision decision, UserId resolver, string? comment) =>
        throw new ApprovalsServiceNotYetIntegratedException();
}
