// File: ControlNodeTypes.cs
// The node-type discriminators for the node kinds that cannot be an ordinary INodeExecutor
// because they need Durable Task Framework scheduling primitives (a durable timer, concurrent
// fan-out/fan-in, a sub-orchestration) that only exist on the orchestration context, never inside
// an activity. WorkflowOrchestration interprets these inline; everything else still flows through
// INodeExecutor/NodeExecutionActivity untouched. The string values MUST match the Studio node type
// ids in frontend/console/src/features/studio/domain/nodeTypes/* exactly.

namespace AgentPlatform.AgentRunner.Application.Models;

/// <summary>Node type ids that the orchestrator itself (not an <see cref="Interfaces.INodeExecutor"/>) executes.</summary>
public static class ControlNodeTypes
{
    /// <summary>A durable-timer delay.</summary>
    public const string Wait = "wait.timer";

    /// <summary>Starts every outgoing branch concurrently.</summary>
    public const string Fork = "parallel.fork";

    /// <summary>The barrier at which a fork's branches converge.</summary>
    public const string Join = "parallel.join";

    /// <summary>Iterates a body over a collection.</summary>
    public const string ForEach = "loop.foreach";

    /// <summary>Starts another workflow's promoted version as a sub-orchestration.</summary>
    public const string SubWorkflow = "workflow.call";

    /// <summary>Sets/reshapes values from binding expressions. Inline because it is a pure computation over orchestrator state - an activity round-trip would add nothing but latency.</summary>
    public const string Transform = "transform.set";

    /// <summary>True when the orchestrator handles <paramref name="nodeType"/> itself.</summary>
    /// <param name="nodeType">The node type string from the graph document.</param>
    public static bool IsOrchestrationHandled(string nodeType) =>
        nodeType is Wait or Fork or Join or ForEach or SubWorkflow or Transform;
}
