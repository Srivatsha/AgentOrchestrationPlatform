// File: DurableTaskDispatchOptions.cs
// Configuration for this component's Durable Task Framework CLIENT-SIDE dispatch - deliberately
// its own, smaller options type rather than reusing build-walking-skeleton's own DurableTaskOptions,
// because the two default to DIFFERENT task hub names on purpose: TaskHubName here defaults to
// "AgentPlatform" (the real, forward platform task hub this component's own
// IWorkflowRunDispatcher schedules real orchestration instances against), never Tier 0's own
// "AgentPlatformSkeleton" experimental hub - reusing that name would let this Gateway's real
// dispatch traffic mix with the walking skeleton's own demo runs in the same DTF task hub
// namespace, which is exactly the kind of accidental coupling a distinct default name avoids.
// See Application/Interfaces/IWorkflowRunDispatcher.cs's file header for the full integration
// contract this name is part of.

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>Binds the <c>DurableTask</c> configuration section for this component's client-side dispatch.</summary>
public sealed class DurableTaskDispatchOptions
{
    /// <summary>The configuration section name this type binds from.</summary>
    public const string SectionName = "DurableTask";

    /// <summary>
    /// The Durable Task Framework task hub name this component schedules instances under. A
    /// future build-agent-runner-executor's worker MUST use this exact name to ever claim a run
    /// this Gateway dispatches.
    /// </summary>
    public string TaskHubName { get; set; } = "AgentPlatform";

    /// <summary>The DTF SQL Server provider's schema name - "dt", matching every other component's
    /// use of the same shared DurableTask.SqlServer package against the same database.</summary>
    public string SchemaName { get; set; } = "dt";
}
