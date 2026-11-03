// File: AgentRunnerOptions.cs
// Host-level configuration for this component's DTF worker/client wiring - deliberately its own,
// small options type (mirroring build-web-api-gateway's own DurableTaskDispatchOptions) rather
// than reusing the walking skeleton's DurableTaskOptions, because the default TaskHubName here
// MUST be "AgentPlatform" - the real, already-shipped Gateway's own task hub (constraint (b) from
// this chunk's pre-start review) - never the skeleton's "AgentPlatformSkeleton" experimental hub.
namespace AgentPlatform.AgentRunner.Infrastructure.Options;

/// <summary>Binds the <c>DurableTask</c> configuration section for this component's worker/client.</summary>
public sealed class AgentRunnerOptions
{
    /// <summary>The configuration section name this type binds from.</summary>
    public const string SectionName = "DurableTask";

    /// <summary>
    /// The Durable Task Framework task hub name this Worker claims work from. MUST match the
    /// Gateway's own <c>DurableTaskDispatchOptions.TaskHubName</c> default ("AgentPlatform") or a
    /// Gateway-scheduled run will sit unclaimed forever - see WorkflowOrchestration.cs's own header.
    /// </summary>
    public string TaskHubName { get; set; } = "AgentPlatform";

    /// <summary>The DTF SQL Server provider's schema name - "dt", matching every other component sharing this database.</summary>
    public string SchemaName { get; set; } = "dt";

    /// <summary>
    /// How long a dequeued orchestration/activity work item's lock is held before another Worker
    /// instance may reclaim it. Matches the DurableTask.SqlServer package's own default (120s) in
    /// production. This chunk's own replay test overrides this to a short value (a handful of
    /// seconds) via configuration so a hard-killed Worker's abandoned lock is reclaimed by a
    /// freshly-started Worker instance quickly, instead of the test waiting out a 2-minute default -
    /// see WorkflowReplayTests.cs's own header for the full rationale.
    /// </summary>
    public int WorkItemLockTimeoutSeconds { get; set; } = 120;

    /// <summary>
    /// The Registry environment (Dev/Staging/Prod) whose promotion pointer a <c>workflow.call</c>
    /// node resolves its target against. Defaults to "Dev" to match the Gateway's own
    /// <c>Gateway:Environment</c> default - the two must be configured together, since the Runner
    /// is not told the environment per run (the Gateway's wire contract carries only a version id).
    /// </summary>
    public string ServedEnvironment { get; set; } = "Dev";
}
