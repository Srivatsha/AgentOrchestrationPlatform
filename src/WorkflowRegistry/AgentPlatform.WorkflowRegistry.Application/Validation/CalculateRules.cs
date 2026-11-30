// File: CalculateRules.cs
// The promotion checks for the Calculate step and for a Decision that compares two values (build-calculate-step), run by PromotionGraphValidator:
//   CALCULATE_EXPRESSION_INVALID   a transform.calculate node whose Values has a line the expression engine refuses: a syntax error, an unknown name or function, a wrong argument
//                                  count, a name defined twice, a character or limit the grammar does not allow. Every bad line is reported, with its LINE NUMBER and the reason.
//                                  The engine's static check is used as it is (src/Expressions/GRAMMAR.md, section 8): runtime errors such as dividing by zero are not static errors.
//   CALCULATE_BINDING_INVALID      a {{reference}} in a Calculate line that is not a well-formed binding (reported with the line number).
//   BINDING_NODE_NOT_UPSTREAM      a reference to a node that cannot have run before the Calculate or Decision step (the same code as for data.transform).
//   DECISION_COMPARE_WITH_INVALID  a Decision whose CompareWithBinding ("Another value from the run") is not exactly one well-formed binding.
// What is NOT checked: whether a binding's value will exist or have the right type; only a run can say, and the step then fails naming the line and the reason. The checks only refuse
// what could never work, so a workflow that would run is never rejected. Messages name the node, the line and the reason; they never contain an expression's values.

using AgentPlatform.Expressions.Domain;
using AgentPlatform.WorkflowRegistry.Application.Models;
using AgentPlatform.WorkflowRegistry.Domain.Entities;

namespace AgentPlatform.WorkflowRegistry.Application.Validation;

/// <summary>Promotion rules for the Calculate node and the Decision's compare-with binding.</summary>
public static class CalculateRules
{
    /// <summary>The node type of the Calculate step.</summary>
    public const string CalculateNodeType = "transform.calculate";

    /// <summary>The decision property holding "Another value from the run".</summary>
    public const string CompareWithKey = "CompareWithBinding";

    /// <summary>The issue code for a Calculate line the expression engine refuses.</summary>
    public const string ExpressionInvalidCode = "CALCULATE_EXPRESSION_INVALID";

    /// <summary>The issue code for a malformed binding inside a Calculate line.</summary>
    public const string BindingInvalidCode = "CALCULATE_BINDING_INVALID";

    /// <summary>The issue code for a Decision compare-with value that is not exactly one binding.</summary>
    public const string CompareWithInvalidCode = "DECISION_COMPARE_WITH_INVALID";

    /// <summary>True when a decision node compares with another value from the run (its CompareWithBinding is set).</summary>
    /// <param name="node">The node.</param>
    /// <returns>True for a decision with a non-blank CompareWithBinding.</returns>
    public static bool UsesCompareWith(GraphNode node) =>
        node.NodeType == "decision" && node.Properties.TryGetValue(CompareWithKey, out var value) && !string.IsNullOrWhiteSpace(value);

    /// <summary>Checks every Calculate node's lines and bindings.</summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <returns>One issue per problem, each with the node id and the Values property.</returns>
    /// <remarks>
    /// Steps:
    /// 1. A blank Values is left to the required-property rule.
    /// 2. Parse every line with the engine (the same parser the Runner uses); each line with an error is one issue naming the line and reason.
    /// 3. Check each {{reference}} the lines use (text literals are skipped by the engine): it must be a well-formed binding (CALCULATE_BINDING_INVALID).
    /// 4. A reference to a node must name a node that can reach this one, and not this one.
    /// </remarks>
    public static IEnumerable<PromotionIssue> CheckCalculateNodes(WorkflowGraphDocument graph)
    {
        foreach (var node in graph.Nodes.Where(n => n.NodeType == CalculateNodeType))
        {
            if (!node.Properties.TryGetValue("Values", out var values) || string.IsNullOrWhiteSpace(values))
            {
                continue;
            }

            foreach (var error in ExpressionEngine.Parse(values).Diagnostics.Select(d => d.Error).Where(e => e is not null))
            {
                yield return new PromotionIssue(ExpressionInvalidCode, $"{Name(node)} has an expression that cannot run. {error!.Message}", node.NodeId, "Values");
            }

            var ancestors = AgentContractRules.Ancestors(graph, node.NodeId);
            foreach (var use in ExpressionEngine.FindBindings(values))
            {
                if (!BindingSyntax.TryRead("{{" + use.Reference + "}}", out var references, out _, out var bindingError))
                {
                    yield return new PromotionIssue(BindingInvalidCode, $"{Name(node)}, line {use.Line}: {bindingError}", node.NodeId, "Values");
                    continue;
                }

                foreach (var reference in references.Where(r => r.Root == BindingRootKind.Node && (r.Id == node.NodeId || !ancestors.Contains(r.Id!))))
                {
                    yield return new PromotionIssue(
                        AgentContractRules.BindingNodeNotUpstreamCode,
                        $"{Name(node)}, line {use.Line}: it reads {{{{{reference.Text}}}}}, but node '{reference.Id}' is not a step that runs before it.",
                        node.NodeId,
                        "Values");
                }
            }
        }
    }

    /// <summary>Checks every Decision that compares with another value from the run.</summary>
    /// <param name="graph">The graph about to be promoted.</param>
    /// <returns>One issue per problem, each with the node id and the CompareWithBinding property.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Only decisions with a non-blank CompareWithBinding are checked; decisions that compare with a fixed value are untouched.
    /// 2. The value must be exactly one well-formed binding (a fixed text, or text around a binding, would be silently treated as text).
    /// 3. A reference to a node must name a node that can reach the decision, and not the decision itself.
    /// </remarks>
    public static IEnumerable<PromotionIssue> CheckDecisionCompareWith(WorkflowGraphDocument graph)
    {
        foreach (var node in graph.Nodes.Where(UsesCompareWith))
        {
            var text = node.Properties[CompareWithKey];
            if (!BindingSyntax.TryRead(text, out var references, out var isSingle, out var error))
            {
                yield return new PromotionIssue(CompareWithInvalidCode, $"{Name(node)} compares with a value that is not a valid binding: {error}", node.NodeId, CompareWithKey);
                continue;
            }

            if (!isSingle)
            {
                yield return new PromotionIssue(CompareWithInvalidCode, $"{Name(node)} must compare with exactly one value from the run, such as {{{{nodes.step.output.value}}}}.", node.NodeId, CompareWithKey);
                continue;
            }

            var ancestors = AgentContractRules.Ancestors(graph, node.NodeId);
            foreach (var reference in references.Where(r => r.Root == BindingRootKind.Node && (r.Id == node.NodeId || !ancestors.Contains(r.Id!))))
            {
                yield return new PromotionIssue(
                    AgentContractRules.BindingNodeNotUpstreamCode,
                    $"{Name(node)} compares with {{{{{reference.Text}}}}}, but node '{reference.Id}' is not a step that runs before it.",
                    node.NodeId,
                    CompareWithKey);
            }
        }
    }

    /// <summary>The quoted name of a node for a message: its display name, or its id when it has none.</summary>
    /// <param name="node">The node.</param>
    /// <returns>The name in single quotes.</returns>
    private static string Name(GraphNode node) => $"'{(string.IsNullOrWhiteSpace(node.DisplayName) ? node.NodeId : node.DisplayName)}'";
}
