// File: ApprovalsServiceNotYetIntegratedException.cs
// Thrown by the placeholder IApprovalTaskService implementation
// (Infrastructure/ExternalServices/UnavailableApprovalTaskService.cs) - kept in Domain, not
// Infrastructure, so ApprovalsController (Api) can catch it without importing an Infrastructure
// namespace, per the Project structure convention ("Program.cs is the only file outside
// Infrastructure itself allowed to reference Infrastructure"). Mapped to HTTP 503 at the Api layer.

namespace AgentPlatform.WebApiGateway.Domain.Exceptions;

/// <summary>Thrown when the Approvals/HITL backing service is not yet integrated - see this file's own header.</summary>
public sealed class ApprovalsServiceNotYetIntegratedException : Exception
{
    /// <summary>Creates the exception with a message explicit about the deferred integration, not a generic failure.</summary>
    public ApprovalsServiceNotYetIntegratedException()
        : base("The Approvals/HITL service is not yet integrated into this Gateway (build-approvals-hitl has not landed a real IApprovalTaskService implementation). This endpoint's contract is stable; its backing implementation is pending.")
    {
    }
}
