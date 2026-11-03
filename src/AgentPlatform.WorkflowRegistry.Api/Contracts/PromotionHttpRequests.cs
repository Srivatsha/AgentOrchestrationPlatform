// File: PromotionHttpRequests.cs
// Wire-level request DTOs for the promote/rollback endpoints. Kept in one file since both are
// small, closely-related request shapes for the same PromotionController-equivalent endpoint
// group, mirroring how AgentPlatform.Skeleton.WebApi.Contracts groups its own small run-request
// DTOs.

namespace AgentPlatform.WorkflowRegistry.Api.Contracts;

/// <summary>Request body for promoting a version into an environment.</summary>
public sealed class PromoteHttpRequest
{
    /// <summary>The environment to promote into (<c>"Dev"</c>, <c>"Staging"</c>, or <c>"Prod"</c>).</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>Retained for wire compatibility only. IGNORED: the approver is always the caller's
    /// validated "sub" claim - maker-checker compares it with the author, so it must not be spoofable.</summary>
    public Guid ApproverId { get; set; }
}

/// <summary>Request body for rolling back an environment to its prior promoted version.</summary>
public sealed class RollbackHttpRequest
{
    /// <summary>The environment to roll back.</summary>
    public string Environment { get; set; } = string.Empty;

    /// <summary>Retained for wire compatibility only. IGNORED - see <see cref="PromoteHttpRequest.ApproverId"/>.</summary>
    public Guid ApproverId { get; set; }
}
