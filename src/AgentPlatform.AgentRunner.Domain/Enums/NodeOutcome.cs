// File: NodeOutcome.cs
// The two-value routing signal every INodeExecutor's NodeResult ultimately reduces to for edge
// matching, mirroring the identical, deliberately minimal enum build-walking-skeleton's own
// NodeOutcome established and build-workflow-registry's GraphEdge/EdgeConditionType already
// assume (OnSuccess/OnFailure, nothing richer). A decision node (e.g. "Data valid?", "Approved?")
// does not get a separate "branch" vocabulary - per the platform's own established convention, a
// two-way decision IS expressed as Succeeded ("yes") vs Failed ("no"); see
// Application/Services/DecisionNodeExecutorSupport for where that convention is documented at the
// point it is used. Real, unrecoverable failures (a connector timing out, a credential denial)
// use this exact same value for the OnFailure edge, distinguished only by NodeResult's separate
// ErrorCategory field, which a decision node's own successful "no" branch never sets.
namespace AgentPlatform.AgentRunner.Domain.Enums;

/// <summary>
/// The routing classification of one node's execution, used by <see cref="Entities.GraphEdge"/>
/// to decide which outgoing edge to follow next.
/// </summary>
public enum NodeOutcome
{
    /// <summary>The node completed its work, or a decision node selected its "yes"/OnSuccess branch.</summary>
    Succeeded,

    /// <summary>The node's work failed, or a decision node selected its "no"/OnFailure branch.</summary>
    Failed
}
