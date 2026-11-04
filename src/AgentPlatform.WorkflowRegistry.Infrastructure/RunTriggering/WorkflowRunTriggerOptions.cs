// File: WorkflowRunTriggerOptions.cs
// Configuration for HttpWorkflowRunTrigger's forward integration point - see that file's header.

namespace AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering;

/// <summary>Configuration for <see cref="HttpWorkflowRunTrigger"/>.</summary>
public sealed class WorkflowRunTriggerOptions
{
    /// <summary>The configuration section this binds from.</summary>
    public const string SectionName = "WorkflowRunTrigger";

    /// <summary>
    /// The Gateway's run-start endpoint (<c>POST /api/v1/runs</c>). Defaults to the dev-stack
    /// Gateway address; a real deployment sets it. (Was a non-existent <c>/runs/from-trigger</c>
    /// placeholder on port 5299 - the Approvals API's port - until 2026-11-03.)
    /// </summary>
    public string RunStartEndpoint { get; set; } = "http://localhost:5000/api/v1/runs";
}
