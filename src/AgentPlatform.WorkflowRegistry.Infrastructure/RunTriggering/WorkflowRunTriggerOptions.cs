// File: WorkflowRunTriggerOptions.cs
// Configuration for HttpWorkflowRunTrigger's forward integration point - see that file's header.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering;

/// <summary>Configuration for <see cref="HttpWorkflowRunTrigger"/>.</summary>
public sealed class WorkflowRunTriggerOptions
{
    /// <summary>The configuration section this binds from.</summary>
    public const string SectionName = "WorkflowRunTrigger";

    /// <summary>
    /// The base URL of the service that starts runs (eventually the Web API Gateway /
    /// Agent Runner-Executor; neither exists yet as of this chunk). Defaults to a local
    /// placeholder so this component is honestly non-functional-by-default rather than silently
    /// pointing at a real-looking address nothing is listening on.
    /// </summary>
    public string RunStartEndpoint { get; set; } = "http://localhost:5299/api/v1/runs/from-trigger";
}
